using System;
using System.Collections.Generic;
using System.Linq;
using KeyBridge.Models;

namespace KeyBridge.Services;

public sealed class DeviceManager
{
    public const int MaxSavedDevices = 3;

    private readonly object _gate = new();
    private readonly SettingsStore _store;
    private KeyBridgeConfig _config;

    public event Action? StateChanged;

    public DeviceManager(SettingsStore store)
    {
        _store = store;
        _config = _store.Load();
    }

    public UserSettings Settings
    {
        get
        {
            lock (_gate)
            {
                return _config.Settings;
            }
        }
    }

    public IReadOnlyList<ClientDevice> GetDevicesSnapshot()
    {
        lock (_gate)
        {
            return _config.Devices.ToList();
        }
    }

    public bool CanAddDevice
    {
        get
        {
            lock (_gate)
            {
                return _config.Devices.Count < MaxSavedDevices;
            }
        }
    }

    public ClientDevice? GetActiveDevice()
    {
        lock (_gate)
        {
            return _config.Devices.FirstOrDefault(d => d.IsActive);
        }
    }

    public ClientDevice? FindById(Guid id)
    {
        lock (_gate)
        {
            return _config.Devices.FirstOrDefault(d => d.Id == id);
        }
    }

    public ClientDevice? FindByBluetoothId(string bluetoothDeviceId)
    {
        if (string.IsNullOrWhiteSpace(bluetoothDeviceId)) return null;
        lock (_gate)
        {
            return _config.Devices.FirstOrDefault(d =>
                string.Equals(d.BluetoothIdentifier, bluetoothDeviceId, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(d.BluetoothAddress)
                    && bluetoothDeviceId.EndsWith(d.BluetoothAddress, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public ClientDevice AddOrUpdateDevice(
        string name,
        string bluetoothId,
        string bluetoothAddress,
        DeviceIconKind icon,
        string? shortcut,
        bool isConnected)
    {
        ClientDevice result;
        lock (_gate)
        {
            var existing = _config.Devices.FirstOrDefault(d =>
                string.Equals(d.BluetoothIdentifier, bluetoothId, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(bluetoothAddress)
                    && string.Equals(d.BluetoothAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase)));

            if (existing != null)
            {
                existing.Name = string.IsNullOrWhiteSpace(name) ? existing.Name : name.Trim();
                existing.BluetoothIdentifier = bluetoothId;
                existing.BluetoothAddress = bluetoothAddress;
                existing.Icon = icon;
                if (!string.IsNullOrWhiteSpace(shortcut))
                {
                    existing.Shortcut = ShortcutHelper.Normalize(shortcut);
                }
                existing.IsPaired = true;
                existing.ConnectionStatus = isConnected ? DeviceConnectionStatus.Connected : DeviceConnectionStatus.Disconnected;
                if (isConnected) existing.LastConnectedAt = DateTimeOffset.UtcNow;
                result = existing;
            }
            else
            {
                if (_config.Devices.Count >= MaxSavedDevices)
                {
                    throw new InvalidOperationException($"MVP limit reached: you can save at most {MaxSavedDevices} devices.");
                }

                var assignedShortcut = string.IsNullOrWhiteSpace(shortcut)
                    ? SuggestNextDeviceShortcutLocked()
                    : ShortcutHelper.Normalize(shortcut);

                result = new ClientDevice
                {
                    Name = string.IsNullOrWhiteSpace(name) ? "iPad" : name.Trim(),
                    DeviceType = icon == DeviceIconKind.Tablet ? "iPadOS / Tablet" : icon.ToString(),
                    BluetoothIdentifier = bluetoothId,
                    BluetoothAddress = bluetoothAddress,
                    Icon = icon,
                    Shortcut = assignedShortcut,
                    IsPaired = true,
                    AutoConnect = _config.Settings.AutoReconnect,
                    AutoReconnect = _config.Settings.AutoReconnect,
                    MultimediaForwarding = _config.Settings.MultimediaForwarding,
                    FunctionKeyForwarding = _config.Settings.FunctionKeyForwarding,
                    ConnectionStatus = isConnected ? DeviceConnectionStatus.Connected : DeviceConnectionStatus.Disconnected,
                    CreatedAt = DateTimeOffset.UtcNow,
                    LastConnectedAt = isConnected ? DateTimeOffset.UtcNow : null,
                };
                _config.Devices.Add(result);
            }

            _store.Save(_config);
        }

        StateChanged?.Invoke();
        return result;
    }

    public bool RemoveDevice(Guid id)
    {
        bool removed;
        lock (_gate)
        {
            removed = _config.Devices.RemoveAll(d => d.Id == id) > 0;
            if (removed)
            {
                _store.Save(_config);
            }
        }
        if (removed) StateChanged?.Invoke();
        return removed;
    }

    public void UpdateDevice(Guid id, Action<ClientDevice> updateAction)
    {
        lock (_gate)
        {
            var dev = _config.Devices.FirstOrDefault(d => d.Id == id);
            if (dev == null) return;
            updateAction(dev);
            _store.Save(_config);
        }
        StateChanged?.Invoke();
    }

    public void UpdateConnectionStatus(string bluetoothId, DeviceConnectionStatus status)
    {
        bool changed = false;
        lock (_gate)
        {
            foreach (var d in _config.Devices)
            {
                if (string.Equals(d.BluetoothIdentifier, bluetoothId, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(d.BluetoothAddress)
                        && bluetoothId.EndsWith(d.BluetoothAddress, StringComparison.OrdinalIgnoreCase)))
                {
                    if (d.ConnectionStatus != status)
                    {
                        d.ConnectionStatus = status;
                        if (status == DeviceConnectionStatus.Connected)
                        {
                            d.LastConnectedAt = DateTimeOffset.UtcNow;
                        }
                        if (status is DeviceConnectionStatus.Disconnected or DeviceConnectionStatus.Error)
                        {
                            d.IsActive = false;
                        }
                        changed = true;
                    }
                }
            }
        }
        if (changed) StateChanged?.Invoke();
    }

    public void SetActiveDevice(Guid? activeDeviceId)
    {
        lock (_gate)
        {
            foreach (var d in _config.Devices)
            {
                bool shouldBeActive = activeDeviceId.HasValue && d.Id == activeDeviceId.Value;
                d.IsActive = shouldBeActive;
                if (shouldBeActive)
                {
                    d.ConnectionStatus = DeviceConnectionStatus.Active;
                }
                else if (d.ConnectionStatus == DeviceConnectionStatus.Active)
                {
                    d.ConnectionStatus = DeviceConnectionStatus.Connected;
                }
            }
        }
        StateChanged?.Invoke();
    }

    public void UpdateSettings(Action<UserSettings> updateAction)
    {
        bool startupChanged;
        bool launchAtStartup;
        lock (_gate)
        {
            var prevStartup = _config.Settings.LaunchAtStartup;
            updateAction(_config.Settings);
            launchAtStartup = _config.Settings.LaunchAtStartup;
            startupChanged = prevStartup != launchAtStartup;
            _store.Save(_config);
        }

        if (startupChanged)
        {
            _store.ApplyStartupSetting(launchAtStartup);
        }
        StateChanged?.Invoke();
    }

    public string? FindShortcutConflict(string candidateShortcut, Guid? ignoreDeviceId = null, string? ignoreGlobalAction = null)
    {
        var normalized = ShortcutHelper.Normalize(candidateShortcut);
        if (string.IsNullOrEmpty(normalized)) return "Invalid or incomplete key combination.";

        lock (_gate)
        {
            var globals = new (string ActionKey, string Label, string Value)[]
            {
                ("toggle", "Toggle Laptop ↔ Last Device", _config.Settings.GlobalSwitchShortcut),
                ("host", "Switch to Laptop", _config.Settings.SwitchToHostShortcut),
                ("cycle", "Cycle Next Device", _config.Settings.CycleDeviceShortcut),
                ("pause", "Pause / Resume KeyBridge", _config.Settings.ToggleSharingShortcut),
                ("open", "Open KeyBridge Window", _config.Settings.OpenWindowShortcut),
                ("paste", "Paste Clipboard to Active Device", _config.Settings.PasteClipboardShortcut),
            };

            foreach (var (actionKey, label, value) in globals)
            {
                if (string.Equals(actionKey, ignoreGlobalAction, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(ShortcutHelper.Normalize(value), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return $"Conflicts with '{label}' shortcut ({value}).";
                }
            }

            foreach (var dev in _config.Devices)
            {
                if (ignoreDeviceId.HasValue && dev.Id == ignoreDeviceId.Value) continue;
                if (string.Equals(ShortcutHelper.Normalize(dev.Shortcut), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return $"Conflicts with device '{dev.Name}' shortcut ({dev.Shortcut}).";
                }
            }
        }
        return null;
    }

    private string SuggestNextDeviceShortcutLocked()
    {
        var used = new HashSet<string>(
            _config.Devices.Select(d => ShortcutHelper.Normalize(d.Shortcut)),
            StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i <= MaxSavedDevices; i++)
        {
            var candidate = $"Ctrl + Alt + {i}";
            if (!used.Contains(candidate)) return candidate;
        }
        return string.Empty;
    }
}
