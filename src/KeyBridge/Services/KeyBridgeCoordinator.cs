using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KeyBridge.Models;
using Microsoft.Win32;

namespace KeyBridge.Services;

public sealed class KeyBridgeCoordinator : IDisposable
{
    private const string ActionToggle = "global_toggle";
    private const string ActionHost = "switch_host";
    private const string ActionCycleNext = "cycle_next";
    private const string ActionToggleSharing = "toggle_sharing";
    private const string ActionOpenWindow = "open_window";
    private const string ActionPasteClipboard = "paste_clipboard";
    private const string ActionDevicePrefix = "switch_device:";

    private readonly object _switchGate = new();
    private readonly DiagnosticLogger _log;
    private readonly DeviceManager _devices;
    private readonly BluetoothHidManager _bluetooth;
    private readonly KeyboardInputManager _keyboard;
    private readonly ClipboardBridgeService _clipboard;
    private readonly Func<string?> _getClipboardText;

    private InputRoutingState _routingState = InputRoutingState.HostActive;
    private Guid? _activeDeviceId;
    private string? _activeBluetoothId;
    private Guid? _lastClientDeviceId;
    private bool _sharingEnabled = true;
    private string _statusMessage = "Keyboard active on Laptop";
    private int _isPasting;

    public event Action? StateChanged;
    public event Action? OpenWindowRequested;
    public event Action<string, string, bool>? NotificationRequested; // title, message, isError

    public KeyBridgeCoordinator(
        DiagnosticLogger log,
        DeviceManager devices,
        BluetoothHidManager bluetooth,
        KeyboardInputManager keyboard,
        ClipboardBridgeService clipboard,
        Func<string?> getClipboardText)
    {
        _log = log;
        _devices = devices;
        _bluetooth = bluetooth;
        _keyboard = keyboard;
        _clipboard = clipboard;
        _getClipboardText = getClipboardText;

        _clipboard.ClipboardReceivedFromNetwork += len =>
        {
            if (_devices.Settings.ShowSwitchNotifications)
            {
                NotificationRequested?.Invoke("KeyBridge Clipboard", $"Received {len} chars from iPad into Windows clipboard.", false);
            }
        };

        _keyboard.ShortcutTriggered += OnShortcutTriggered;
        _keyboard.KeyboardReportReady += OnKeyboardReportReady;
        _keyboard.ConsumerReportReady += OnConsumerReportReady;
        _keyboard.HookError += msg =>
        {
            _routingState = InputRoutingState.Error;
            _statusMessage = msg;
            _log.Error("Keyboard", msg);
            NotificationRequested?.Invoke("KeyBridge Keyboard Hook Error", msg, true);
            StateChanged?.Invoke();
        };

        _bluetooth.ClientConnectionStateChanged += OnClientConnectionStateChanged;
        _bluetooth.RadioStateChanged += OnRadioStateChanged;
        _bluetooth.AdvertisingStateChanged += _ => StateChanged?.Invoke();
        _bluetooth.BluetoothErrorOccurred += msg =>
        {
            _log.Error("Bluetooth", msg);
            NotificationRequested?.Invoke("KeyBridge Bluetooth Error", msg, true);
            StateChanged?.Invoke();
        };

        _devices.StateChanged += () =>
        {
            SyncShortcutsToKeyboard();
            StateChanged?.Invoke();
        };

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public InputRoutingState RoutingState => _routingState;
    public Guid? ActiveDeviceId => _activeDeviceId;
    public bool IsSharingEnabled => _sharingEnabled;
    public string StatusMessage => _statusMessage;

    public async Task InitializeAsync()
    {
        _log.Info("Init", "Syncing shortcuts...");
        SyncShortcutsToKeyboard();
        _log.Info("Init", "Starting keyboard hook...");
        _keyboard.Start();
        _log.Info("Init", $"Keyboard hook started (running={_keyboard.IsHookRunning}). Initializing Bluetooth...");

        var settings = _devices.Settings;
        RefreshLanClipboardBridge();
        var ok = await _bluetooth.InitializeAndStartAdvertisingAsync(settings.AutoAdvertising).ConfigureAwait(false);
        _log.Info("Init", $"Bluetooth initialize result={ok}.");
        if (!ok)
        {
            _log.Warn("Startup", "Bluetooth HID peripheral could not start automatically.");
        }

        // Sync any already-subscribed clients into DeviceManager
        foreach (var client in _bluetooth.GetConnectedClientsSnapshot())
        {
            _devices.UpdateConnectionStatus(client.DeviceId, DeviceConnectionStatus.Connected);
        }
        StateChanged?.Invoke();
    }

    public void SetSharingEnabled(bool enabled)
    {
        _sharingEnabled = enabled;
        if (!enabled)
        {
            SwitchToHost(silent: true);
            _statusMessage = "KeyBridge sharing paused";
            _log.Info("Routing", "Global keyboard sharing disabled.");
            NotificationRequested?.Invoke("KeyBridge", "Keyboard sharing paused (Laptop active)", false);
        }
        else
        {
            SyncShortcutsToKeyboard();
            _statusMessage = _activeDeviceId == null ? "Keyboard active on Laptop" : _statusMessage;
            _log.Info("Routing", "Global keyboard sharing enabled.");
            NotificationRequested?.Invoke("KeyBridge", "Keyboard sharing enabled", false);
        }
        StateChanged?.Invoke();
    }

    public void SetShortcutInterceptionPaused(bool paused)
    {
        if (paused)
        {
            _keyboard.SetOptions(false, _devices.Settings.MultimediaForwarding, _devices.Settings.FunctionKeyForwarding);
        }
        else
        {
            SyncShortcutsToKeyboard();
        }
    }

    public Task SendTestTypingAsync(string bluetoothDeviceId) =>
        _bluetooth.SendAsciiTestTextAsync(bluetoothDeviceId, "KeyBridge OK");

    public void SyncShortcutsToKeyboard()
    {
        var bindings = new List<ShortcutBinding>();
        var settings = _devices.Settings;

        if (ShortcutHelper.TryParse(settings.GlobalSwitchShortcut, out var toggleChord))
        {
            bindings.Add(new ShortcutBinding(ActionToggle, toggleChord));
        }
        if (ShortcutHelper.TryParse(settings.SwitchToHostShortcut, out var hostChord))
        {
            bindings.Add(new ShortcutBinding(ActionHost, hostChord));
        }
        if (ShortcutHelper.TryParse(settings.CycleDeviceShortcut, out var cycleChord))
        {
            bindings.Add(new ShortcutBinding(ActionCycleNext, cycleChord));
        }
        if (ShortcutHelper.TryParse(settings.ToggleSharingShortcut, out var pauseChord))
        {
            bindings.Add(new ShortcutBinding(ActionToggleSharing, pauseChord));
        }
        if (ShortcutHelper.TryParse(settings.OpenWindowShortcut, out var openChord))
        {
            bindings.Add(new ShortcutBinding(ActionOpenWindow, openChord));
        }
        if (ShortcutHelper.TryParse(settings.PasteClipboardShortcut, out var pasteChord))
        {
            bindings.Add(new ShortcutBinding(ActionPasteClipboard, pasteChord));
        }
        foreach (var dev in _devices.GetDevicesSnapshot())
        {
            if (ShortcutHelper.TryParse(dev.Shortcut, out var devChord))
            {
                bindings.Add(new ShortcutBinding(ActionDevicePrefix + dev.Id, devChord));
            }
        }

        _keyboard.UpdateShortcuts(bindings);

        var activeDev = _activeDeviceId.HasValue ? _devices.FindById(_activeDeviceId.Value) : null;
        _keyboard.SetOptions(
            true,
            activeDev?.MultimediaForwarding ?? settings.MultimediaForwarding,
            activeDev?.FunctionKeyForwarding ?? settings.FunctionKeyForwarding);
    }

    public bool SwitchToHost(bool silent = false)
    {
        lock (_switchGate)
        {
            if (_routingState == InputRoutingState.HostActive && _activeDeviceId == null)
            {
                return true;
            }

            _routingState = InputRoutingState.Switching;
            var prevBtId = _activeBluetoothId;
            _keyboard.SetForwarding(false);

            if (!string.IsNullOrEmpty(prevBtId))
            {
                _ = _bluetooth.SendKeyboardReportAsync(prevBtId, new byte[8]);
                _ = _bluetooth.SendConsumerReportAsync(prevBtId, 0);
            }

            _activeDeviceId = null;
            _activeBluetoothId = null;
            _devices.SetActiveDevice(null);
            _routingState = InputRoutingState.HostActive;
            _statusMessage = "Keyboard switched to Laptop";
            _log.Info("Routing", "Switched input to Laptop (HOST_ACTIVE).");
        }

        if (!silent && _devices.Settings.ShowSwitchNotifications)
        {
            NotificationRequested?.Invoke("KeyBridge", "Keyboard switched to Laptop", false);
        }
        StateChanged?.Invoke();
        return true;
    }

    public bool SwitchToDevice(Guid deviceId, bool silent = false)
    {
        ClientDevice? target;
        lock (_switchGate)
        {
            if (!_sharingEnabled)
            {
                NotificationRequested?.Invoke("KeyBridge", "KeyBridge is disabled. Enable it to switch devices.", false);
                return false;
            }

            target = _devices.FindById(deviceId);
            if (target == null)
            {
                return false;
            }

            if (target.ConnectionStatus != DeviceConnectionStatus.Connected
                && target.ConnectionStatus != DeviceConnectionStatus.Active)
            {
                _statusMessage = $"Cannot switch: {target.Name} is disconnected";
                _log.Warn("Routing", $"Switch blocked; target '{target.Name}' is {target.ConnectionStatus}.");
                NotificationRequested?.Invoke(
                    "Device Disconnected",
                    $"{target.Name} is not connected. Reconnect it in Bluetooth settings or wake the device.",
                    true);
                StateChanged?.Invoke();
                return false;
            }

            _routingState = InputRoutingState.Switching;
            var prevBtId = _activeBluetoothId;
            _keyboard.SetForwarding(false);

            if (!string.IsNullOrEmpty(prevBtId))
            {
                _ = _bluetooth.SendKeyboardReportAsync(prevBtId, new byte[8]);
                _ = _bluetooth.SendConsumerReportAsync(prevBtId, 0);
            }

            _activeDeviceId = target.Id;
            _activeBluetoothId = target.BluetoothIdentifier;
            _lastClientDeviceId = target.Id;

            _keyboard.SetOptions(
                _sharingEnabled,
                target.MultimediaForwarding && _devices.Settings.MultimediaForwarding,
                target.FunctionKeyForwarding && _devices.Settings.FunctionKeyForwarding);

            _devices.SetActiveDevice(target.Id);
            _keyboard.SetForwarding(true);
            _routingState = InputRoutingState.ClientActive;
            _statusMessage = $"Keyboard active on {target.Name}";
            _log.Info("Routing", $"Switched input to '{target.Name}' (CLIENT_ACTIVE).");
        }

        if (!silent && _devices.Settings.ShowSwitchNotifications)
        {
            NotificationRequested?.Invoke("KeyBridge", $"Keyboard switched to {target.Name}", false);
        }
        StateChanged?.Invoke();
        return true;
    }

    public void ToggleHostAndLastDevice()
    {
        if (_activeDeviceId.HasValue)
        {
            SwitchToHost();
            return;
        }

        var devices = _devices.GetDevicesSnapshot();
        var candidate = (_lastClientDeviceId.HasValue ? _devices.FindById(_lastClientDeviceId.Value) : null)
            ?? devices.FirstOrDefault(d => d.ConnectionStatus == DeviceConnectionStatus.Connected)
            ?? devices.FirstOrDefault();

        if (candidate != null)
        {
            SwitchToDevice(candidate.Id);
        }
        else
        {
            NotificationRequested?.Invoke("No Paired Device", "Add a Bluetooth device in KeyBridge first.", false);
        }
    }

    public void CycleNextDevice()
    {
        if (!_sharingEnabled)
        {
            NotificationRequested?.Invoke("KeyBridge", "KeyBridge is paused. Press your Pause/Resume shortcut or enable it in tray.", false);
            return;
        }

        var connected = _devices.GetDevicesSnapshot()
            .Where(d => d.ConnectionStatus is DeviceConnectionStatus.Connected or DeviceConnectionStatus.Active)
            .ToList();

        if (connected.Count == 0)
        {
            if (_activeDeviceId != null) SwitchToHost();
            else NotificationRequested?.Invoke("KeyBridge", "No connected Bluetooth devices available.", false);
            return;
        }

        if (!_activeDeviceId.HasValue)
        {
            SwitchToDevice(connected[0].Id);
            return;
        }

        int currentIdx = connected.FindIndex(d => d.Id == _activeDeviceId.Value);
        if (currentIdx < 0 || currentIdx + 1 >= connected.Count)
        {
            SwitchToHost();
        }
        else
        {
            SwitchToDevice(connected[currentIdx + 1].Id);
        }
    }

    public void RefreshLanClipboardBridge()
    {
        var s = _devices.Settings;
        _clipboard.ConfigureLanBridge(s.EnableLanClipboardBridge, s.LanClipboardPort, s.LanClipboardToken);
        StateChanged?.Invoke();
    }

    public async Task PasteWindowsClipboardToDeviceAsync(Guid? targetDeviceId = null)
    {
        if (System.Threading.Interlocked.CompareExchange(ref _isPasting, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var devices = _devices.GetDevicesSnapshot();
            var target = (targetDeviceId.HasValue ? _devices.FindById(targetDeviceId.Value) : null)
                ?? (_activeDeviceId.HasValue ? _devices.FindById(_activeDeviceId.Value) : null)
                ?? (_lastClientDeviceId.HasValue ? _devices.FindById(_lastClientDeviceId.Value) : null)
                ?? devices.FirstOrDefault(d => d.ConnectionStatus is DeviceConnectionStatus.Connected or DeviceConnectionStatus.Active);

            if (target == null || target.ConnectionStatus is not (DeviceConnectionStatus.Connected or DeviceConnectionStatus.Active))
            {
                NotificationRequested?.Invoke("Paste Failed", "No connected Bluetooth device available to paste into.", true);
                return;
            }

            var text = _getClipboardText();
            if (string.IsNullOrEmpty(text))
            {
                NotificationRequested?.Invoke("Clipboard Empty", "Windows clipboard does not contain text to paste.", false);
                return;
            }

            const int maxChars = 4000;
            bool truncated = text.Length > maxChars;
            if (truncated) text = text[..maxChars];

            _keyboard.ReleaseAllClientKeys();
            await _bluetooth.SendKeyboardReportAsync(target.BluetoothIdentifier, new byte[8]).ConfigureAwait(false);
            await Task.Delay(30).ConfigureAwait(false);

            var (sent, skipped) = await _bluetooth.SendTextAsKeystrokesAsync(target.BluetoothIdentifier, text).ConfigureAwait(false);
            _log.Info("Clipboard", $"HID pasted {sent} chars (skipped {skipped}) to '{target.Name}'.");

            if (_devices.Settings.ShowSwitchNotifications)
            {
                var suffix = skipped > 0 ? $" ({skipped} unsupported chars skipped)" : "";
                NotificationRequested?.Invoke("KeyBridge Paste", $"Pasted {sent} chars to {target.Name}{suffix}.", false);
            }
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _isPasting, 0);
        }
    }

    private void OnShortcutTriggered(string actionId)
    {
        if (actionId == ActionToggle)
        {
            ToggleHostAndLastDevice();
        }
        else if (actionId == ActionHost)
        {
            SwitchToHost();
        }
        else if (actionId == ActionCycleNext)
        {
            CycleNextDevice();
        }
        else if (actionId == ActionToggleSharing)
        {
            SetSharingEnabled(!_sharingEnabled);
        }
        else if (actionId == ActionOpenWindow)
        {
            OpenWindowRequested?.Invoke();
        }
        else if (actionId == ActionPasteClipboard)
        {
            _ = PasteWindowsClipboardToDeviceAsync();
        }
        else if (actionId.StartsWith(ActionDevicePrefix, StringComparison.Ordinal))
        {
            if (Guid.TryParse(actionId.AsSpan(ActionDevicePrefix.Length), out var devId))
            {
                SwitchToDevice(devId);
            }
        }
    }

    private void OnKeyboardReportReady(byte[] report)
    {
        var btId = _activeBluetoothId;
        if (string.IsNullOrEmpty(btId) || _routingState != InputRoutingState.ClientActive) return;
        _ = _bluetooth.SendKeyboardReportAsync(btId, report);
    }

    private void OnConsumerReportReady(byte consumerMask)
    {
        var btId = _activeBluetoothId;
        if (string.IsNullOrEmpty(btId) || _routingState != InputRoutingState.ClientActive) return;
        _ = _bluetooth.SendConsumerReportAsync(btId, consumerMask);
    }

    private void OnClientConnectionStateChanged(string bluetoothId, bool isConnected)
    {
        if (isConnected)
        {
            _devices.UpdateConnectionStatus(bluetoothId, DeviceConnectionStatus.Connected);
            StateChanged?.Invoke();
            return;
        }

        bool wasActiveTarget = false;
        string deviceLabel = "Bluetooth device";

        lock (_switchGate)
        {
            var matched = _devices.FindByBluetoothId(bluetoothId);
            if (matched != null) deviceLabel = matched.Name;

            if (_activeDeviceId.HasValue && matched != null && _activeDeviceId.Value == matched.Id)
            {
                wasActiveTarget = true;
                _keyboard.SetForwarding(false);
                _activeDeviceId = null;
                _activeBluetoothId = null;
                _routingState = InputRoutingState.HostActive;
                _statusMessage = $"Disconnected from {deviceLabel}. Returned to Laptop.";
            }
        }

        _devices.UpdateConnectionStatus(bluetoothId, DeviceConnectionStatus.Disconnected);
        if (wasActiveTarget)
        {
            _devices.SetActiveDevice(null);
            _log.Warn("Routing", $"Active target '{deviceLabel}' disconnected; restored Laptop input.");
            NotificationRequested?.Invoke(
                "Device Disconnected",
                $"{deviceLabel} disconnected. Keyboard returned to Laptop.",
                true);
        }
        StateChanged?.Invoke();
    }

    private void OnRadioStateChanged(bool isOn)
    {
        if (!isOn)
        {
            bool wasClientActive;
            lock (_switchGate)
            {
                wasClientActive = _activeDeviceId.HasValue;
                _keyboard.SetForwarding(false);
                _activeDeviceId = null;
                _activeBluetoothId = null;
                _routingState = InputRoutingState.HostActive;
                _statusMessage = "Bluetooth is turned off";
            }

            foreach (var d in _devices.GetDevicesSnapshot())
            {
                _devices.UpdateConnectionStatus(d.BluetoothIdentifier, DeviceConnectionStatus.Disconnected);
            }
            if (wasClientActive)
            {
                _devices.SetActiveDevice(null);
                NotificationRequested?.Invoke("Bluetooth Turned Off", "Keyboard input returned to Laptop.", true);
            }
        }
        else if (_devices.Settings.AutoAdvertising)
        {
            _ = Task.Run(() => _bluetooth.InitializeAndStartAdvertisingAsync(true));
            _statusMessage = "Keyboard active on Laptop";
        }
        StateChanged?.Invoke();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _log.Info("Power", "System resumed from sleep; reinstalling keyboard hook and verifying Bluetooth advertising.");
            _keyboard.ReinstallHook();
            if (_devices.Settings.AutoAdvertising)
            {
                _ = _bluetooth.InitializeAndStartAdvertisingAsync(true);
            }
        }
        else if (e.Mode == PowerModes.Suspend)
        {
            SwitchToHost(silent: true);
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect)
        {
            _log.Info("Session", $"Session event ({e.Reason}); refreshing keyboard hook.");
            _keyboard.ReinstallHook();
        }
        else if (e.Reason == SessionSwitchReason.SessionLock)
        {
            SwitchToHost(silent: true);
        }
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SwitchToHost(silent: true);
        _clipboard.Dispose();
        _keyboard.Dispose();
        _bluetooth.Dispose();
    }
}
