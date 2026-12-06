using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using KeyBridge.Models;

namespace KeyBridge.Services;

public sealed record ShortcutBinding(string ActionId, KeyChord Chord);

public sealed class KeyboardInputManager : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int WM_QUIT = 0x0012;
    private const int WM_APP_REINSTALL = 0x8001;
    private const uint LLKHF_INJECTED = 0x10;

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint idThread, uint Msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private readonly object _gate = new();
    private readonly List<ShortcutBinding> _shortcuts = new();
    private readonly HashSet<int> _hostPressedVks = new();
    private readonly HashSet<int> _clientPressedVks = new();
    private readonly HashSet<int> _suppressedShortcutVks = new();
    private readonly List<byte> _heldClientKeys = new(6);
    private readonly BlockingCollection<Action> _dispatchQueue = new();

    private byte _heldClientModifiers;
    private byte _heldConsumerMask;
    private volatile bool _forwardingEnabled;
    private volatile bool _shortcutsEnabled = true;
    private volatile bool _multimediaEnabled = true;
    private volatile bool _functionKeysEnabled = true;

    private Thread? _hookThread;
    private Thread? _dispatchThread;
    private uint _hookThreadId;
    private nint _hookHandle;
    private LowLevelKeyboardProc? _hookDelegate;
    private readonly ManualResetEventSlim _startedEvent = new(false);
    private string? _startupError;

    public event Action<string>? ShortcutTriggered;
    public event Action<byte[]>? KeyboardReportReady;
    public event Action<byte>? ConsumerReportReady;
    public event Action<string>? HookError;

    public bool IsHookRunning => _hookHandle != nint.Zero;

    public void Start()
    {
        if (_hookThread != null) return;

        _dispatchThread = new Thread(DispatchLoop)
        {
            IsBackground = true,
            Name = "KeyBridge-InputDispatch"
        };
        _dispatchThread.Start();

        _startedEvent.Reset();
        _startupError = null;
        _hookThread = new Thread(HookThreadLoop)
        {
            IsBackground = true,
            Name = "KeyBridge-KeyboardHook",
            Priority = ThreadPriority.Highest
        };
        _hookThread.Start();
        _startedEvent.Wait(TimeSpan.FromSeconds(3));
        if (!string.IsNullOrEmpty(_startupError))
        {
            HookError?.Invoke(_startupError);
        }
    }

    public void ReinstallHook()
    {
        lock (_gate)
        {
            _hostPressedVks.Clear();
            _suppressedShortcutVks.Clear();
        }
        if (_hookThreadId != 0)
        {
            PostThreadMessageW(_hookThreadId, WM_APP_REINSTALL, 0, 0);
        }
    }

    public void UpdateShortcuts(IEnumerable<ShortcutBinding> bindings)
    {
        lock (_gate)
        {
            _shortcuts.Clear();
            _shortcuts.AddRange(bindings);
        }
    }

    public void SetOptions(bool shortcutsEnabled, bool multimediaEnabled, bool functionKeysEnabled)
    {
        _shortcutsEnabled = shortcutsEnabled;
        _multimediaEnabled = multimediaEnabled;
        _functionKeysEnabled = functionKeysEnabled;
    }

    public void SetForwarding(bool enabled)
    {
        bool hadClientState = false;
        lock (_gate)
        {
            if (_forwardingEnabled && !enabled)
            {
                hadClientState = _heldClientModifiers != 0 || _heldClientKeys.Count > 0 || _heldConsumerMask != 0;
            }
            _forwardingEnabled = enabled;
            if (!enabled)
            {
                _heldClientModifiers = 0;
                _heldClientKeys.Clear();
                _heldConsumerMask = 0;
                _clientPressedVks.Clear();
            }
        }

        if (hadClientState || !enabled)
        {
            EnqueueReport(new byte[8], 0);
        }
    }

    public void ReleaseAllClientKeys()
    {
        lock (_gate)
        {
            _heldClientModifiers = 0;
            _heldClientKeys.Clear();
            _heldConsumerMask = 0;
            _clientPressedVks.Clear();
        }
        EnqueueReport(new byte[8], 0);
    }

    private void DispatchLoop()
    {
        try
        {
            foreach (var work in _dispatchQueue.GetConsumingEnumerable())
            {
                try
                {
                    work();
                }
                catch
                {
                    // Never allow subscriber exceptions to terminate the dispatch loop.
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Completed on dispose.
        }
    }

    private void EnqueueReport(byte[]? kbdReport, byte? consumerMask)
    {
        if (_dispatchQueue.IsAddingCompleted) return;
        if (kbdReport != null)
        {
            _dispatchQueue.Add(() => KeyboardReportReady?.Invoke(kbdReport));
        }
        if (consumerMask.HasValue)
        {
            var mask = consumerMask.Value;
            _dispatchQueue.Add(() => ConsumerReportReady?.Invoke(mask));
        }
    }

    private void EnqueueShortcut(string actionId)
    {
        if (_dispatchQueue.IsAddingCompleted) return;
        _dispatchQueue.Add(() => ShortcutTriggered?.Invoke(actionId));
    }

    private static bool IsAsyncDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void HookThreadLoop()
    {
        _hookThreadId = GetCurrentThreadId();
        _hookDelegate = HookCallback;
        InstallHookInternal();
        _startedEvent.Set();

        if (_hookHandle == nint.Zero)
        {
            return;
        }

        while (GetMessageW(out var msg, nint.Zero, 0, 0) > 0)
        {
            if (msg.message == WM_APP_REINSTALL)
            {
                if (_hookHandle != nint.Zero)
                {
                    UnhookWindowsHookEx(_hookHandle);
                    _hookHandle = nint.Zero;
                }
                InstallHookInternal();
                continue;
            }
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        if (_hookHandle != nint.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = nint.Zero;
        }
    }

    private void InstallHookInternal()
    {
        var hMod = GetModuleHandleW(null);
        _hookHandle = SetWindowsHookExW(WH_KEYBOARD_LL, _hookDelegate!, hMod, 0);
        if (_hookHandle == nint.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            _startupError = $"Keyboard hook registration failed (Win32 error {err}: {new Win32Exception(err).Message}).";
        }
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        if ((kb.flags & LLKHF_INJECTED) != 0)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        int msg = (int)wParam;
        bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool isUp = msg is WM_KEYUP or WM_SYSKEYUP;
        if (!isDown && !isUp)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        int vk = (int)kb.vkCode;
        string? triggeredAction = null;
        byte[]? kbdReportToSend = null;
        byte? consumerToSend = null;
        bool swallow = false;

        lock (_gate)
        {
            // 1. Always swallow matching key-ups for intercepted shortcuts.
            if (isUp && _suppressedShortcutVks.Remove(vk))
            {
                return 1;
            }

            // 2. Evaluate configured global shortcuts:
            //    - In HOST_ACTIVE, modifiers pass through to Windows -> GetAsyncKeyState reflects true hardware state (immune to missed key-ups).
            //    - In CLIENT_ACTIVE, modifiers are swallowed (so GetAsyncKeyState doesn't see them) -> _heldClientModifiers tracks them.
            if (isDown && _shortcutsEnabled && !ShortcutHelper.IsModifierVk(vk))
            {
                bool ctrl = ((_heldClientModifiers & 0x11) != 0) || IsAsyncDown(0xA2) || IsAsyncDown(0xA3) || IsAsyncDown(0x11);
                bool alt = ((_heldClientModifiers & 0x44) != 0) || IsAsyncDown(0xA4) || IsAsyncDown(0xA5) || IsAsyncDown(0x12);
                bool shift = ((_heldClientModifiers & 0x22) != 0) || IsAsyncDown(0xA0) || IsAsyncDown(0xA1) || IsAsyncDown(0x10);
                bool win = ((_heldClientModifiers & 0x88) != 0) || IsAsyncDown(0x5B) || IsAsyncDown(0x5C);

                foreach (var binding in _shortcuts)
                {
                    if (binding.Chord.VirtualKey == vk
                        && binding.Chord.Ctrl == ctrl
                        && binding.Chord.Alt == alt
                        && binding.Chord.Shift == shift
                        && binding.Chord.Win == win)
                    {
                        triggeredAction = binding.ActionId;
                        _suppressedShortcutVks.Add(vk);
                        swallow = true;
                        break;
                    }
                }
            }

            if (triggeredAction != null)
            {
                if (_forwardingEnabled)
                {
                    _heldClientModifiers = 0;
                    _heldClientKeys.Clear();
                    _heldConsumerMask = 0;
                    _clientPressedVks.Clear();
                    kbdReportToSend = new byte[8];
                    consumerToSend = 0;
                }
            }
            else if (!_forwardingEnabled)
            {
                if (isDown)
                {
                    _hostPressedVks.Add(vk);
                    swallow = false;
                }
                else if (isUp)
                {
                    if (_clientPressedVks.Remove(vk))
                    {
                        swallow = true;
                    }
                    else
                    {
                        _hostPressedVks.Remove(vk);
                        swallow = false;
                    }
                }
            }
            else
            {
                if (isUp && _hostPressedVks.Remove(vk))
                {
                    swallow = false;
                }
                else
                {
                    swallow = true;
                    if (isDown) _clientPressedVks.Add(vk);
                    else if (isUp) _clientPressedVks.Remove(vk);

                    if (HidKeymap.ModifierBitByVk.TryGetValue(vk, out byte modBit))
                    {
                        if (isDown) _heldClientModifiers |= modBit;
                        else _heldClientModifiers &= (byte)~modBit;
                        kbdReportToSend = BuildKeyboardReport();
                    }
                    else if (HidKeymap.ConsumerBitByVk.TryGetValue(vk, out byte mediaBit))
                    {
                        if (_multimediaEnabled)
                        {
                            if (isDown) _heldConsumerMask |= mediaBit;
                            else _heldConsumerMask &= (byte)~mediaBit;
                            consumerToSend = _heldConsumerMask;
                        }
                    }
                    else if (HidKeymap.KeyUsageByVk.TryGetValue(vk, out byte usage))
                    {
                        if (!_functionKeysEnabled && HidKeymap.IsFunctionKeyVk(vk))
                        {
                            // Function key forwarding disabled for this client.
                        }
                        else
                        {
                            if (isDown)
                            {
                                if (!_heldClientKeys.Contains(usage) && _heldClientKeys.Count < 6)
                                {
                                    _heldClientKeys.Add(usage);
                                }
                            }
                            else if (isUp)
                            {
                                _heldClientKeys.Remove(usage);
                            }
                            kbdReportToSend = BuildKeyboardReport();
                        }
                    }
                }
            }
        }

        // Dispatch asynchronously so HookCallback always returns in microseconds (< 300ms LowLevelHooksTimeout).
        if (kbdReportToSend != null || consumerToSend.HasValue)
        {
            EnqueueReport(kbdReportToSend, consumerToSend);
        }
        if (triggeredAction != null)
        {
            EnqueueShortcut(triggeredAction);
        }

        return swallow ? 1 : CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private byte[] BuildKeyboardReport()
    {
        var report = new byte[8];
        report[0] = _heldClientModifiers;
        for (int i = 0; i < _heldClientKeys.Count && i < 6; i++)
        {
            report[2 + i] = _heldClientKeys[i];
        }
        return report;
    }

    public void Dispose()
    {
        ReleaseAllClientKeys();
        if (_hookThreadId != 0)
        {
            PostThreadMessageW(_hookThreadId, WM_QUIT, 0, 0);
            _hookThread?.Join(TimeSpan.FromSeconds(1));
        }
        _dispatchQueue.CompleteAdding();
        _dispatchThread?.Join(TimeSpan.FromSeconds(1));
        _dispatchQueue.Dispose();
        _startedEvent.Dispose();
    }
}
