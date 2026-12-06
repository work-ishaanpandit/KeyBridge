using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KeyBridge.Models;
using KeyBridge.Services;
using KeyBridge.Views;

namespace KeyBridge;

public partial class MainWindow : Window
{
    private readonly DiagnosticLogger _log;
    private readonly DeviceManager _devices;
    private readonly BluetoothHidManager _bluetooth;
    private readonly KeyBridgeCoordinator _coordinator;
    private readonly ClipboardBridgeService _clipboard;

    private bool _suppressUiEvents;
    private int _wizardStep = 1;
    private DiscoveredClientInfo? _wizardClient;
    private string _wizardShortcut = "Ctrl + Alt + 1";
    private Guid? _editingDeviceId;
    private string _editingDeviceShortcut = string.Empty;

    public MainWindow(
        DiagnosticLogger log,
        DeviceManager devices,
        BluetoothHidManager bluetooth,
        KeyBridgeCoordinator coordinator,
        ClipboardBridgeService clipboard)
    {
        _suppressUiEvents = true;
        InitializeComponent();
        _log = log;
        _devices = devices;
        _bluetooth = bluetooth;
        _coordinator = coordinator;
        _clipboard = clipboard;
        _suppressUiEvents = false;

        _coordinator.StateChanged += () => Dispatcher.BeginInvoke(RefreshAllUi);
        _bluetooth.ConnectedClientsChanged += clients => Dispatcher.BeginInvoke(() => RefreshWizardDetectedClients(clients));
        _log.EntryAdded += _ => Dispatcher.BeginInvoke(RefreshLogsIfVisible);

        Loaded += (_, _) =>
        {
            LoadGeneralSettingsIntoUi();
            RefreshAllUi();
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the UI window keeps KeyBridge running in the system tray; exit via tray menu.
        e.Cancel = true;
        Hide();
    }

    public void NavigateToSettings()
    {
        ShowView(SettingsView);
        LoadGeneralSettingsIntoUi();
        RefreshDiagnosticLogs();
    }

    private void ShowView(FrameworkElement viewToShow)
    {
        DashboardView.Visibility = viewToShow == DashboardView ? Visibility.Visible : Visibility.Collapsed;
        WizardView.Visibility = viewToShow == WizardView ? Visibility.Visible : Visibility.Collapsed;
        DeviceSettingsView.Visibility = viewToShow == DeviceSettingsView ? Visibility.Visible : Visibility.Collapsed;
        ShortcutsView.Visibility = viewToShow == ShortcutsView ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = viewToShow == SettingsView ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshAllUi()
    {
        _suppressUiEvents = true;
        try
        {
            GlobalSharingToggle.IsChecked = _coordinator.IsSharingEnabled;

            // Bluetooth Status Pill
            if (!_bluetooth.IsRadioOn)
            {
                SetBtPill("Bluetooth Off", "DangerBrush", "DangerTintBrush");
            }
            else if (_bluetooth.GetConnectedClientsSnapshot().Count > 0)
            {
                SetBtPill("BLE HID Connected", "SuccessBrush", "SuccessTintBrush");
            }
            else if (_bluetooth.IsAdvertising)
            {
                SetBtPill("BLE HID Advertising", "SuccessBrush", "SuccessTintBrush");
            }
            else
            {
                SetBtPill("BLE HID Standby", "WarningBrush", "WarningTintBrush");
            }

            // Host Card
            bool hostActive = _coordinator.ActiveDeviceId == null;
            HostShortcutText.Text = _devices.Settings.SwitchToHostShortcut;
            HostStatusText.Text = hostActive ? "Active" : "Standby";
            HostStatusBadge.Background = (System.Windows.Media.Brush)FindResource(hostActive ? "AccentTintBrush" : "BgElevatedBrush");
            HostStatusText.Foreground = (System.Windows.Media.Brush)FindResource(hostActive ? "AccentBrush" : "TextSecondaryBrush");
            HostCardBorder.BorderBrush = (System.Windows.Media.Brush)FindResource(hostActive ? "AccentBrush" : "BorderSubtleBrush");
            SwitchToHostBtn.Visibility = hostActive ? Visibility.Collapsed : Visibility.Visible;

            // Footer indicator
            var activeDev = _coordinator.ActiveDeviceId.HasValue
                ? _devices.FindById(_coordinator.ActiveDeviceId.Value)
                : null;
            if (!_coordinator.IsSharingEnabled)
            {
                FooterActiveText.Text = "Sharing Paused (Local keyboard)";
                FooterActiveDot.Fill = (System.Windows.Media.Brush)FindResource("TextMutedBrush");
            }
            else if (activeDev != null)
            {
                FooterActiveText.Text = $"Active: {activeDev.Name} (Bluetooth HID)";
                FooterActiveDot.Fill = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            }
            else
            {
                FooterActiveText.Text = "Active: Laptop (Local keyboard)";
                FooterActiveDot.Fill = (System.Windows.Media.Brush)FindResource("AccentBrush");
            }

            // Add Device limit
            var devices = _devices.GetDevicesSnapshot();
            AddDeviceBtn.IsEnabled = _devices.CanAddDevice;
            AddDeviceBtn.Content = _devices.CanAddDevice
                ? "+ Add Device"
                : $"Device Limit ({devices.Count}/{DeviceManager.MaxSavedDevices})";

            RenderDeviceCards(devices);
            if (ShortcutsView.Visibility == Visibility.Visible)
            {
                RenderShortcutsView();
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void SetBtPill(string text, string fgKey, string bgKey)
    {
        BtStatusText.Text = text;
        BtStatusText.Foreground = (System.Windows.Media.Brush)FindResource(fgKey);
        BtStatusDot.Fill = (System.Windows.Media.Brush)FindResource(fgKey);
        BtStatusPill.Background = (System.Windows.Media.Brush)FindResource(bgKey);
    }

    private void RenderDeviceCards(IReadOnlyList<ClientDevice> devices)
    {
        DeviceCardsPanel.Children.Clear();
        EmptyDevicesBanner.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var dev in devices)
        {
            bool isConnected = dev.ConnectionStatus is DeviceConnectionStatus.Connected or DeviceConnectionStatus.Active;
            bool isActive = dev.IsActive;

            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("BgSurfaceBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource(isActive ? "AccentBrush" : "BorderSubtleBrush"),
                BorderThickness = new Thickness(isActive ? 1.5 : 1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Icon box
            var iconBox = new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(10),
                Background = (System.Windows.Media.Brush)FindResource("BgElevatedBrush"),
                Margin = new Thickness(0, 0, 14, 0),
                Child = new TextBlock
                {
                    Text = IconGlyph(dev.Icon),
                    FontSize = 19,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconBox, 0);
            grid.Children.Add(iconBox);

            // Info stack
            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = dev.Name,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
            });

            var statusLabel = dev.ConnectionStatus switch
            {
                DeviceConnectionStatus.Active => "Active",
                DeviceConnectionStatus.Connected => "Connected",
                DeviceConnectionStatus.Connecting => "Connecting",
                DeviceConnectionStatus.Reconnecting => "Reconnecting",
                DeviceConnectionStatus.Error => "Error",
                _ => "Disconnected"
            };
            var statusFg = dev.ConnectionStatus switch
            {
                DeviceConnectionStatus.Active => "AccentBrush",
                DeviceConnectionStatus.Connected => "SuccessBrush",
                DeviceConnectionStatus.Error => "DangerBrush",
                _ => "TextMutedBrush"
            };
            var statusBg = dev.ConnectionStatus switch
            {
                DeviceConnectionStatus.Active => "AccentTintBrush",
                DeviceConnectionStatus.Connected => "SuccessTintBrush",
                DeviceConnectionStatus.Error => "DangerTintBrush",
                _ => "BgElevatedBrush"
            };

            titleRow.Children.Add(new Border
            {
                Margin = new Thickness(10, 0, 0, 0),
                Padding = new Thickness(8, 2, 8, 2),
                CornerRadius = new CornerRadius(8),
                Background = (System.Windows.Media.Brush)FindResource(statusBg),
                Child = new TextBlock
                {
                    Text = statusLabel,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (System.Windows.Media.Brush)FindResource(statusFg)
                }
            });
            infoStack.Children.Add(titleRow);

            var subRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
            subRow.Children.Add(new TextBlock
            {
                Text = "Input: Bluetooth HID",
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
            });
            subRow.Children.Add(new TextBlock
            {
                Text = $"  •  Shortcut: {(string.IsNullOrEmpty(dev.Shortcut) ? "None" : dev.Shortcut)}",
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush")
            });
            infoStack.Children.Add(subRow);
            Grid.SetColumn(infoStack, 1);
            grid.Children.Add(infoStack);

            // Action buttons
            var actions = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (isConnected)
            {
                var pasteBtn = new System.Windows.Controls.Button
                {
                    Content = "Paste",
                    Style = (Style)FindResource("SecondaryButtonStyle"),
                    Margin = new Thickness(0, 0, 8, 0),
                    ToolTip = "Type Windows clipboard text into this device over Bluetooth HID"
                };
                var pasteTargetId = dev.Id;
                pasteBtn.Click += async (_, _) => await _coordinator.PasteWindowsClipboardToDeviceAsync(pasteTargetId);
                actions.Children.Add(pasteBtn);

                var switchBtn = new System.Windows.Controls.Button
                {
                    Content = isActive ? "Active" : "Switch",
                    Style = (Style)FindResource(isActive ? "SecondaryButtonStyle" : "PrimaryButtonStyle"),
                    IsEnabled = !isActive,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                var capturedId = dev.Id;
                switchBtn.Click += (_, _) => _coordinator.SwitchToDevice(capturedId);
                actions.Children.Add(switchBtn);
            }
            else
            {
                var connectBtn = new System.Windows.Controls.Button
                {
                    Content = "Connect",
                    Style = (Style)FindResource("SecondaryButtonStyle"),
                    Margin = new Thickness(0, 0, 8, 0),
                    ToolTip = "Start Bluetooth HID advertising so the device can reconnect"
                };
                connectBtn.Click += async (_, _) =>
                {
                    await _bluetooth.InitializeAndStartAdvertisingAsync(true);
                    RefreshAllUi();
                };
                actions.Children.Add(connectBtn);
            }

            var settingsBtn = new System.Windows.Controls.Button
            {
                Content = "Settings",
                Style = (Style)FindResource("SecondaryButtonStyle")
            };
            var devIdForSettings = dev.Id;
            settingsBtn.Click += (_, _) => OpenDeviceSettings(devIdForSettings);
            actions.Children.Add(settingsBtn);

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            card.Child = grid;
            DeviceCardsPanel.Children.Add(card);
        }
    }

    private static string IconGlyph(DeviceIconKind icon) => icon switch
    {
        DeviceIconKind.Tablet => "📱",
        DeviceIconKind.Laptop => "💻",
        DeviceIconKind.Smartphone => "📲",
        _ => "⌨"
    };

    // --- Navigation & Window Controls ---

    private void OnNavDevicesClick(object sender, RoutedEventArgs e)
    {
        ShowView(DashboardView);
        RefreshAllUi();
    }

    private void OnNavShortcutsClick(object sender, RoutedEventArgs e)
    {
        ShowView(ShortcutsView);
        RenderShortcutsView();
    }

    private void OnNavSettingsClick(object sender, RoutedEventArgs e) => NavigateToSettings();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseButtonClick(object sender, RoutedEventArgs e) => Close();

    private void OnSwitchToHostClick(object sender, RoutedEventArgs e) => _coordinator.SwitchToHost();

    private void OnGlobalSharingChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _coordinator == null) return;
        _coordinator.SetSharingEnabled(GlobalSharingToggle.IsChecked == true);
    }

    // --- Add Device Wizard ---

    private async void OnStartWizardClick(object sender, RoutedEventArgs e)
    {
        if (!_devices.CanAddDevice) return;
        _wizardClient = null;
        _wizardShortcut = SuggestDefaultWizardShortcut();
        WizardAdvNameText.Text = Environment.MachineName;
        SetWizardStep(1);
        ShowView(WizardView);

        var compat = await _bluetooth.CheckCompatibilityAsync();
        WizardCompatTitle.Text = compat.IsReady ? "Bluetooth Adapter Compatible" : "Bluetooth Compatibility Issue";
        WizardCompatDetail.Text = $"{compat.SummaryMessage}\n{compat.NextSteps}";
        WizardCompatBanner.BorderBrush = (System.Windows.Media.Brush)FindResource(compat.IsReady ? "SuccessBrush" : "DangerBrush");
        WizardNextBtn.IsEnabled = compat.IsReady;
    }

    private void SetWizardStep(int step)
    {
        _wizardStep = step;
        WizardStep1.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        WizardStep2.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        WizardStep3.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        WizardStep4.Visibility = step == 4 ? Visibility.Visible : Visibility.Collapsed;

        WizardStepSubtitle.Text = step switch
        {
            1 => "Step 1 of 4 — Start pairing",
            2 => "Step 2 of 4 — Pair your iPad",
            3 => "Step 3 of 4 — Verify connection",
            _ => "Step 4 of 4 — Finish & shortcut"
        };

        UpdateStepPill(Step1Pill, step >= 1);
        UpdateStepPill(Step2Pill, step >= 2);
        UpdateStepPill(Step3Pill, step >= 3);
        UpdateStepPill(Step4Pill, step >= 4);

        WizardNextBtn.Content = step switch
        {
            1 => "Start Advertising & Next",
            2 => "Continue",
            3 => "Next",
            _ => "Finish & Save Device"
        };

        if (step == 2)
        {
            RefreshWizardDetectedClients(_bluetooth.GetConnectedClientsSnapshot());
            WizardNextBtn.IsEnabled = _wizardClient != null;
        }
        else if (step == 4)
        {
            WizardShortcutLabel.Text = string.IsNullOrEmpty(_wizardShortcut) ? "None" : _wizardShortcut;
            WizardNextBtn.IsEnabled = true;
        }
        else
        {
            WizardNextBtn.IsEnabled = true;
        }
    }

    private void UpdateStepPill(Border pill, bool active)
    {
        pill.Background = (System.Windows.Media.Brush)FindResource(active ? "AccentTintBrush" : "BgElevatedBrush");
        if (pill.Child is TextBlock tb)
        {
            tb.Foreground = (System.Windows.Media.Brush)FindResource(active ? "AccentBrush" : "TextSecondaryBrush");
        }
    }

    private async void OnWizardNextClick(object sender, RoutedEventArgs e)
    {
        if (_wizardStep == 1)
        {
            var ok = await _bluetooth.InitializeAndStartAdvertisingAsync(true);
            if (!ok)
            {
                System.Windows.MessageBox.Show(
                    "Could not start Bluetooth HID advertising. Check Bluetooth settings and try again.",
                    "KeyBridge", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SetWizardStep(2);
        }
        else if (_wizardStep == 2)
        {
            if (_wizardClient == null) return;
            WizardVerifiedClientLabel.Text = $"Connected via Bluetooth HID: {_wizardClient.Name} ({_wizardClient.Address})";
            WizardDeviceNameBox.Text = _wizardClient.Name;
            SetWizardStep(3);
        }
        else if (_wizardStep == 3)
        {
            SetWizardStep(4);
        }
        else if (_wizardStep == 4)
        {
            if (_wizardClient == null) return;
            var iconTag = (WizardIconCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Tablet";
            Enum.TryParse<DeviceIconKind>(iconTag, out var icon);

            _devices.AddOrUpdateDevice(
                WizardDeviceNameBox.Text,
                _wizardClient.DeviceId,
                _wizardClient.Address,
                icon,
                _wizardShortcut,
                isConnected: true);

            ShowView(DashboardView);
            RefreshAllUi();
        }
    }

    private void RefreshWizardDetectedClients(IReadOnlyList<DiscoveredClientInfo> clients)
    {
        if (WizardView.Visibility != Visibility.Visible || _wizardStep != 2) return;

        WizardDetectedClientsPanel.Children.Clear();
        WizardWaitingText.Visibility = clients.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var client in clients)
        {
            bool isSelected = _wizardClient != null &&
                              string.Equals(_wizardClient.DeviceId, client.DeviceId, StringComparison.OrdinalIgnoreCase);

            var btn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource(isSelected ? "PrimaryButtonStyle" : "SecondaryButtonStyle"),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 8),
                Content = isSelected
                    ? $"✓ Selected: {client.Name} ({client.Address})"
                    : $"Connect / Use: {client.Name} ({client.Address})"
            };
            var captured = client;
            btn.Click += (_, _) =>
            {
                _wizardClient = captured;
                RefreshWizardDetectedClients(_bluetooth.GetConnectedClientsSnapshot());
                WizardNextBtn.IsEnabled = true;
            };
            WizardDetectedClientsPanel.Children.Add(btn);
        }
    }

    private async void OnWizardTestTypeClick(object sender, RoutedEventArgs e)
    {
        if (_wizardClient == null) return;
        await _coordinator.SendTestTypingAsync(_wizardClient.DeviceId);
    }

    private void OnWizardChangeShortcutClick(object sender, RoutedEventArgs e)
    {
        var dlg = new ShortcutRecorderDialog(
            "Device Switching Shortcut",
            _wizardShortcut,
            SuggestDefaultWizardShortcut(),
            _devices,
            _coordinator)
        { Owner = this };

        if (dlg.ShowDialog() == true)
        {
            _wizardShortcut = dlg.ResultShortcut;
            WizardShortcutLabel.Text = _wizardShortcut;
        }
    }

    private string SuggestDefaultWizardShortcut()
    {
        for (int i = 1; i <= DeviceManager.MaxSavedDevices; i++)
        {
            var candidate = $"Ctrl + Alt + {i}";
            if (_devices.FindShortcutConflict(candidate) == null) return candidate;
        }
        return "Ctrl + Alt + 1";
    }

    private void OnCancelWizardClick(object sender, RoutedEventArgs e)
    {
        ShowView(DashboardView);
        RefreshAllUi();
    }

    // --- Device Settings View ---

    private void OpenDeviceSettings(Guid deviceId)
    {
        var dev = _devices.FindById(deviceId);
        if (dev == null) return;

        _editingDeviceId = dev.Id;
        _editingDeviceShortcut = dev.Shortcut;

        DevSettingsHeader.Text = $"Settings — {dev.Name}";
        DevSettingsStatusSub.Text = $"Status: {dev.ConnectionStatus} • {dev.BluetoothAddress}";
        DevNameBox.Text = dev.Name;
        DevShortcutValue.Text = string.IsNullOrEmpty(dev.Shortcut) ? "None" : dev.Shortcut;
        DevAutoConnectCheck.IsChecked = dev.AutoConnect;
        DevAutoReconnectCheck.IsChecked = dev.AutoReconnect;
        DevMultimediaCheck.IsChecked = dev.MultimediaForwarding;
        DevFunctionKeyCheck.IsChecked = dev.FunctionKeyForwarding;

        foreach (ComboBoxItem item in DevIconCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), dev.Icon.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                DevIconCombo.SelectedItem = item;
                break;
            }
        }

        ShowView(DeviceSettingsView);
    }

    private void OnDevEditShortcutClick(object sender, RoutedEventArgs e)
    {
        if (!_editingDeviceId.HasValue) return;
        var dlg = new ShortcutRecorderDialog(
            "Device Shortcut",
            _editingDeviceShortcut,
            "Ctrl + Alt + 1",
            _devices,
            _coordinator,
            ignoreDeviceId: _editingDeviceId.Value)
        { Owner = this };

        if (dlg.ShowDialog() == true)
        {
            _editingDeviceShortcut = dlg.ResultShortcut;
            DevShortcutValue.Text = _editingDeviceShortcut;
        }
    }

    private void OnSaveDeviceSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!_editingDeviceId.HasValue) return;
        var iconTag = (DevIconCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Tablet";
        Enum.TryParse<DeviceIconKind>(iconTag, out var icon);

        _devices.UpdateDevice(_editingDeviceId.Value, dev =>
        {
            if (!string.IsNullOrWhiteSpace(DevNameBox.Text)) dev.Name = DevNameBox.Text.Trim();
            dev.Icon = icon;
            dev.Shortcut = _editingDeviceShortcut;
            dev.AutoConnect = DevAutoConnectCheck.IsChecked == true;
            dev.AutoReconnect = DevAutoReconnectCheck.IsChecked == true;
            dev.MultimediaForwarding = DevMultimediaCheck.IsChecked == true;
            dev.FunctionKeyForwarding = DevFunctionKeyCheck.IsChecked == true;
        });

        ShowView(DashboardView);
        RefreshAllUi();
    }

    private void OnRemoveDeviceClick(object sender, RoutedEventArgs e)
    {
        if (!_editingDeviceId.HasValue) return;
        var dev = _devices.FindById(_editingDeviceId.Value);
        if (dev == null) return;

        var res = System.Windows.MessageBox.Show(
            $"Remove '{dev.Name}' from KeyBridge?\n\nTo unpair completely, also open Bluetooth settings on your iPad and tap 'Forget This Device' for {Environment.MachineName}.",
            "Remove Device",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res != MessageBoxResult.Yes) return;

        if (_coordinator.ActiveDeviceId == dev.Id)
        {
            _coordinator.SwitchToHost(silent: true);
        }
        _devices.RemoveDevice(dev.Id);
        ShowView(DashboardView);
        RefreshAllUi();
    }

    // --- Keyboard Shortcuts View ---

    private void RenderShortcutsView()
    {
        ShortcutsListPanel.Children.Clear();
        var settings = _devices.Settings;

        AddShortcutRow(
            "Toggle Laptop ↔ Last Device",
            "Quickly switch between your laptop and the most recent client device.",
            settings.GlobalSwitchShortcut,
            () =>
            {
                var dlg = new ShortcutRecorderDialog("Global Toggle Shortcut", settings.GlobalSwitchShortcut, "Ctrl + Alt + I", _devices, _coordinator, ignoreGlobalAction: "toggle") { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    _devices.UpdateSettings(s => s.GlobalSwitchShortcut = dlg.ResultShortcut);
                    RenderShortcutsView();
                }
            });

        AddShortcutRow(
            "Switch to Laptop",
            "Always return keyboard input to this Windows laptop.",
            settings.SwitchToHostShortcut,
            () =>
            {
                var dlg = new ShortcutRecorderDialog("Switch to Laptop Shortcut", settings.SwitchToHostShortcut, "Ctrl + Alt + 0", _devices, _coordinator, ignoreGlobalAction: "host") { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    _devices.UpdateSettings(s => s.SwitchToHostShortcut = dlg.ResultShortcut);
                    RenderShortcutsView();
                }
            });

        AddShortcutRow(
            "Cycle Next Connected Device",
            "Cycle keyboard focus through connected Bluetooth devices and back to Laptop.",
            settings.CycleDeviceShortcut,
            () =>
            {
                var dlg = new ShortcutRecorderDialog("Cycle Next Device Shortcut", settings.CycleDeviceShortcut, "Ctrl + Alt + N", _devices, _coordinator, ignoreGlobalAction: "cycle") { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    _devices.UpdateSettings(s => s.CycleDeviceShortcut = dlg.ResultShortcut);
                    RenderShortcutsView();
                }
            });

        AddShortcutRow(
            "Pause / Resume KeyBridge Sharing",
            "Temporarily disable or re-enable keyboard redirection and return to Laptop.",
            settings.ToggleSharingShortcut,
            () =>
            {
                var dlg = new ShortcutRecorderDialog("Pause / Resume Sharing Shortcut", settings.ToggleSharingShortcut, "Ctrl + Alt + P", _devices, _coordinator, ignoreGlobalAction: "pause") { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    _devices.UpdateSettings(s => s.ToggleSharingShortcut = dlg.ResultShortcut);
                    RenderShortcutsView();
                }
            });

        AddShortcutRow(
            "Open KeyBridge Window",
            "Bring the KeyBridge dashboard window to the front from the system tray.",
            settings.OpenWindowShortcut,
            () =>
            {
                var dlg = new ShortcutRecorderDialog("Open KeyBridge Window Shortcut", settings.OpenWindowShortcut, "Ctrl + Alt + K", _devices, _coordinator, ignoreGlobalAction: "open") { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    _devices.UpdateSettings(s => s.OpenWindowShortcut = dlg.ResultShortcut);
                    RenderShortcutsView();
                }
            });

        AddShortcutRow(
            "Paste Windows Clipboard to Device",
            "Type text from your Windows clipboard into the active or connected iPad over Bluetooth HID.",
            settings.PasteClipboardShortcut,
            () =>
            {
                var dlg = new ShortcutRecorderDialog("Paste Clipboard Shortcut", settings.PasteClipboardShortcut, "Ctrl + Alt + V", _devices, _coordinator, ignoreGlobalAction: "paste") { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    _devices.UpdateSettings(s => s.PasteClipboardShortcut = dlg.ResultShortcut);
                    RenderShortcutsView();
                }
            });

        foreach (var dev in _devices.GetDevicesSnapshot())
        {
            var captured = dev;
            AddShortcutRow(
                $"Switch to {dev.Name}",
                $"Direct shortcut to route keyboard input to {dev.Name}.",
                string.IsNullOrEmpty(dev.Shortcut) ? "Not set" : dev.Shortcut,
                () =>
                {
                    var dlg = new ShortcutRecorderDialog($"Shortcut for {captured.Name}", captured.Shortcut, "Ctrl + Alt + 1", _devices, _coordinator, ignoreDeviceId: captured.Id) { Owner = this };
                    if (dlg.ShowDialog() == true)
                    {
                        _devices.UpdateDevice(captured.Id, d => d.Shortcut = dlg.ResultShortcut);
                        RenderShortcutsView();
                    }
                });
        }
    }

    private void AddShortcutRow(string title, string subtitle, string shortcut, Action onEdit)
    {
        var border = new Border
        {
            Background = (System.Windows.Media.Brush)FindResource("BgSurfaceBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 3, 0, 0)
        });
        Grid.SetColumn(textStack, 0);
        grid.Children.Add(textStack);

        var badge = new Border
        {
            Background = (System.Windows.Media.Brush)FindResource("BgElevatedBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(12, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = shortcut,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12.5,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
            }
        };
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);

        var editBtn = new System.Windows.Controls.Button
        {
            Content = "Edit",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            VerticalAlignment = VerticalAlignment.Center
        };
        editBtn.Click += (_, _) => onEdit();
        Grid.SetColumn(editBtn, 2);
        grid.Children.Add(editBtn);

        border.Child = grid;
        ShortcutsListPanel.Children.Add(border);
    }

    private void OnResetShortcutsClick(object sender, RoutedEventArgs e)
    {
        _devices.UpdateSettings(s =>
        {
            s.GlobalSwitchShortcut = "Ctrl + Alt + I";
            s.SwitchToHostShortcut = "Ctrl + Alt + 0";
            s.CycleDeviceShortcut = "Ctrl + Alt + N";
            s.ToggleSharingShortcut = "Ctrl + Alt + P";
            s.OpenWindowShortcut = "Ctrl + Alt + K";
            s.PasteClipboardShortcut = "Ctrl + Alt + V";
        });
        var devs = _devices.GetDevicesSnapshot();
        for (int i = 0; i < devs.Count; i++)
        {
            var idx = i + 1;
            _devices.UpdateDevice(devs[i].Id, d => d.Shortcut = $"Ctrl + Alt + {idx}");
        }
        RenderShortcutsView();
    }

    // --- General Settings & Diagnostics ---

    private void LoadGeneralSettingsIntoUi()
    {
        _suppressUiEvents = true;
        try
        {
            var s = _devices.Settings;
            SetLaunchStartupCheck.IsChecked = s.LaunchAtStartup;
            SetStartMinimizedCheck.IsChecked = s.StartMinimized;
            SetMinimizeTrayCheck.IsChecked = s.MinimizeToTray;
            SetShowNotifsCheck.IsChecked = s.ShowSwitchNotifications;
            SetMultimediaCheck.IsChecked = s.MultimediaForwarding;
            SetFunctionKeyCheck.IsChecked = s.FunctionKeyForwarding;
            SetAutoAdvCheck.IsChecked = s.AutoAdvertising;
            SetAutoReconnectCheck.IsChecked = s.AutoReconnect;
            SetBtAdvertisedNameText.Text = $"Advertised Windows Name: {Environment.MachineName} (OS-managed)";
            SetLanClipboardCheck.IsChecked = s.EnableLanClipboardBridge;
            RefreshLanClipboardUi();

            foreach (ComboBoxItem item in SetHostLayoutCombo.Items)
            {
                if (string.Equals(item.Content?.ToString(), s.HostKeyboardLayout, StringComparison.OrdinalIgnoreCase))
                {
                    SetHostLayoutCombo.SelectedItem = item;
                    break;
                }
            }
            if (SetHostLayoutCombo.SelectedIndex < 0) SetHostLayoutCombo.SelectedIndex = 0;

            foreach (ComboBoxItem item in SetThemeCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), s.Theme.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    SetThemeCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void OnGeneralSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _devices.UpdateSettings(s =>
        {
            s.LaunchAtStartup = SetLaunchStartupCheck.IsChecked == true;
            s.StartMinimized = SetStartMinimizedCheck.IsChecked == true;
            s.MinimizeToTray = SetMinimizeTrayCheck.IsChecked == true;
            s.ShowSwitchNotifications = SetShowNotifsCheck.IsChecked == true;
            s.MultimediaForwarding = SetMultimediaCheck.IsChecked == true;
            s.FunctionKeyForwarding = SetFunctionKeyCheck.IsChecked == true;
            s.AutoAdvertising = SetAutoAdvCheck.IsChecked == true;
            s.AutoReconnect = SetAutoReconnectCheck.IsChecked == true;
        });

        if (_devices.Settings.AutoAdvertising && !_bluetooth.IsAdvertising)
        {
            _ = _bluetooth.InitializeAndStartAdvertisingAsync(true);
        }
    }

    private void OnHostLayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        var layout = (SetHostLayoutCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (!string.IsNullOrEmpty(layout))
        {
            _devices.UpdateSettings(s => s.HostKeyboardLayout = layout);
        }
    }

    private void RefreshLanClipboardUi()
    {
        var s = _devices.Settings;
        LanClipboardInfoBox.Visibility = s.EnableLanClipboardBridge ? Visibility.Visible : Visibility.Collapsed;
        if (s.EnableLanClipboardBridge)
        {
            var ips = ClipboardBridgeService.GetLanIpAddresses();
            var primaryIp = ips.FirstOrDefault() ?? "<PC-IP>";
            LanBridgeUrlText.Text = $"URL: http://{primaryIp}:{s.LanClipboardPort}/clipboard";
            LanBridgeTokenText.Text = $"Token (X-KeyBridge-Token): {s.LanClipboardToken}";
        }
    }

    private void OnLanClipboardChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _coordinator == null) return;
        _devices.UpdateSettings(s =>
        {
            s.EnableLanClipboardBridge = SetLanClipboardCheck.IsChecked == true;
            if (string.IsNullOrWhiteSpace(s.LanClipboardToken))
            {
                s.LanClipboardToken = Guid.NewGuid().ToString("N")[..16];
            }
        });
        _coordinator.RefreshLanClipboardBridge();
        RefreshLanClipboardUi();
    }

    private void OnRegenerateLanTokenClick(object sender, RoutedEventArgs e)
    {
        _devices.UpdateSettings(s => s.LanClipboardToken = Guid.NewGuid().ToString("N")[..16]);
        _coordinator.RefreshLanClipboardBridge();
        RefreshLanClipboardUi();
    }

    private void OnCopyLanInfoClick(object sender, RoutedEventArgs e)
    {
        var s = _devices.Settings;
        var ip = ClipboardBridgeService.GetLanIpAddresses().FirstOrDefault() ?? "<PC-IP>";
        System.Windows.Clipboard.SetText($"URL: http://{ip}:{s.LanClipboardPort}/clipboard\nX-KeyBridge-Token: {s.LanClipboardToken}");
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        var tag = (SetThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (Enum.TryParse<AppThemeMode>(tag, out var mode))
        {
            _devices.UpdateSettings(s => s.Theme = mode);
            ThemeManager.ApplyTheme(mode);
            RefreshAllUi();
        }
    }

    private async void OnCheckCompatibilityClick(object sender, RoutedEventArgs e)
    {
        var r = await _bluetooth.CheckCompatibilityAsync();
        CompatResultBox.Visibility = Visibility.Visible;
        CompatResultText.Text =
            $"Host Name: {r.HostDeviceName}\n" +
            $"Adapter MAC: {(string.IsNullOrEmpty(r.BluetoothAddress) ? "N/A" : r.BluetoothAddress)}\n" +
            $"Radio On: {r.IsRadioOn} | BLE: {r.IsLowEnergySupported} | Peripheral Role: {r.IsPeripheralRoleSupported} | HOGP (0x1812): {r.IsHidServicePublishable}\n" +
            $"Status: {r.SummaryMessage}\n" +
            $"Next: {r.NextSteps}";
    }

    private void OnRefreshLogsClick(object sender, RoutedEventArgs e) => RefreshDiagnosticLogs();

    private void RefreshLogsIfVisible()
    {
        if (SettingsView.Visibility == Visibility.Visible)
        {
            RefreshDiagnosticLogs();
        }
    }

    private void RefreshDiagnosticLogs()
    {
        DiagnosticLogBox.Text = string.Join(Environment.NewLine, _log.GetEntriesSnapshot());
        DiagnosticLogBox.ScrollToEnd();
    }
}
