using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using KeyBridge.Models;
using KeyBridge.Services;

namespace KeyBridge.Views;

public partial class ShortcutRecorderDialog : Window
{
    private readonly DeviceManager _devices;
    private readonly KeyBridgeCoordinator _coordinator;
    private readonly string _defaultShortcut;
    private readonly Guid? _ignoreDeviceId;
    private readonly string? _ignoreGlobalAction;

    private string _currentShortcut;
    private bool _hasConflict;

    public string ResultShortcut => _currentShortcut;

    public ShortcutRecorderDialog(
        string title,
        string initialShortcut,
        string defaultShortcut,
        DeviceManager devices,
        KeyBridgeCoordinator coordinator,
        Guid? ignoreDeviceId = null,
        string? ignoreGlobalAction = null)
    {
        InitializeComponent();
        _devices = devices;
        _coordinator = coordinator;
        _defaultShortcut = defaultShortcut;
        _ignoreDeviceId = ignoreDeviceId;
        _ignoreGlobalAction = ignoreGlobalAction;
        _currentShortcut = ShortcutHelper.Normalize(initialShortcut);

        TitleLabel.Text = title;
        PreviewKeyDown += OnRecorderPreviewKeyDown;
        Loaded += (_, _) =>
        {
            _coordinator.SetShortcutInterceptionPaused(true);
            UpdateDisplay();
        };
        Closed += (_, _) => _coordinator.SetShortcutInterceptionPaused(false);
    }

    private void OnRecorderPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        int vk = KeyInterop.VirtualKeyFromKey(key);

        if (ShortcutHelper.IsModifierVk(vk))
        {
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool win = (Keyboard.Modifiers & ModifierKeys.Windows) != 0;

        var chord = new KeyChord(ctrl, alt, shift, win, vk);
        if (!chord.IsValid)
        {
            PromptHint.Text = "Include Ctrl, Alt, Shift, Win, or use a Function key (F1–F12).";
            return;
        }

        _currentShortcut = chord.ToDisplayString();
        PromptHint.Text = "Detected key combination:";
        UpdateDisplay();
    }

    private void UpdateDisplay()
    {
        if (ShortcutHelper.TryParse(_currentShortcut, out var chord))
        {
            KeycapsPreview.ItemsSource = chord.ToKeycapList();
            var conflict = _devices.FindShortcutConflict(_currentShortcut, _ignoreDeviceId, _ignoreGlobalAction);
            var warning = ShortcutHelper.GetSystemShortcutWarning(chord);

            if (conflict != null)
            {
                _hasConflict = true;
                ShowBanner(conflict, isError: true);
            }
            else if (warning != null)
            {
                _hasConflict = false;
                ShowBanner($"System shortcut notice: {warning}", isError: false);
            }
            else
            {
                _hasConflict = false;
                MessageBanner.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            KeycapsPreview.ItemsSource = new[] { "None" };
            _hasConflict = false;
            MessageBanner.Visibility = Visibility.Collapsed;
        }

        SaveButton.IsEnabled = !_hasConflict && !string.IsNullOrEmpty(_currentShortcut);
    }

    private void ShowBanner(string text, bool isError)
    {
        MessageBanner.Visibility = Visibility.Visible;
        MessageText.Text = text;
        if (isError)
        {
            MessageBanner.Background = (System.Windows.Media.Brush)FindResource("DangerTintBrush");
            MessageText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }
        else
        {
            MessageBanner.Background = (System.Windows.Media.Brush)FindResource("WarningTintBrush");
            MessageText.Foreground = (System.Windows.Media.Brush)FindResource("WarningBrush");
        }
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        _currentShortcut = ShortcutHelper.Normalize(_defaultShortcut);
        PromptHint.Text = "Reset to default:";
        UpdateDisplay();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_hasConflict || string.IsNullOrEmpty(_currentShortcut)) return;
        DialogResult = true;
        Close();
    }
}
