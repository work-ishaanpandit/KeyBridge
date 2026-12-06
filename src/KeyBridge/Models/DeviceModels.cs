using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace KeyBridge.Models;

public enum DeviceConnectionStatus
{
    NotPaired,
    Paired,
    Connecting,
    Connected,
    Active,
    Disconnected,
    Reconnecting,
    Error
}

public enum DeviceIconKind
{
    Tablet,
    Laptop,
    Smartphone,
    Other
}

public enum InputRoutingState
{
    HostActive,
    ClientActive,
    Switching,
    Disconnected,
    Error
}

public sealed class ClientDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "iPad";
    public string DeviceType { get; set; } = "iPadOS";
    public string BluetoothIdentifier { get; set; } = string.Empty;
    public string BluetoothAddress { get; set; } = string.Empty;

    [JsonIgnore]
    public DeviceConnectionStatus ConnectionStatus { get; set; } = DeviceConnectionStatus.Paired;

    [JsonIgnore]
    public bool IsActive { get; set; }

    public bool IsPaired { get; set; } = true;
    public bool AutoConnect { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public bool MultimediaForwarding { get; set; } = true;
    public bool FunctionKeyForwarding { get; set; } = true;
    public string Shortcut { get; set; } = "Ctrl + Alt + 1";
    public DeviceIconKind Icon { get; set; } = DeviceIconKind.Tablet;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastConnectedAt { get; set; }
}

public sealed class DiscoveredClientInfo
{
    public string DeviceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Address { get; init; } = string.Empty;
    public bool IsConnected { get; init; }
}

public sealed class AdapterCompatibilityReport
{
    public bool HasAdapter { get; init; }
    public string AdapterDeviceId { get; init; } = string.Empty;
    public string BluetoothAddress { get; init; } = string.Empty;
    public string HostDeviceName { get; init; } = Environment.MachineName;
    public bool IsRadioOn { get; init; }
    public bool IsLowEnergySupported { get; init; }
    public bool IsPeripheralRoleSupported { get; init; }
    public bool IsHidServicePublishable { get; init; }
    public string HidServiceError { get; init; } = string.Empty;
    public string SummaryMessage { get; init; } = string.Empty;
    public string NextSteps { get; init; } = string.Empty;
    public bool IsReady => HasAdapter && IsRadioOn && IsLowEnergySupported && IsPeripheralRoleSupported && IsHidServicePublishable;
}
