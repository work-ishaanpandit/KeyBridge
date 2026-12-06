using System;
using System.Collections.Generic;

namespace KeyBridge.Models;

public enum AppThemeMode
{
    Dark,
    Light,
    System
}

public sealed class UserSettings
{
    public bool LaunchAtStartup { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool ShowSwitchNotifications { get; set; } = true;
    public string GlobalSwitchShortcut { get; set; } = "Ctrl + Alt + I";
    public string SwitchToHostShortcut { get; set; } = "Ctrl + Alt + 0";
    public string CycleDeviceShortcut { get; set; } = "Ctrl + Alt + N";
    public string ToggleSharingShortcut { get; set; } = "Ctrl + Alt + P";
    public string OpenWindowShortcut { get; set; } = "Ctrl + Alt + K";
    public string PasteClipboardShortcut { get; set; } = "Ctrl + Alt + V";
    public bool MultimediaForwarding { get; set; } = true;
    public bool FunctionKeyForwarding { get; set; } = true;
    public bool AutoAdvertising { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public bool EnableLanClipboardBridge { get; set; }
    public int LanClipboardPort { get; set; } = 52817;
    public string LanClipboardToken { get; set; } = Guid.NewGuid().ToString("N")[..16];
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public string HostKeyboardLayout { get; set; } = "US QWERTY (Windows Standard)";
    public string BluetoothDeviceName { get; set; } = Environment.MachineName;
}

public sealed class KeyBridgeConfig
{
    public int SchemaVersion { get; set; } = 1;
    public UserSettings Settings { get; set; } = new();
    public List<ClientDevice> Devices { get; set; } = new();
}
