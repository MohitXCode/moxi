using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Moxi.Platform.Windows;

/// <summary>
/// Manages the monochrome Moxi system tray icon and context menu.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private NotifyIcon? _notifyIcon;
    private Icon? _trayIcon;
    private IntPtr _iconHandle;
    private ContextMenuStrip? _menu;
    private ToolStripMenuItem? _toggleVisibilityItem;
    private ToolStripMenuItem? _togglePinItem;
    private ToolStripMenuItem? _toggleHoverItem;
    private bool _disposed;

    public event EventHandler? ToggleVisibilityRequested;

    public event EventHandler? TogglePinRequested;

    public event EventHandler? ToggleHoverRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? AboutRequested;

    public event EventHandler? ExitRequested;

    public bool Initialize(bool isVisible, bool isPinned, bool hoverToExpand)
    {
        if (_disposed)
        {
            return false;
        }

        if (_notifyIcon is not null)
        {
            UpdateState(isVisible, isPinned, hoverToExpand);
            return _notifyIcon.Visible;
        }

        try
        {
            _trayIcon = CreateMonochromeNotchIcon(out _iconHandle);

            _menu = new ContextMenuStrip();
            _toggleVisibilityItem = new ToolStripMenuItem();
            _toggleVisibilityItem.Click += (_, _) => ToggleVisibilityRequested?.Invoke(this, EventArgs.Empty);

            _togglePinItem = new ToolStripMenuItem();
            _togglePinItem.Click += (_, _) => TogglePinRequested?.Invoke(this, EventArgs.Empty);

            _toggleHoverItem = new ToolStripMenuItem();
            _toggleHoverItem.Click += (_, _) => ToggleHoverRequested?.Invoke(this, EventArgs.Empty);

            var settingsItem = new ToolStripMenuItem("Settings…");
            settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

            var aboutItem = new ToolStripMenuItem("About Moxi");
            aboutItem.Click += (_, _) => AboutRequested?.Invoke(this, EventArgs.Empty);

            var exitItem = new ToolStripMenuItem("Exit Moxi");
            exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

            _menu.Items.AddRange(
            [
                _toggleVisibilityItem,
                _togglePinItem,
                _toggleHoverItem,
                new ToolStripSeparator(),
                settingsItem,
                aboutItem,
                exitItem,
            ]);

            _notifyIcon = new NotifyIcon
            {
                Text = "Moxi",
                Icon = _trayIcon,
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ToggleVisibilityRequested?.Invoke(this, EventArgs.Empty);
                }
            };

            UpdateState(isVisible, isPinned, hoverToExpand);
            return _notifyIcon.Visible;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            Dispose();
            return false;
        }
    }

    /// <summary>
    /// Re-asserts tray icon visibility and menu state after Windows Explorer restarts
    /// and broadcasts <c>TaskbarCreated</c>. Returns <c>false</c> if the icon could not be restored.
    /// </summary>
    public bool RecoverAfterTaskbarCreated(bool isVisible, bool isPinned, bool hoverToExpand)
    {
        if (_disposed)
        {
            return false;
        }

        if (_notifyIcon is null)
        {
            return Initialize(isVisible, isPinned, hoverToExpand);
        }

        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Visible = true;
            UpdateState(isVisible, isPinned, hoverToExpand);
            return _notifyIcon.Visible;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            return false;
        }
    }

    public void UpdateState(bool isVisible, bool isPinned, bool hoverToExpand)
    {
        if (_toggleVisibilityItem is not null)
        {
            _toggleVisibilityItem.Text = isVisible ? "Hide Moxi" : "Show Moxi";
        }

        if (_togglePinItem is not null)
        {
            _togglePinItem.Text = isPinned ? "Unpin notch" : "Pin notch";
        }

        if (_toggleHoverItem is not null)
        {
            _toggleHoverItem.Text = hoverToExpand ? "Disable hover expansion" : "Enable hover expansion";
        }
    }

    /// <summary>
    /// Shows a non-blocking native tray balloon notification without stealing focus.
    /// </summary>
    public void ShowNotification(string title, string message)
    {
        if (_disposed || _notifyIcon is null || !_notifyIcon.Visible)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(5000, title, message, ToolTipIcon.Info);
        }
        catch (InvalidOperationException)
        {
            // Tray notification unavailable; ignore gracefully.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _menu?.Dispose();
        _menu = null;

        _trayIcon?.Dispose();
        _trayIcon = null;

        if (_iconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }

        _disposed = true;
    }

    private static Icon CreateMonochromeNotchIcon(out IntPtr handle)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(245, 245, 247));
            using var path = new GraphicsPath();
            path.AddArc(3, 6, 12, 12, 180, 90);
            path.AddArc(17, 6, 12, 12, 270, 90);
            path.AddArc(17, 14, 12, 12, 0, 90);
            path.AddArc(3, 14, 12, 12, 90, 90);
            path.CloseFigure();
            graphics.FillPath(bgBrush, path);

            using var notchBrush = new SolidBrush(Color.FromArgb(16, 16, 18));
            graphics.FillRectangle(notchBrush, 10, 6, 12, 8);
            graphics.FillEllipse(notchBrush, 10, 10, 12, 8);
        }

        handle = bitmap.GetHicon();
        return Icon.FromHandle(handle);
    }
}
