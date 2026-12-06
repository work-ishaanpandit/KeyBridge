using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeyBridge.Models;
using Microsoft.Win32;

namespace KeyBridge.Services;

public sealed class SettingsStore
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunName = "KeyBridge";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string AppDataDirectory { get; }
    public string ConfigFilePath { get; }

    public SettingsStore()
    {
        AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KeyBridge");
        Directory.CreateDirectory(AppDataDirectory);
        ConfigFilePath = Path.Combine(AppDataDirectory, "config.json");
    }

    public KeyBridgeConfig Load()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                var json = File.ReadAllText(ConfigFilePath);
                var loaded = JsonSerializer.Deserialize<KeyBridgeConfig>(json, JsonOptions);
                if (loaded != null)
                {
                    loaded.Settings ??= new UserSettings();
                    loaded.Devices ??= new();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to fresh default config if corrupted.
        }
        return new KeyBridgeConfig();
    }

    public void Save(KeyBridgeConfig config)
    {
        var json = JsonSerializer.Serialize(config, JsonOptions);
        var tmp = ConfigFilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigFilePath, overwrite: true);
    }

    public void ApplyStartupSetting(bool launchAtStartup)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return;

            if (launchAtStartup)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(AppRunName, $"\"{exePath}\" --minimized");
                }
            }
            else
            {
                key.DeleteValue(AppRunName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Startup registry access may be restricted by policy.
        }
    }
}
