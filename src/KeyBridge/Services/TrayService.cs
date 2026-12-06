using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KeyBridge.Models;

namespace KeyBridge.Services;

public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly KeyBridgeCoordinator _coordinator;
    private readonly DeviceManager _devices;

    private Icon? _hostIcon;
    private Icon? _clientIcon;
    private Icon? _pausedIcon;

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayService(KeyBridgeCoordinator coordinator, DeviceManager devices)
    {
        _coordinator = coordinator;
        _devices = devices;

        _hostIcon = CreateBadgeIcon(Color.FromArgb(59, 130, 246), "KB");
        _clientIcon = CreateBadgeIcon(Color.FromArgb(34, 197, 94), "IP");
        _pausedIcon = CreateBadgeIcon(Color.FromArgb(107, 114, 128), "--");

        _menu = new ContextMenuStrip();
        _notifyIcon = new NotifyIcon
        {
            Icon = _hostIcon,
            Text = "KeyBridge — Laptop Active",
            Visible = true,
            ContextMenuStrip = _menu
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();

        RebuildMenu();
        UpdateIndicator();
    }

    public void Refresh()
    {
        RebuildMenu();
        UpdateIndicator();
    }

    public void ShowNotification(string title, string message, bool isError)
    {
        _notifyIcon.ShowBalloonTip(
            2200,
            title,
            message,
            isError ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    private void UpdateIndicator()
    {
        var active = _coordinator.ActiveDeviceId.HasValue
            ? _devices.FindById(_coordinator.ActiveDeviceId.Value)
            : null;

        if (!_coordinator.IsSharingEnabled)
        {
            _notifyIcon.Icon = _pausedIcon;
            _notifyIcon.Text = "KeyBridge — Paused";
        }
        else if (active != null)
        {
            _notifyIcon.Icon = _clientIcon;
            var text = $"KeyBridge — Active: {active.Name}";
            _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
        }
        else
        {
            _notifyIcon.Icon = _hostIcon;
            _notifyIcon.Text = "KeyBridge — Active: Laptop";
        }
    }

    private void RebuildMenu()
    {
        _menu.Items.Clear();

        var openItem = new ToolStripMenuItem("Open KeyBridge");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenRequested?.Invoke();
        _menu.Items.Add(openItem);

        _menu.Items.Add(new ToolStripSeparator());

        var hostItem = new ToolStripMenuItem("Switch to Laptop")
        {
            Checked = _coordinator.ActiveDeviceId == null
        };
        hostItem.Click += (_, _) => _coordinator.SwitchToHost();
        _menu.Items.Add(hostItem);

        foreach (var dev in _devices.GetDevicesSnapshot())
        {
            var isConnected = dev.ConnectionStatus is DeviceConnectionStatus.Connected or DeviceConnectionStatus.Active;
            var label = isConnected
                ? $"Switch to {dev.Name}"
                : $"Switch to {dev.Name} (Disconnected)";
            var item = new ToolStripMenuItem(label)
            {
                Checked = _coordinator.ActiveDeviceId == dev.Id,
                Enabled = isConnected
            };
            var capturedId = dev.Id;
            item.Click += (_, _) => _coordinator.SwitchToDevice(capturedId);
            _menu.Items.Add(item);
        }

        _menu.Items.Add(new ToolStripSeparator());

        var pasteItem = new ToolStripMenuItem("Paste Windows Clipboard to Device");
        pasteItem.Click += (_, _) => _ = _coordinator.PasteWindowsClipboardToDeviceAsync();
        _menu.Items.Add(pasteItem);

        var toggleEnable = new ToolStripMenuItem(_coordinator.IsSharingEnabled ? "Disable KeyBridge" : "Enable KeyBridge");
        toggleEnable.Click += (_, _) => _coordinator.SetSharingEnabled(!_coordinator.IsSharingEnabled);
        _menu.Items.Add(toggleEnable);

        var settingsItem = new ToolStripMenuItem("Settings");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke();
        _menu.Items.Add(settingsItem);

        _menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(exitItem);
    }

    private static Icon CreateBadgeIcon(Color accent, string text)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(22, 25, 34));
        using var borderPen = new Pen(accent, 2.5f);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);
        g.DrawEllipse(borderPen, 2, 2, 28, 28);

        using var font = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.White);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, textBrush, new RectangleF(1, 2, 30, 29), sf);

        var hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _hostIcon?.Dispose();
        _clientIcon?.Dispose();
        _pausedIcon?.Dispose();
    }
}
