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

/// <summary>
/// Single-owner wrapper for a managed <see cref="Icon"/> and its underlying Win32 <c>HICON</c>.
/// Guarantees at-most-once disposal and destruction.
/// </summary>
internal sealed class OwnedTrayIcon : IDisposable
{
    private IntPtr _handle;
    private int _disposed;

    public OwnedTrayIcon(Icon icon, IntPtr handle)
    {
        Icon = icon ?? throw new ArgumentNullException(nameof(icon));
        _handle = handle;
    }

    public Icon Icon { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Icon.Dispose();
        }
        finally
        {
            var h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (h != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(h);
            }
        }
    }
}

internal interface ITrayIconBackend : IDisposable
{
    bool Visible { get; set; }
    int CreateCount { get; }
    string VisibilityMenuText { get; set; }
    string PinMenuText { get; set; }
    string HoverMenuText { get; set; }
    void UpdateIcon(OwnedTrayIcon ownedIcon);
    void InvokeVisibilityClick();
    void InvokePinClick();
    void InvokeHoverClick();
    void ShowBalloonTip(int timeoutMs, string title, string message);
}

/// <summary>
/// Manages the adaptive monochrome Moxi system tray icon and context menu.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Func<TrayIconService, ITrayIconBackend>? _backendFactory;
    private readonly Func<TrayIconTheme, int, OwnedTrayIcon>? _iconFactory;
    private readonly SynchronizationContext? _uiContext;
    private ITrayIconBackend? _backend;
    private TrayIconTheme? _activeTheme;
    private int? _activeSize;
    private bool _subscribedToUserPrefs;
    private bool _disposed;

    public TrayIconService()
        : this(null, null, null)
    {
    }

    internal TrayIconService(
        Func<TrayIconService, ITrayIconBackend>? backendFactory,
        Func<TrayIconTheme, int, OwnedTrayIcon>? iconFactory = null,
        SynchronizationContext? uiContext = null)
    {
        _backendFactory = backendFactory;
        _iconFactory = iconFactory;
        _uiContext = uiContext ?? SynchronizationContext.Current;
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

            _activeTheme = DetectTaskbarTheme();
            _activeSize = SelectTrayIconSize(SystemInformation.SmallIconSize.Width);
            _backend.Visible = true;
            UpdateState(isVisible, isPinned, hoverToExpand);
            if (!_subscribedToUserPrefs)
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                _subscribedToUserPrefs = true;
            }
            return _backend.Visible;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            Dispose();
            return false;
        }
    }

    /// <summary>
    /// Refreshes the tray icon when Windows taskbar theme, High Contrast, or system tray icon DPI changes.
    /// Avoids unnecessary icon recreation when the effective theme and size are unchanged unless <paramref name="force"/> is true.
    /// </summary>
    public bool RefreshAdaptiveIcon(bool force = false) =>
        RefreshAdaptiveIcon(themeOverride: null, sizeOverride: null, force: force);

    internal bool RefreshAdaptiveIcon(TrayIconTheme? themeOverride, int? sizeOverride, bool force)
    {
        if (_disposed || _backend is null)
        {
            return false;
        }

        var targetTheme = themeOverride ?? DetectTaskbarTheme();
        var targetSize = SelectTrayIconSize(sizeOverride ?? SystemInformation.SmallIconSize.Width);

        if (!force && _activeTheme == targetTheme && _activeSize == targetSize)
        {
            return true;
        }

        OwnedTrayIcon? candidate = null;
        try
        {
            candidate = _iconFactory is not null
                ? _iconFactory(targetTheme, targetSize)
                : CreateAdaptiveTrayIcon(targetTheme, targetSize);

            _backend.UpdateIcon(candidate);
            candidate = null; // Ownership transferred to backend upon successful update.
            _activeTheme = targetTheme;
            _activeSize = targetSize;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            candidate?.Dispose();
            return false;
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color))
        {
            return;
        }

        if (_uiContext is not null)
        {
            _uiContext.Post(_ => RefreshAdaptiveIcon(force: false), null);
        }
        else
        {
            RefreshAdaptiveIcon(force: false);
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
            RefreshAdaptiveIcon(force: false);
            return _backend.Visible;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            return false;
        }
    }

    public void UpdateState(bool isVisible, bool isPinned, bool hoverToExpand)
    {
        if (_disposed || _backend is null)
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

        _disposed = true;
        if (_subscribedToUserPrefs)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _subscribedToUserPrefs = false;
        }

        _backend?.Dispose();
        _backend = null;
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
        private OwnedTrayIcon _ownedIcon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _toggleVisibilityItem;
        private readonly ToolStripMenuItem _togglePinItem;
        private readonly ToolStripMenuItem _toggleHoverItem;

        public WinFormsTrayIconBackend(TrayIconService owner)
        {
            _owner = owner;
            _ownedIcon = CreateAdaptiveTrayIcon();
            _menu = new ContextMenuStrip();
            try
            {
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
                    Icon = _ownedIcon.Icon,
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
            catch
            {
                _menu.Dispose();
                _ownedIcon.Dispose();
                throw;
            }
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

        public void UpdateIcon(OwnedTrayIcon ownedIcon)
        {
            ArgumentNullException.ThrowIfNull(ownedIcon);

            // Assign to NotifyIcon.Icon first; if this throws, previous _ownedIcon remains intact
            // and the caller disposes ownedIcon.
            _notifyIcon.Icon = ownedIcon.Icon;
            var previous = _ownedIcon;
            _ownedIcon = ownedIcon;
            previous.Dispose();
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
            _ownedIcon.Dispose();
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

    internal static OwnedTrayIcon CreateAdaptiveTrayIcon(TrayIconTheme? themeOverride = null, int? sizeOverride = null)
    {
        var theme = themeOverride ?? DetectTaskbarTheme();
        var size = sizeOverride ?? SystemInformation.SmallIconSize.Width;
        var resName = SelectTrayResourceName(theme, size);

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName)
            ?? throw new InvalidOperationException($"Missing embedded tray icon resource '{resName}'.");
        using var bitmap = new Bitmap(stream);
        var handle = bitmap.GetHicon();
        try
        {
            var icon = Icon.FromHandle(handle);
            return new OwnedTrayIcon(icon, handle);
        }
        catch
        {
            NativeMethods.DestroyIcon(handle);
            throw;
        }
    }
}
