using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using KeyBridge.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Storage.Streams;

namespace KeyBridge.Services;

public sealed class BluetoothHidManager : IDisposable
{
    private static readonly Guid UuidHidInfo = SigUuid(0x2A4A);
    private static readonly Guid UuidReportMap = SigUuid(0x2A4B);
    private static readonly Guid UuidHidControlPoint = SigUuid(0x2A4C);
    private static readonly Guid UuidReport = SigUuid(0x2A4D);
    private static readonly Guid UuidProtocolMode = SigUuid(0x2A4E);
    private static readonly Guid UuidBootKbdInput = SigUuid(0x2A22);
    private static readonly Guid UuidBootKbdOutput = SigUuid(0x2A32);
    private static readonly Guid UuidReportReference = SigUuid(0x2908);
    private static readonly Guid UuidBatteryLevel = SigUuid(0x2A19);

    private readonly DiagnosticLogger _log;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly ConcurrentDictionary<string, DiscoveredClientInfo> _connectedClients = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, BluetoothLEDevice> _trackedDevices = new(StringComparer.OrdinalIgnoreCase);

    private GattServiceProvider? _hidProvider;
    private GattServiceProvider? _batteryProvider;
    private GattLocalCharacteristic? _kbdInputChar;
    private GattLocalCharacteristic? _consumerInputChar;
    private GattLocalCharacteristic? _bootInputChar;
    private Radio? _bluetoothRadio;

    private byte _protocolMode = 1; // 1 = Report, 0 = Boot
    private byte[] _lastKeyboardReport = new byte[8];
    private byte[] _lastConsumerReport = new byte[1];
    private byte[] _lastOutputReport = new byte[1];
    private bool _isInitialized;
    private bool _isAdvertising;

    public event Action<IReadOnlyList<DiscoveredClientInfo>>? ConnectedClientsChanged;
    public event Action<string, bool>? ClientConnectionStateChanged;
    public event Action<bool>? RadioStateChanged;
    public event Action<bool>? AdvertisingStateChanged;
    public event Action<string>? BluetoothErrorOccurred;

    public BluetoothHidManager(DiagnosticLogger log)
    {
        _log = log;
    }

    public bool IsAdvertising => _isAdvertising;
    public bool IsRadioOn => _bluetoothRadio == null || _bluetoothRadio.State == RadioState.On;

    public IReadOnlyList<DiscoveredClientInfo> GetConnectedClientsSnapshot() =>
        _connectedClients.Values.ToList();

    public async Task<AdapterCompatibilityReport> CheckCompatibilityAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter == null)
            {
                return new AdapterCompatibilityReport
                {
                    HasAdapter = false,
                    SummaryMessage = "No Bluetooth adapter was detected on this PC.",
                    NextSteps = "Ensure Bluetooth hardware is enabled in BIOS/Device Manager or attach a supported BLE adapter."
                };
            }

            bool radioOn = true;
            try
            {
                var radio = await adapter.GetRadioAsync();
                if (radio != null)
                {
                    radioOn = radio.State == RadioState.On;
                }
            }
            catch
            {
                // Ignore if radio query is unavailable.
            }

            bool hidPublishable = _hidProvider != null;
            string hidError = string.Empty;
            if (!hidPublishable && adapter.IsPeripheralRoleSupported && radioOn)
            {
                var probe = await GattServiceProvider.CreateAsync(GattServiceUuids.HumanInterfaceDevice);
                hidPublishable = probe.Error == BluetoothError.Success && probe.ServiceProvider != null;
                hidError = probe.Error.ToString();
            }
            else if (_hidProvider != null)
            {
                hidError = "Success (Active)";
            }

            string addr = FormatAddress(adapter.BluetoothAddress);
            string summary;
            string nextSteps;
            if (!radioOn)
            {
                summary = "Bluetooth is currently turned off in Windows.";
                nextSteps = "Turn Bluetooth on in Windows Settings -> Bluetooth & devices.";
            }
            else if (!adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported)
            {
                summary = "Bluetooth adapter does not support BLE Peripheral Role.";
                nextSteps = "KeyBridge requires a Bluetooth Low Energy adapter with Peripheral Role support.";
            }
            else if (!hidPublishable)
            {
                summary = $"Windows refused to publish the HID over GATT profile ({hidError}).";
                nextSteps = "Verify Windows 11 Bluetooth drivers are up to date and no conflicting policy blocks 0x1812.";
            }
            else
            {
                summary = "Compatible: BLE Peripheral Role and HID over GATT (0x1812) are supported.";
                nextSteps = $"Pair your iPad with '{Environment.MachineName}' in iPadOS Settings -> Bluetooth.";
            }

            return new AdapterCompatibilityReport
            {
                HasAdapter = true,
                AdapterDeviceId = adapter.DeviceId,
                BluetoothAddress = addr,
                HostDeviceName = Environment.MachineName,
                IsRadioOn = radioOn,
                IsLowEnergySupported = adapter.IsLowEnergySupported,
                IsPeripheralRoleSupported = adapter.IsPeripheralRoleSupported,
                IsHidServicePublishable = hidPublishable,
                HidServiceError = hidError,
                SummaryMessage = summary,
                NextSteps = nextSteps
            };
        }
        catch (Exception ex)
        {
            return new AdapterCompatibilityReport
            {
                HasAdapter = false,
                SummaryMessage = $"Compatibility check failed: {ex.Message}",
                NextSteps = "Ensure Bluetooth Support Service (bthserv) is running and try again."
            };
        }
    }

    public async Task<bool> InitializeAndStartAdvertisingAsync(bool startAdvertising = true)
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_isInitialized)
            {
                var ok = await InitializeProvidersLockedAsync().ConfigureAwait(false);
                if (!ok) return false;
            }

            if (startAdvertising)
            {
                StartAdvertisingInternal();
            }
            return true;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void StartAdvertising()
    {
        _lifecycleGate.Wait();
        try
        {
            StartAdvertisingInternal();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void StopAdvertising()
    {
        _lifecycleGate.Wait();
        try
        {
            if (_hidProvider != null && _isAdvertising)
            {
                try { _hidProvider.StopAdvertising(); } catch { }
                try { _batteryProvider?.StopAdvertising(); } catch { }
                _isAdvertising = false;
                AdvertisingStateChanged?.Invoke(false);
                _log.Info("Bluetooth", "Stopped HOGP keyboard advertising.");
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<bool> SendKeyboardReportAsync(string targetBluetoothId, byte[] report)
    {
        var targetChar = _protocolMode == 0 ? _bootInputChar : _kbdInputChar;
        if (targetChar == null) return false;

        _lastKeyboardReport = report;
        return await NotifyTargetClientAsync(targetChar, targetBluetoothId, report).ConfigureAwait(false);
    }

    public async Task<bool> SendConsumerReportAsync(string targetBluetoothId, byte consumerMask)
    {
        if (_consumerInputChar == null) return false;
        _lastConsumerReport[0] = consumerMask;
        return await NotifyTargetClientAsync(_consumerInputChar, targetBluetoothId, _lastConsumerReport).ConfigureAwait(false);
    }

    public async Task<(int Sent, int Skipped)> SendTextAsKeystrokesAsync(
        string targetBluetoothId,
        string text,
        CancellationToken cancellationToken = default)
    {
        int sent = 0;
        int skipped = 0;
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');

        foreach (char ch in normalized)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (!HidKeymap.TryEncodeAscii(ch, out byte mod, out byte usage))
            {
                skipped++;
                continue;
            }
            if (!await SendKeyboardReportAsync(targetBluetoothId, [mod, 0, usage, 0, 0, 0, 0, 0]).ConfigureAwait(false))
            {
                break;
            }
            await Task.Delay(12, cancellationToken).ConfigureAwait(false);
            await SendKeyboardReportAsync(targetBluetoothId, new byte[8]).ConfigureAwait(false);
            await Task.Delay(12, cancellationToken).ConfigureAwait(false);
            sent++;
        }
        return (sent, skipped);
    }

    public Task SendAsciiTestTextAsync(string targetBluetoothId, string text) =>
        SendTextAsKeystrokesAsync(targetBluetoothId, text);

    private async Task<bool> NotifyTargetClientAsync(GattLocalCharacteristic characteristic, string targetBluetoothId, byte[] payload)
    {
        if (string.IsNullOrWhiteSpace(targetBluetoothId)) return false;

        var clients = characteristic.SubscribedClients;
        GattSubscribedClient? match = null;
        foreach (var c in clients)
        {
            if (IsMatchingBluetoothId(c.Session.DeviceId.Id, targetBluetoothId))
            {
                match = c;
                break;
            }
        }

        if (match == null) return false;

        try
        {
            IBuffer buffer = payload.AsBuffer();
            var result = await characteristic.NotifyValueAsync(buffer, match);
            return result.Status == GattCommunicationStatus.Success;
        }
        catch (Exception ex)
        {
            _log.Warn("Bluetooth", $"GATT notify failed: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> InitializeProvidersLockedAsync()
    {
        _log.Info("Bluetooth", "Querying default BluetoothAdapter...");
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter == null)
        {
            BluetoothErrorOccurred?.Invoke("No Bluetooth adapter found. Please ensure Bluetooth hardware is enabled.");
            return false;
        }
        _log.Info("Bluetooth", $"Adapter found: {adapter.DeviceId}, Peripheral={adapter.IsPeripheralRoleSupported}");

        if (!adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported)
        {
            BluetoothErrorOccurred?.Invoke("Your Bluetooth adapter does not support BLE Peripheral Role required for HID keyboard emulation.");
            return false;
        }

        try
        {
            _bluetoothRadio = await adapter.GetRadioAsync();
            if (_bluetoothRadio != null)
            {
                _bluetoothRadio.StateChanged += OnRadioStateChanged;
            }
        }
        catch (Exception ex)
        {
            _log.Warn("Bluetooth", $"Radio subscription failed: {ex.Message}");
        }

        var hidRes = await GattServiceProvider.CreateAsync(GattServiceUuids.HumanInterfaceDevice);
        _log.Info("Bluetooth", $"GattServiceProvider 0x1812 result={hidRes.Error}");
        if (hidRes.Error != BluetoothError.Success || hidRes.ServiceProvider == null)
        {
            var msg = $"Failed to create HID over GATT service (0x1812): {hidRes.Error}.";
            _log.Error("Bluetooth", msg);
            BluetoothErrorOccurred?.Invoke(msg);
            return false;
        }

        _hidProvider = hidRes.ServiceProvider;
        _hidProvider.AdvertisementStatusChanged += OnHidAdvertisementStatusChanged;
        var svc = _hidProvider.Service;

        // 0x2A4A HID Information
        var infoRes = await svc.CreateCharacteristicAsync(UuidHidInfo, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            ReadProtectionLevel = GattProtectionLevel.Plain
        });
        AttachReadHandler(infoRes.Characteristic, "HID Info (2A4A)", () => [0x11, 0x01, 0x00, 0x03]);

        // 0x2A4E Protocol Mode
        var protoRes = await svc.CreateCharacteristicAsync(UuidProtocolMode, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.WriteWithoutResponse,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            WriteProtectionLevel = GattProtectionLevel.Plain
        });
        AttachReadHandler(protoRes.Characteristic, "Protocol Mode (2A4E)", () => [_protocolMode]);
        AttachWriteHandler(protoRes.Characteristic, "Protocol Mode (2A4E)", data =>
        {
            if (data.Length > 0) _protocolMode = data[0];
        });

        // 0x2A4C HID Control Point
        var ctrlRes = await svc.CreateCharacteristicAsync(UuidHidControlPoint, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        AttachWriteHandler(ctrlRes.Characteristic, "HID Control Point (2A4C)", _ => { });

        // 0x2A4B Report Map
        var mapRes = await svc.CreateCharacteristicAsync(UuidReportMap, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        AttachReadHandler(mapRes.Characteristic, "Report Map (2A4B)", () => HidKeymap.ReportMapDescriptor);

        // 0x2A22 Boot Keyboard Input Report
        var bootInRes = await svc.CreateCharacteristicAsync(UuidBootKbdInput, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        _bootInputChar = bootInRes.Characteristic;
        AttachReadHandler(_bootInputChar, "Boot Input (2A22)", () => _lastKeyboardReport);
        _bootInputChar.SubscribedClientsChanged += OnSubscribedClientsChanged;

        // 0x2A32 Boot Keyboard Output Report
        var bootOutRes = await svc.CreateCharacteristicAsync(UuidBootKbdOutput, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        AttachReadHandler(bootOutRes.Characteristic, "Boot Output (2A32)", () => _lastOutputReport);
        AttachWriteHandler(bootOutRes.Characteristic, "Boot Output (2A32)", _ => { });

        // 0x2A4D Report ID 1: Keyboard Input
        var kbdInRes = await svc.CreateCharacteristicAsync(UuidReport, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        _kbdInputChar = kbdInRes.Characteristic;
        AttachReadHandler(_kbdInputChar, "Keyboard Input (2A4D/ID1)", () => _lastKeyboardReport);
        _kbdInputChar.SubscribedClientsChanged += OnSubscribedClientsChanged;
        await _kbdInputChar.CreateDescriptorAsync(UuidReportReference, new GattLocalDescriptorParameters
        {
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            StaticValue = new byte[] { 0x01, 0x01 }.AsBuffer()
        });

        // 0x2A4D Report ID 1: Keyboard Output (LEDs)
        var kbdOutRes = await svc.CreateCharacteristicAsync(UuidReport, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        AttachReadHandler(kbdOutRes.Characteristic, "Keyboard Output (2A4D/ID1)", () => _lastOutputReport);
        AttachWriteHandler(kbdOutRes.Characteristic, "Keyboard Output (2A4D/ID1)", data =>
        {
            if (data.Length > 0) _lastOutputReport[0] = data[0];
        });
        await kbdOutRes.Characteristic.CreateDescriptorAsync(UuidReportReference, new GattLocalDescriptorParameters
        {
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            StaticValue = new byte[] { 0x01, 0x02 }.AsBuffer()
        });

        // 0x2A4D Report ID 2: Consumer Control Input (Multimedia Keys)
        var mediaInRes = await svc.CreateCharacteristicAsync(UuidReport, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        _consumerInputChar = mediaInRes.Characteristic;
        AttachReadHandler(_consumerInputChar, "Consumer Input (2A4D/ID2)", () => _lastConsumerReport);
        await _consumerInputChar.CreateDescriptorAsync(UuidReportReference, new GattLocalDescriptorParameters
        {
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            StaticValue = new byte[] { 0x02, 0x01 }.AsBuffer()
        });

        // 0x180F Battery Service
        var batRes = await GattServiceProvider.CreateAsync(GattServiceUuids.Battery);
        if (batRes.Error == BluetoothError.Success && batRes.ServiceProvider != null)
        {
            _batteryProvider = batRes.ServiceProvider;
            var batCharRes = await _batteryProvider.Service.CreateCharacteristicAsync(UuidBatteryLevel, new GattLocalCharacteristicParameters
            {
                CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
                ReadProtectionLevel = GattProtectionLevel.Plain
            });
            AttachReadHandler(batCharRes.Characteristic, "Battery Level (2A19)", () => [100]);
        }

        _isInitialized = true;
        _log.Info("Bluetooth", $"HOGP GATT server initialized on {adapter.DeviceId} ({FormatAddress(adapter.BluetoothAddress)}).");
        return true;
    }

    private void StartAdvertisingInternal()
    {
        if (_hidProvider == null) return;
        if (_bluetoothRadio != null && _bluetoothRadio.State != RadioState.On)
        {
            _log.Warn("Bluetooth", "Cannot advertise while Bluetooth radio is Off.");
            return;
        }

        try
        {
            _hidProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
            {
                IsConnectable = true,
                IsDiscoverable = true
            });
            _isAdvertising = true;
            AdvertisingStateChanged?.Invoke(true);
            _log.Info("Bluetooth", $"Started advertising HOGP 0x1812 as '{Environment.MachineName}'.");
        }
        catch (Exception ex)
        {
            _log.Error("Bluetooth", $"StartAdvertising failed: {ex.Message}");
            BluetoothErrorOccurred?.Invoke($"Failed to advertise Bluetooth keyboard: {ex.Message}");
        }
    }

    private void OnRadioStateChanged(Radio sender, object args)
    {
        bool isOn = sender.State == RadioState.On;
        _log.Info("Bluetooth", $"Bluetooth radio state changed: {sender.State}");
        RadioStateChanged?.Invoke(isOn);

        if (!isOn)
        {
            _isAdvertising = false;
            AdvertisingStateChanged?.Invoke(false);
            foreach (var id in _connectedClients.Keys.ToList())
            {
                if (_connectedClients.TryRemove(id, out _))
                {
                    ClientConnectionStateChanged?.Invoke(id, false);
                }
            }
            ConnectedClientsChanged?.Invoke(GetConnectedClientsSnapshot());
        }
    }

    private void OnHidAdvertisementStatusChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        bool started = args.Status == GattServiceProviderAdvertisementStatus.Started;
        _isAdvertising = started;
        AdvertisingStateChanged?.Invoke(started);
        _log.Info("Bluetooth", $"HID advertisement status={args.Status} error={args.Error}");
    }

    private async void OnSubscribedClientsChanged(GattLocalCharacteristic sender, object args)
    {
        try
        {
            var currentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var allClients = (_kbdInputChar?.SubscribedClients ?? Array.Empty<GattSubscribedClient>())
                .Concat(_bootInputChar?.SubscribedClients ?? Array.Empty<GattSubscribedClient>());

            foreach (var client in allClients)
            {
                string id = client.Session.DeviceId.Id;
                currentIds.Add(id);

                if (!_connectedClients.ContainsKey(id))
                {
                    var info = await ResolveClientInfoAsync(id).ConfigureAwait(false);
                    _connectedClients[id] = info;
                    _log.Info("Bluetooth", $"Client subscribed: {info.Name} ({info.Address})");
                    ClientConnectionStateChanged?.Invoke(id, true);
                }
            }

            foreach (var existingId in _connectedClients.Keys.ToList())
            {
                if (!currentIds.Contains(existingId))
                {
                    if (_connectedClients.TryRemove(existingId, out var removed))
                    {
                        _log.Info("Bluetooth", $"Client unsubscribed/disconnected: {removed.Name} ({removed.Address})");
                        ClientConnectionStateChanged?.Invoke(existingId, false);
                    }
                }
            }

            ConnectedClientsChanged?.Invoke(GetConnectedClientsSnapshot());
        }
        catch (Exception ex)
        {
            _log.Warn("Bluetooth", $"SubscribedClientsChanged handler error: {ex.Message}");
        }
    }

    private async Task<DiscoveredClientInfo> ResolveClientInfoAsync(string deviceId)
    {
        string name = "Bluetooth Device";
        string addr = ExtractAddressFromId(deviceId);
        try
        {
            var bleDev = await BluetoothLEDevice.FromIdAsync(deviceId);
            if (bleDev != null)
            {
                if (!string.IsNullOrWhiteSpace(bleDev.Name)) name = bleDev.Name;
                if (bleDev.BluetoothAddress != 0) addr = FormatAddress(bleDev.BluetoothAddress);

                if (_trackedDevices.TryAdd(deviceId, bleDev))
                {
                    bleDev.ConnectionStatusChanged += OnBleDeviceConnectionStatusChanged;
                }
                else
                {
                    bleDev.Dispose();
                }
            }
        }
        catch
        {
            // Best-effort name lookup.
        }

        return new DiscoveredClientInfo
        {
            DeviceId = deviceId,
            Name = name,
            Address = addr,
            IsConnected = true
        };
    }

    private void OnBleDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        bool connected = sender.ConnectionStatus == BluetoothConnectionStatus.Connected;
        string id = sender.DeviceId;
        _log.Info("Bluetooth", $"BLE link status for {sender.Name}: {sender.ConnectionStatus}");
        if (!connected && _connectedClients.TryRemove(id, out _))
        {
            ClientConnectionStateChanged?.Invoke(id, false);
            ConnectedClientsChanged?.Invoke(GetConnectedClientsSnapshot());
        }
    }

    private void AttachReadHandler(GattLocalCharacteristic characteristic, string label, Func<byte[]> dataProvider)
    {
        characteristic.ReadRequested += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var req = await args.GetRequestAsync();
                var data = dataProvider();
                req.RespondWithValue(data.AsBuffer());
                _log.Info("GATT", $"Read {label} ({data.Length}B)");
            }
            catch (Exception ex)
            {
                _log.Warn("GATT", $"Read error on {label}: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    private void AttachWriteHandler(GattLocalCharacteristic characteristic, string label, Action<byte[]> onWrite)
    {
        characteristic.WriteRequested += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var req = await args.GetRequestAsync();
                byte[] data = req.Value != null ? req.Value.ToArray() : Array.Empty<byte>();
                onWrite(data);
                if (req.Option == GattWriteOption.WriteWithResponse)
                {
                    req.Respond();
                }
                _log.Info("GATT", $"Write {label} ({data.Length}B)");
            }
            catch (Exception ex)
            {
                _log.Warn("GATT", $"Write error on {label}: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    private static bool IsMatchingBluetoothId(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        var addrA = ExtractAddressFromId(a);
        var addrB = ExtractAddressFromId(b);
        return !string.IsNullOrEmpty(addrA) && string.Equals(addrA, addrB, StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractAddressFromId(string id)
    {
        int dash = id.LastIndexOf('-');
        if (dash >= 0 && dash < id.Length - 1)
        {
            return id[(dash + 1)..].ToUpperInvariant();
        }
        return string.Empty;
    }

    private static string FormatAddress(ulong address) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => ((address >> ((5 - i) * 8)) & 0xFF).ToString("X2")));

    private static Guid SigUuid(ushort shortId) =>
        new($"{shortId:x8}-0000-1000-8000-00805f9b34fb");

    public void Dispose()
    {
        StopAdvertising();
        if (_bluetoothRadio != null)
        {
            _bluetoothRadio.StateChanged -= OnRadioStateChanged;
        }
        foreach (var dev in _trackedDevices.Values)
        {
            dev.ConnectionStatusChanged -= OnBleDeviceConnectionStatusChanged;
            dev.Dispose();
        }
        _trackedDevices.Clear();
        _lifecycleGate.Dispose();
    }
}
