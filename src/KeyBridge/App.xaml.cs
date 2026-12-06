using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using KeyBridge.Services;

namespace KeyBridge;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = "KeyBridge.SingleInstance.Mutex";
    private const string ShowWindowEventName = "KeyBridge.ShowWindow.Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;

    private DiagnosticLogger? _logger;
    private SettingsStore? _settingsStore;
    private DeviceManager? _deviceManager;
    private BluetoothHidManager? _bluetoothManager;
    private KeyboardInputManager? _keyboardManager;
    private ClipboardBridgeService? _clipboardService;
    private KeyBridgeCoordinator? _coordinator;
    private TrayService? _trayService;
    private MainWindow? _mainWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ShowWindowEventName);
                evt.Set();
            }
            catch
            {
                // Ignore if primary instance is still initializing.
            }
            Shutdown();
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        _ipcCts = new CancellationTokenSource();
        StartShowWindowListener(_ipcCts.Token);

        _settingsStore = new SettingsStore();
        _logger = new DiagnosticLogger(_settingsStore.AppDataDirectory);
        _logger.Info("App", "KeyBridge starting.");
        DispatcherUnhandledException += (_, exArgs) =>
        {
            _logger?.Error("UI", $"Unhandled Dispatcher exception: {exArgs.Exception}");
        };
        _deviceManager = new DeviceManager(_settingsStore);
        _settingsStore.ApplyStartupSetting(_deviceManager.Settings.LaunchAtStartup);

        _bluetoothManager = new BluetoothHidManager(_logger);
        _keyboardManager = new KeyboardInputManager();
        _clipboardService = new ClipboardBridgeService(
            _logger,
            () => Dispatcher.Invoke(() =>
            {
                try { return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null; }
                catch { return null; }
            }),
            text => Dispatcher.Invoke(() =>
            {
                try { System.Windows.Clipboard.SetText(text); }
                catch { }
            }));
        _coordinator = new KeyBridgeCoordinator(
            _logger,
            _deviceManager,
            _bluetoothManager,
            _keyboardManager,
            _clipboardService,
            () => Dispatcher.Invoke(() =>
            {
                try { return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null; }
                catch { return null; }
            }));

        ThemeManager.ApplyTheme(_deviceManager.Settings.Theme);

        _trayService = new TrayService(_coordinator, _deviceManager);
        _mainWindow = new MainWindow(_logger, _deviceManager, _bluetoothManager, _coordinator, _clipboardService);
        _logger.Info("App", "UI and tray constructed.");

        _trayService.OpenRequested += () => Dispatcher.Invoke(ShowMainWindow);
        _trayService.SettingsRequested += () => Dispatcher.Invoke(() =>
        {
            ShowMainWindow();
            _mainWindow?.NavigateToSettings();
        });
        _trayService.ExitRequested += () => Dispatcher.Invoke(ExitApplication);

        _coordinator.OpenWindowRequested += () => Dispatcher.BeginInvoke(ShowMainWindow);
        _coordinator.StateChanged += () => Dispatcher.BeginInvoke(() => _trayService?.Refresh());
        _coordinator.NotificationRequested += (title, msg, isErr) =>
            Dispatcher.BeginInvoke(() => _trayService?.ShowNotification(title, msg, isErr));

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            || _deviceManager.Settings.StartMinimized;

        if (!startMinimized)
        {
            _mainWindow.Show();
            _logger.Info("App", "MainWindow shown.");
        }

        try
        {
            _logger.Info("App", "Calling coordinator.InitializeAsync.");
            await Task.Run(() => _coordinator.InitializeAsync());
            _logger.Info("App", "coordinator.InitializeAsync completed.");
        }
        catch (Exception ex)
        {
            _logger?.Error("Startup", $"Initialization failed: {ex}");
        }
    }

    private void StartShowWindowListener(CancellationToken token)
    {
        Task.Run(() =>
        {
            while (!token.IsCancellationRequested && _showWindowEvent != null)
            {
                int signaled = WaitHandle.WaitAny([_showWindowEvent, token.WaitHandle]);
                if (signaled == 0 && !token.IsCancellationRequested)
                {
                    Dispatcher.Invoke(ShowMainWindow);
                }
            }
        }, token);
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null) return;
        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
    }

    public void ExitApplication()
    {
        _ipcCts?.Cancel();
        _showWindowEvent?.Dispose();
        _trayService?.Dispose();
        _coordinator?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
