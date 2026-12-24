using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Moxi.Platform.Windows;

internal enum TrayIconTheme
{
    DarkTaskbar,
    LightTaskbar,
    HighContrastDark,
    HighContrastLight,
}

internal interface ITrayIconBackend : IDisposable
{
    bool Visible { get; set; }
    int CreateCount { get; }
    string VisibilityMenuText { get; set; }
    string PinMenuText { get; set; }
    string HoverMenuText { get; set; }
    void UpdateIcon(Icon icon, IntPtr iconHandle);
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
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            return _backend.Visible;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            Dispose();
            return false;
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color)
        {
            RefreshThemeIcon();
        }
    }

    internal bool RefreshThemeIcon()
    {
        if (_disposed || _backend is null)
        {
            return false;
        }

        try
        {
            var newIcon = CreateAdaptiveTrayIcon(out var newHandle);
            _backend.UpdateIcon(newIcon, newHandle);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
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

        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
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
        private Icon _trayIcon;
        private IntPtr _iconHandle;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _toggleVisibilityItem;
        private readonly ToolStripMenuItem _togglePinItem;
        private readonly ToolStripMenuItem _toggleHoverItem;

        public WinFormsTrayIconBackend(TrayIconService owner)
        {
            _owner = owner;
            _trayIcon = CreateAdaptiveTrayIcon(out _iconHandle);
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

        public void UpdateIcon(Icon icon, IntPtr iconHandle)
        {
            var oldIcon = _trayIcon;
            var oldHandle = _iconHandle;
            _trayIcon = icon;
            _iconHandle = iconHandle;
            _notifyIcon.Icon = _trayIcon;
            oldIcon.Dispose();
            if (oldHandle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(oldHandle);
            }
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

    internal static TrayIconTheme DetectTaskbarTheme(bool? highContrastOverride = null, int? systemUsesLightThemeOverride = null, bool? lightWindowBgOverride = null)
    {
        var isHc = highContrastOverride ?? System.Windows.SystemParameters.HighContrast;
        if (isHc)
        {
            var isLightHc = lightWindowBgOverride ?? (System.Windows.SystemColors.WindowColor.R * 0.299 +
                                                    System.Windows.SystemColors.WindowColor.G * 0.587 +
                                                    System.Windows.SystemColors.WindowColor.B * 0.114 > 128);
            return isLightHc ? TrayIconTheme.HighContrastLight : TrayIconTheme.HighContrastDark;
        }

        int? regVal = systemUsesLightThemeOverride;
        if (!regVal.HasValue)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("SystemUsesLightTheme") is int v)
                {
                    regVal = v;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            {
                regVal = null;
            }
        }

        return regVal == 1 ? TrayIconTheme.LightTaskbar : TrayIconTheme.DarkTaskbar;
    }

    internal static int SelectTrayIconSize(int smallIconWidth) => smallIconWidth switch
    {
        <= 16 => 16,
        <= 20 => 20,
        <= 24 => 24,
        _ => 32,
    };

    internal static string SelectTrayResourceName(TrayIconTheme theme, int smallIconWidth)
    {
        var size = SelectTrayIconSize(smallIconWidth);
        var prefix = theme switch
        {
            TrayIconTheme.LightTaskbar or TrayIconTheme.HighContrastLight => "tray-light",
            _ => "tray-dark",
        };
        return $"Moxi.Platform.Windows.TrayIcons.{prefix}-{size}.png";
    }

    internal static Icon CreateAdaptiveTrayIcon(out IntPtr handle, TrayIconTheme? themeOverride = null, int? sizeOverride = null)
    {
        var theme = themeOverride ?? DetectTaskbarTheme();
        var size = sizeOverride ?? SystemInformation.SmallIconSize.Width;
        var resName = SelectTrayResourceName(theme, size);

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName)
            ?? throw new InvalidOperationException($"Missing embedded tray icon resource '{resName}'.");
        using var bitmap = new Bitmap(stream);
        handle = bitmap.GetHicon();
        return Icon.FromHandle(handle);
    }
}
