using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Moxi.Core.Configuration;

namespace Moxi.App.Services;

/// <summary>
/// Manages live Dark, Light, and System theme switching, custom accent/surface brushes,
/// and native DWM title-bar theming without polling.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const int DwmaUseImmersiveDarkMode = 20;
    private const string PersonalizeKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private readonly object _sync = new();
    private MoxiSettings _lastSettings = new();
    private bool _subscribed;
    private bool _disposed;

    public event EventHandler<bool>? EffectiveThemeChanged;

    public bool IsEffectiveDarkTheme { get; private set; } = true;

    public void StartListening()
    {
        lock (_sync)
        {
            if (_disposed || _subscribed)
            {
                return;
            }

            _subscribed = true;
        }

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void Apply(MoxiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _lastSettings = settings;
        }

        var isDark = ResolveIsDark(settings.Theme);
        IsEffectiveDarkTheme = isDark;

        var app = Application.Current;
        if (app is not null)
        {
            void ApplyResources()
            {
                if (SystemParameters.HighContrast)
                {
                    return;
                }

                ApplyBrushes(app.Resources, settings.Appearance, isDark);
            }

            if (app.Dispatcher.CheckAccess())
            {
                ApplyResources();
            }
            else
            {
                _ = app.Dispatcher.BeginInvoke(ApplyResources);
            }
        }

        EffectiveThemeChanged?.Invoke(this, isDark);
    }

    public static bool ResolveIsDark(string? themePreference) =>
        SettingsValidator.NormalizeTheme(themePreference) switch
        {
            "Dark" => true,
            "Light" => false,
            _ => !ReadWindowsAppsUseLightTheme(),
        };

    public void ApplyTitleBarTheme(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var useDark = IsEffectiveDarkTheme ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmaUseImmersiveDarkMode, ref useDark, Marshal.SizeOf<int>());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            // Non-critical visual enhancement on older Windows builds.
        }
    }

    public static Color CreateColorFromHex(string? hex, Color fallback, byte alpha = 255)
    {
        if (!AppearanceValidator.TryParseRgb(hex, out var r, out var g, out var b))
        {
            return Color.FromArgb(alpha, fallback.R, fallback.G, fallback.B);
        }

        return Color.FromArgb(alpha, r, g, b);
    }

    private static void ApplyBrushes(ResourceDictionary resources, AppearanceSettings appearance, bool isDark)
    {
        var normalized = AppearanceValidator.Normalize(appearance);
        var bgAlpha = (byte)Math.Clamp(Math.Round(normalized.NotchBackgroundOpacity * 255.0), 0, 255);

        // Notch surface uses explicit opacity only on the background brush so text/controls remain crisp.
        var notchBg = CreateColorFromHex(normalized.NotchBackgroundHex, Color.FromRgb(0x05, 0x05, 0x05), bgAlpha);
        var accent = CreateColorFromHex(normalized.AccentColorHex, Color.FromRgb(0x8B, 0x9C, 0xFF));
        var accentSubtle = Color.FromArgb(0x2E, accent.R, accent.G, accent.B);

        SetFrozenBrush(resources, "MoxiBackgroundBrush", notchBg);
        SetFrozenBrush(resources, "MoxiAccentBrush", accent);
        SetFrozenBrush(resources, "MoxiAccentSubtleBrush", accentSubtle);

        if (isDark)
        {
            SetFrozenBrush(resources, "MoxiElevatedSurfaceBrush", Color.FromRgb(0x14, 0x14, 0x14));
            SetFrozenBrush(resources, "MoxiSecondarySurfaceBrush", Color.FromRgb(0x1C, 0x1C, 0x1E));
            SetFrozenBrush(resources, "MoxiPrimaryTextBrush", Color.FromRgb(0xF5, 0xF5, 0xF7));
            SetFrozenBrush(resources, "MoxiSecondaryTextBrush", Color.FromRgb(0xA1, 0xA1, 0xAA));
            SetFrozenBrush(resources, "MoxiMutedTextBrush", Color.FromRgb(0x8E, 0x8E, 0x93));
            SetFrozenBrush(resources, "MoxiSubtleBorderBrush", Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "MoxiHoverSurfaceBrush", Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "MoxiPressedSurfaceBrush", Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF));

            SetFrozenBrush(resources, "SettingsWindowBgBrush", Color.FromRgb(0x10, 0x10, 0x12));
            SetFrozenBrush(resources, "SettingsSidebarBgBrush", Color.FromRgb(0x15, 0x15, 0x18));
            SetFrozenBrush(resources, "SettingsContentSurfaceBrush", Color.FromRgb(0x1B, 0x1B, 0x1F));
            SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", Color.FromRgb(0x22, 0x22, 0x27));
            SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", Color.FromRgb(0x29, 0x29, 0x2F));
            SetFrozenBrush(resources, "SettingsMutedTextBrush", Color.FromRgb(0x90, 0x90, 0x99));
            SetFrozenBrush(resources, "SettingsErrorBrush", Color.FromRgb(0xF0, 0x80, 0x80));
            SetFrozenBrush(resources, "SettingsErrorBgBrush", Color.FromArgb(0x26, 0xF0, 0x80, 0x80));
            SetFrozenBrush(resources, "SettingsSuccessBrush", Color.FromRgb(0x66, 0xD9, 0xB3));
        }
        else
        {
            SetFrozenBrush(resources, "MoxiElevatedSurfaceBrush", Color.FromRgb(0xF4, 0xF4, 0xF6));
            SetFrozenBrush(resources, "MoxiSecondarySurfaceBrush", Color.FromRgb(0xEA, 0xEA, 0xEF));
            SetFrozenBrush(resources, "MoxiPrimaryTextBrush", Color.FromRgb(0x16, 0x16, 0x1A));
            SetFrozenBrush(resources, "MoxiSecondaryTextBrush", Color.FromRgb(0x52, 0x52, 0x5B));
            SetFrozenBrush(resources, "MoxiMutedTextBrush", Color.FromRgb(0x6B, 0x6B, 0x76));
            SetFrozenBrush(resources, "MoxiSubtleBorderBrush", Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            SetFrozenBrush(resources, "MoxiHoverSurfaceBrush", Color.FromArgb(0x12, 0x00, 0x00, 0x00));
            SetFrozenBrush(resources, "MoxiPressedSurfaceBrush", Color.FromArgb(0x1F, 0x00, 0x00, 0x00));

            SetFrozenBrush(resources, "SettingsWindowBgBrush", Color.FromRgb(0xF5, 0xF5, 0xF7));
            SetFrozenBrush(resources, "SettingsSidebarBgBrush", Color.FromRgb(0xEC, 0xEC, 0xF0));
            SetFrozenBrush(resources, "SettingsContentSurfaceBrush", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", Color.FromRgb(0xF0, 0xF0, 0xF4));
            SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", Color.FromRgb(0xE4, 0xE4, 0xEA));
            SetFrozenBrush(resources, "SettingsMutedTextBrush", Color.FromRgb(0x63, 0x63, 0x6E));
            SetFrozenBrush(resources, "SettingsErrorBrush", Color.FromRgb(0xC2, 0x3B, 0x3B));
            SetFrozenBrush(resources, "SettingsErrorBgBrush", Color.FromArgb(0x1F, 0xC2, 0x3B, 0x3B));
            SetFrozenBrush(resources, "SettingsSuccessBrush", Color.FromRgb(0x1B, 0x8A, 0x64));
        }
    }

    private static void SetFrozenBrush(ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private static bool ReadWindowsAppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            var value = key?.GetValue(AppsUseLightThemeValue);
            return value is int intValue && intValue != 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
        {
            return;
        }

        MoxiSettings snapshot;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            snapshot = _lastSettings;
        }

        if (SettingsValidator.NormalizeTheme(snapshot.Theme) == "System")
        {
            Apply(snapshot);
        }
    }

    public void Dispose()
    {
        bool shouldUnsubscribe;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            shouldUnsubscribe = _subscribed;
            _subscribed = false;
        }

        if (shouldUnsubscribe)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);
}
