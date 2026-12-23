using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Moxi.Platform.Windows;

internal interface ITrayIconBackend : IDisposable
{
    bool Visible { get; set; }
    int CreateCount { get; }
    string VisibilityMenuText { get; set; }
    string PinMenuText { get; set; }
    string HoverMenuText { get; set; }
    void InvokeVisibilityClick();
    void InvokePinClick();
    void InvokeHoverClick();
    void ShowBalloonTip(int timeoutMs, string title, string message);
}

/// <summary>
/// Manages the monochrome Moxi system tray icon and context menu.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Func<TrayIconService, ITrayIconBackend>? _backendFactory;
    private ITrayIconBackend? _backend;
    private bool _disposed;

    public TrayIconService()
        : this(null)
    {
    }

    internal TrayIconService(Func<TrayIconService, ITrayIconBackend>? backendFactory)
    {
        _backendFactory = backendFactory;
    }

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

        if (_backend is not null)
        {
            UpdateState(isVisible, isPinned, hoverToExpand);
            return _backend.Visible;
        }

        try
        {
            _backend = _backendFactory is not null
                ? _backendFactory(this)
                : new WinFormsTrayIconBackend(this);

            _backend.Visible = true;
            UpdateState(isVisible, isPinned, hoverToExpand);
            return _backend.Visible;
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

        if (_backend is null)
        {
            return Initialize(isVisible, isPinned, hoverToExpand);
        }

        try
        {
            _backend.Visible = false;
            _backend.Visible = true;
            UpdateState(isVisible, isPinned, hoverToExpand);
            return _backend.Visible;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            return false;
        }
    }

    public void UpdateState(bool isVisible, bool isPinned, bool hoverToExpand)
    {
        if (_backend is null)
        {
            return;
        }

        _backend.VisibilityMenuText = isVisible ? "Hide Moxi" : "Show Moxi";
        _backend.PinMenuText = isPinned ? "Unpin notch" : "Pin notch";
        _backend.HoverMenuText = hoverToExpand ? "Disable hover expansion" : "Enable hover expansion";
    }

    /// <summary>
    /// Shows a non-blocking native tray balloon notification without stealing focus.
    /// </summary>
    public void ShowNotification(string title, string message)
    {
        if (_disposed || _backend is null || !_backend.Visible)
        {
            return;
        }

        try
        {
            _backend.ShowBalloonTip(5000, title, message);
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

        _backend?.Dispose();
        _backend = null;
        _disposed = true;
    }

    internal void RaiseToggleVisibility() => ToggleVisibilityRequested?.Invoke(this, EventArgs.Empty);
    internal void RaiseTogglePin() => TogglePinRequested?.Invoke(this, EventArgs.Empty);
    internal void RaiseToggleHover() => ToggleHoverRequested?.Invoke(this, EventArgs.Empty);
    internal void RaiseSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);
    internal void RaiseAbout() => AboutRequested?.Invoke(this, EventArgs.Empty);
    internal void RaiseExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    private sealed class WinFormsTrayIconBackend : ITrayIconBackend
    {
        private readonly TrayIconService _owner;
        private readonly NotifyIcon _notifyIcon;
        private readonly Icon _trayIcon;
        private readonly IntPtr _iconHandle;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _toggleVisibilityItem;
        private readonly ToolStripMenuItem _togglePinItem;
        private readonly ToolStripMenuItem _toggleHoverItem;

        public WinFormsTrayIconBackend(TrayIconService owner)
        {
            _owner = owner;
            _trayIcon = CreateMonochromeNotchIcon(out _iconHandle);
            _menu = new ContextMenuStrip();
            _toggleVisibilityItem = new ToolStripMenuItem();
            _toggleVisibilityItem.Click += (_, _) => _owner.RaiseToggleVisibility();

            _togglePinItem = new ToolStripMenuItem();
            _togglePinItem.Click += (_, _) => _owner.RaiseTogglePin();

            _toggleHoverItem = new ToolStripMenuItem();
            _toggleHoverItem.Click += (_, _) => _owner.RaiseToggleHover();

            var settingsItem = new ToolStripMenuItem("Settings…");
            settingsItem.Click += (_, _) => _owner.RaiseSettings();

            var aboutItem = new ToolStripMenuItem("About Moxi");
            aboutItem.Click += (_, _) => _owner.RaiseAbout();

            var exitItem = new ToolStripMenuItem("Exit Moxi");
            exitItem.Click += (_, _) => _owner.RaiseExit();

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
                Visible = false,
            };
            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    _owner.RaiseToggleVisibility();
                }
            };
            CreateCount = 1;
        }

        public int CreateCount { get; }

        public bool Visible
        {
            get => _notifyIcon.Visible;
            set => _notifyIcon.Visible = value;
        }

        public string VisibilityMenuText
        {
            get => _toggleVisibilityItem.Text ?? string.Empty;
            set => _toggleVisibilityItem.Text = value;
        }

        public string PinMenuText
        {
            get => _togglePinItem.Text ?? string.Empty;
            set => _togglePinItem.Text = value;
        }

        public string HoverMenuText
        {
            get => _toggleHoverItem.Text ?? string.Empty;
            set => _toggleHoverItem.Text = value;
        }

        public void InvokeVisibilityClick() => _owner.RaiseToggleVisibility();
        public void InvokePinClick() => _owner.RaiseTogglePin();
        public void InvokeHoverClick() => _owner.RaiseToggleHover();

        public void ShowBalloonTip(int timeoutMs, string title, string message) =>
            _notifyIcon.ShowBalloonTip(timeoutMs, title, message, ToolTipIcon.Info);

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _trayIcon.Dispose();
            if (_iconHandle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(_iconHandle);
            }
        }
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
