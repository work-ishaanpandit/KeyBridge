using System;
using System.Collections.Generic;
using System.IO;

namespace KeyBridge.Services;

public sealed class DiagnosticLogger
{
    private readonly object _gate = new();
    private readonly List<string> _entries = new(300);
    private readonly string _logFilePath;
    private const int MaxEntries = 300;

    public event Action<string>? EntryAdded;

    public DiagnosticLogger(string appDataDir)
    {
        Directory.CreateDirectory(appDataDir);
        _logFilePath = Path.Combine(appDataDir, "keybridge.log");
    }

    public string LogFilePath => _logFilePath;

    public void Info(string category, string message) => Write("INFO", category, message);
    public void Warn(string category, string message) => Write("WARN", category, message);
    public void Error(string category, string message) => Write("ERROR", category, message);

    public IReadOnlyList<string> GetEntriesSnapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    private void Write(string level, string category, string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] [{level}] [{category}] {message}";
        lock (_gate)
        {
            _entries.Add(line);
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveAt(0);
            }
            try
            {
                File.AppendAllText(_logFilePath, line + Environment.NewLine);
            }
            catch
            {
                // Best-effort log persistence.
            }
        }
        EntryAdded?.Invoke(line);
    }
}
