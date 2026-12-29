using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Moxi.Core.Configuration;

namespace Moxi.App.Services;

/// <summary>
/// Manages live Dark, Light, and System theme switching for the Settings window independently
/// from the notch surface palette (which derives readable foregrounds from <c>NotchBackgroundHex</c>).
/// Caches the last applied visual key so unrelated setting changes never recreate brushes.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const int DwmaUseImmersiveDarkMode = 20;
    private const string PersonalizeKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private readonly object _sync = new();
    private MoxiSettings _lastSettings = new();
    private (string BgHex, byte BgAlpha, string AccentHex)? _lastNotchKey;
    private (bool IsDark, string AccentHex)? _lastSettingsKey;
    private bool? _lastHighContrast;
    private bool _subscribed;
    private bool _disposed;

    public event EventHandler<bool>? EffectiveThemeChanged;

    public bool IsEffectiveDarkTheme { get; private set; } = true;

    public bool IsHighContrastActive { get; private set; }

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

    public void Apply(MoxiSettings settings) => Apply(settings, forceHighContrast: false);

    internal void Apply(MoxiSettings settings, bool forceHighContrast)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = AppearanceValidator.Normalize(settings.Appearance);
        var bgAlpha = (byte)Math.Clamp(Math.Round(normalized.NotchBackgroundOpacity * 255.0), 0, 255);
        var isDark = ResolveIsDark(settings.Theme);
        var isHighContrast = forceHighContrast || SystemParameters.HighContrast;
        var notchKey = (normalized.NotchBackgroundHex, bgAlpha, normalized.AccentColorHex);
        var settingsKey = (isDark, normalized.AccentColorHex);

        bool notchChanged;
        bool settingsChanged;
        bool themeChanged;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _lastSettings = settings;
            var hcChanged = _lastHighContrast != isHighContrast;
            notchChanged = hcChanged || _lastNotchKey != notchKey;
            settingsChanged = hcChanged || _lastSettingsKey != settingsKey;
            if (!notchChanged && !settingsChanged)
            {
                return;
            }

            themeChanged = _lastSettingsKey is null || _lastSettingsKey.Value.IsDark != isDark || hcChanged;
            _lastHighContrast = isHighContrast;
            _lastNotchKey = notchKey;
            _lastSettingsKey = settingsKey;
        }

        IsEffectiveDarkTheme = isDark;
        IsHighContrastActive = isHighContrast;

        var app = Application.Current;
        if (app is not null)
        {
            if (app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
            {
                return;
            }

            void ApplyResources()
            {
                if (_disposed || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
                {
                    return;
                }

                if (isHighContrast)
                {
                    ApplyHighContrastBrushes(app.Resources);
                }
                else
                {
                    if (notchChanged)
                    {
                        ApplyNotchBrushes(app.Resources, normalized, bgAlpha);
                    }

                    if (settingsChanged)
                    {
                        ApplySettingsBrushes(app.Resources, normalized, isDark);
                    }
                }

                if (themeChanged)
                {
                    EffectiveThemeChanged?.Invoke(this, isDark);
                }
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
        else if (themeChanged)
        {
            EffectiveThemeChanged?.Invoke(this, isDark);
        }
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

    public static void ApplyHighContrastBrushes(ResourceDictionary resources)
    {
        var windowBg = SystemColors.WindowColor;
        var windowText = SystemColors.WindowTextColor;
        var highlight = SystemColors.HighlightColor;
        var highlightText = SystemColors.HighlightTextColor;
        var controlBg = SystemColors.ControlColor;
        var grayText = SystemColors.GrayTextColor;
        var hotTrack = SystemColors.HotTrackColor;

        SetFrozenBrush(resources, "MoxiBackgroundBrush", windowBg);
        SetFrozenBrush(resources, "MoxiAccentBrush", highlight);
        var hcAccentText = ColorContrast.GetContrastRatio((highlight.R, highlight.G, highlight.B), (windowBg.R, windowBg.G, windowBg.B)) >= ColorContrast.NormalTextAaRatio
            ? highlight
            : windowText;
        SetFrozenBrush(resources, "MoxiAccentTextBrush", hcAccentText);
        SetFrozenBrush(resources, "MoxiAccentInkBrush", highlightText);
        SetFrozenBrush(resources, "MoxiAccentSubtleBrush", controlBg);
        SetFrozenBrush(resources, "MoxiFocusRingBrush", highlight);
        SetFrozenBrush(resources, "MoxiElevatedSurfaceBrush", controlBg);
        SetFrozenBrush(resources, "MoxiSecondarySurfaceBrush", controlBg);
        SetFrozenBrush(resources, "MoxiPrimaryTextBrush", windowText);
        SetFrozenBrush(resources, "MoxiSecondaryTextBrush", windowText);
        SetFrozenBrush(resources, "MoxiMutedTextBrush", grayText);
        SetFrozenBrush(resources, "MoxiSubtleBorderBrush", windowText);
        SetFrozenBrush(resources, "MoxiDividerBrush", windowText);
        SetFrozenBrush(resources, "MoxiHoverSurfaceBrush", highlight);
        SetFrozenBrush(resources, "MoxiPressedSurfaceBrush", hotTrack);
        SetFrozenBrush(resources, "MoxiScrollThumbBrush", windowText);
        SetFrozenBrush(resources, "MoxiSuccessBrush", highlight);
        SetFrozenBrush(resources, "MoxiWarningBrush", hotTrack);
        SetFrozenBrush(resources, "MoxiErrorBrush", hotTrack);
        SetFrozenBrush(resources, "MoxiInfoBrush", highlight);

        SetFrozenBrush(resources, "SettingsAccentBrush", highlight);
        SetFrozenBrush(resources, "SettingsAccentTextBrush", hcAccentText);
        SetFrozenBrush(resources, "SettingsAccentInkBrush", highlightText);
        SetFrozenBrush(resources, "SettingsWindowBgBrush", windowBg);
        SetFrozenBrush(resources, "SettingsSidebarBgBrush", controlBg);
        SetFrozenBrush(resources, "SettingsContentSurfaceBrush", windowBg);
        SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", controlBg);
        SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", highlight);
        SetFrozenBrush(resources, "SettingsKeycapBgBrush", controlBg);
        SetFrozenBrush(resources, "SettingsToggleOffTrackBrush", controlBg);
        SetFrozenBrush(resources, "SettingsToggleOffThumbBrush", windowText);
        SetFrozenBrush(resources, "SettingsPrimaryTextBrush", windowText);
        SetFrozenBrush(resources, "SettingsSecondaryTextBrush", windowText);
        SetFrozenBrush(resources, "SettingsMutedTextBrush", grayText);
        SetFrozenBrush(resources, "SettingsBorderBrush", windowText);
        SetFrozenBrush(resources, "SettingsScrollThumbBrush", windowText);
        SetFrozenBrush(resources, "SettingsErrorBrush", hotTrack);
        SetFrozenBrush(resources, "SettingsErrorBgBrush", controlBg);
        SetFrozenBrush(resources, "SettingsWarningBrush", hotTrack);
        SetFrozenBrush(resources, "SettingsWarningBgBrush", controlBg);
        SetFrozenBrush(resources, "SettingsSuccessBrush", highlight);
    }

    internal static void ApplyNotchBrushes(ResourceDictionary resources, AppearanceSettings appearance, byte bgAlpha)
    {
        // Notch brushes are derived strictly from the notch background so Settings theme never breaks notch contrast.
        var notchBg = CreateColorFromHex(appearance.NotchBackgroundHex, Color.FromRgb(0x07, 0x08, 0x0A), bgAlpha);
        var palette = ColorContrast.DeriveNotchPalette(appearance.NotchBackgroundHex, appearance.AccentColorHex);
        var accent = Color.FromRgb(palette.AccentOnSurface.R, palette.AccentOnSurface.G, palette.AccentOnSurface.B);
        var accentSubtle = Color.FromArgb(0x2E, accent.R, accent.G, accent.B);

        var bgRgb = (notchBg.R, notchBg.G, notchBg.B);
        var cardRgb = palette.SecondarySurface;
        var accentText = ColorContrast.EnsureContrast(
            ColorContrast.EnsureContrast((accent.R, accent.G, accent.B), bgRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText),
            cardRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText);
        var accentInk = ColorContrast.ShouldUseDarkForeground((accent.R, accent.G, accent.B))
            ? Color.FromRgb(0x07, 0x08, 0x0A)
            : Color.FromRgb(0xF7, 0xF7, 0xF5);

        SetFrozenBrush(resources, "MoxiBackgroundBrush", notchBg);
        SetFrozenBrush(resources, "MoxiAccentBrush", accent);
        SetFrozenBrush(resources, "MoxiAccentTextBrush", Color.FromRgb(accentText.R, accentText.G, accentText.B));
        SetFrozenBrush(resources, "MoxiAccentInkBrush", accentInk);
        SetFrozenBrush(resources, "MoxiAccentSubtleBrush", accentSubtle);
        SetFrozenBrush(resources, "MoxiFocusRingBrush", accent);
        SetFrozenBrush(resources, "MoxiElevatedSurfaceBrush", Color.FromRgb(palette.ElevatedSurface.R, palette.ElevatedSurface.G, palette.ElevatedSurface.B));
        SetFrozenBrush(resources, "MoxiSecondarySurfaceBrush", Color.FromRgb(palette.SecondarySurface.R, palette.SecondarySurface.G, palette.SecondarySurface.B));
        SetFrozenBrush(resources, "MoxiPrimaryTextBrush", Color.FromRgb(palette.PrimaryText.R, palette.PrimaryText.G, palette.PrimaryText.B));
        SetFrozenBrush(resources, "MoxiSecondaryTextBrush", Color.FromRgb(palette.SecondaryText.R, palette.SecondaryText.G, palette.SecondaryText.B));
        SetFrozenBrush(resources, "MoxiMutedTextBrush", Color.FromRgb(palette.MutedText.R, palette.MutedText.G, palette.MutedText.B));
        SetFrozenBrush(resources, "MoxiSubtleBorderBrush", Color.FromArgb(palette.SubtleBorder.A, palette.SubtleBorder.R, palette.SubtleBorder.G, palette.SubtleBorder.B));
        SetFrozenBrush(resources, "MoxiDividerBrush", Color.FromArgb(0x14, palette.PrimaryText.R, palette.PrimaryText.G, palette.PrimaryText.B));
        SetFrozenBrush(resources, "MoxiHoverSurfaceBrush", Color.FromArgb(palette.HoverSurface.A, palette.HoverSurface.R, palette.HoverSurface.G, palette.HoverSurface.B));
        SetFrozenBrush(resources, "MoxiPressedSurfaceBrush", Color.FromArgb(palette.PressedSurface.A, palette.PressedSurface.R, palette.PressedSurface.G, palette.PressedSurface.B));
        SetFrozenBrush(resources, "MoxiScrollThumbBrush", Color.FromArgb(palette.ScrollThumb.A, palette.ScrollThumb.R, palette.ScrollThumb.G, palette.ScrollThumb.B));
        var success = ColorContrast.EnsureContrast(
            ColorContrast.EnsureContrast((0x4A, 0xDE, 0x80), bgRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText),
            cardRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText);
        var warning = ColorContrast.EnsureContrast(
            ColorContrast.EnsureContrast((0xFB, 0xBF, 0x24), bgRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText),
            cardRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText);
        var error = ColorContrast.EnsureContrast(
            ColorContrast.EnsureContrast((0xFB, 0x71, 0x85), bgRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText),
            cardRgb, ColorContrast.NormalTextAaRatio, palette.PrimaryText);

        SetFrozenBrush(resources, "MoxiSuccessBrush", Color.FromRgb(success.R, success.G, success.B));
        SetFrozenBrush(resources, "MoxiWarningBrush", Color.FromRgb(warning.R, warning.G, warning.B));
        SetFrozenBrush(resources, "MoxiErrorBrush", Color.FromRgb(error.R, error.G, error.B));
        SetFrozenBrush(resources, "MoxiInfoBrush", accent);
    }

    internal static void ApplySettingsBrushes(ResourceDictionary resources, AppearanceSettings appearance, bool isDark)
    {
        // Settings window uses its own independent accent/surface/text tokens.
        var settingsAccentRaw = CreateColorFromHex(appearance.AccentColorHex, Color.FromRgb(0x7A, 0x97, 0xFF));
        var settingsBg = isDark ? (R: (byte)0x16, G: (byte)0x18, B: (byte)0x20) : (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF);
        var settingsAccentRatio = ColorContrast.GetContrastRatio((settingsAccentRaw.R, settingsAccentRaw.G, settingsAccentRaw.B), settingsBg);
        var settingsAccent = settingsAccentRatio >= ColorContrast.LargeTextOrUiAaRatio
            ? settingsAccentRaw
            : (isDark ? Color.FromRgb(0x9E, 0xAD, 0xFF) : Color.FromRgb(0x43, 0x61, 0xEE));
        var settingsAccentInk = ColorContrast.ShouldUseDarkForeground((settingsAccent.R, settingsAccent.G, settingsAccent.B))
            ? Color.FromRgb(0x07, 0x08, 0x0A)
            : Color.FromRgb(0xFF, 0xFF, 0xFF);

        var settingsAccentTextFallback = isDark ? (R: (byte)0x9E, G: (byte)0xAD, B: (byte)0xFF) : (R: (byte)0x3B, G: (byte)0x56, B: (byte)0xD8);
        var settingsAccentTextRgb = ColorContrast.EnsureContrast(
            (settingsAccent.R, settingsAccent.G, settingsAccent.B),
            settingsBg,
            ColorContrast.NormalTextAaRatio,
            settingsAccentTextFallback);

        SetFrozenBrush(resources, "SettingsAccentBrush", settingsAccent);
        SetFrozenBrush(resources, "SettingsAccentTextBrush", Color.FromRgb(settingsAccentTextRgb.R, settingsAccentTextRgb.G, settingsAccentTextRgb.B));
        SetFrozenBrush(resources, "SettingsAccentInkBrush", settingsAccentInk);

        if (isDark)
        {
            SetFrozenBrush(resources, "SettingsWindowBgBrush", Color.FromRgb(0x0E, 0x10, 0x15));
            SetFrozenBrush(resources, "SettingsSidebarBgBrush", Color.FromRgb(0x13, 0x15, 0x1C));
            SetFrozenBrush(resources, "SettingsContentSurfaceBrush", Color.FromRgb(0x16, 0x18, 0x20));
            SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", Color.FromRgb(0x20, 0x24, 0x2F));
            SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", Color.FromRgb(0x28, 0x2D, 0x3B));
            SetFrozenBrush(resources, "SettingsKeycapBgBrush", Color.FromRgb(0x25, 0x2A, 0x36));
            SetFrozenBrush(resources, "SettingsToggleOffTrackBrush", Color.FromRgb(0x2A, 0x2F, 0x3D));
            SetFrozenBrush(resources, "SettingsToggleOffThumbBrush", Color.FromRgb(0xB4, 0xBB, 0xCB));
            SetFrozenBrush(resources, "SettingsPrimaryTextBrush", Color.FromRgb(0xF5, 0xF6, 0xFA));
            SetFrozenBrush(resources, "SettingsSecondaryTextBrush", Color.FromRgb(0xA5, 0xAD, 0xBE));
            SetFrozenBrush(resources, "SettingsMutedTextBrush", Color.FromRgb(0x94, 0x9C, 0xB0));
            SetFrozenBrush(resources, "SettingsBorderBrush", Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "SettingsScrollThumbBrush", Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "SettingsErrorBrush", Color.FromRgb(0xFB, 0x71, 0x85));
            SetFrozenBrush(resources, "SettingsErrorBgBrush", Color.FromArgb(0x26, 0xFB, 0x71, 0x85));
            SetFrozenBrush(resources, "SettingsWarningBrush", Color.FromRgb(0xFB, 0xBF, 0x24));
            SetFrozenBrush(resources, "SettingsWarningBgBrush", Color.FromArgb(0x24, 0xFB, 0xBF, 0x24));
            SetFrozenBrush(resources, "SettingsSuccessBrush", Color.FromRgb(0x4A, 0xDE, 0x80));
        }
        else
        {
            SetFrozenBrush(resources, "SettingsWindowBgBrush", Color.FromRgb(0xF5, 0xF6, 0xFA));
            SetFrozenBrush(resources, "SettingsSidebarBgBrush", Color.FromRgb(0xEC, 0xEE, 0xF3));
            SetFrozenBrush(resources, "SettingsContentSurfaceBrush", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", Color.FromRgb(0xF0, 0xF2, 0xF7));
            SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", Color.FromRgb(0xE3, 0xE7, 0xF0));
            SetFrozenBrush(resources, "SettingsKeycapBgBrush", Color.FromRgb(0xE4, 0xE8, 0xF1));
            SetFrozenBrush(resources, "SettingsToggleOffTrackBrush", Color.FromRgb(0xCB, 0xD2, 0xE0));
            SetFrozenBrush(resources, "SettingsToggleOffThumbBrush", Color.FromRgb(0x4A, 0x51, 0x62));
            SetFrozenBrush(resources, "SettingsPrimaryTextBrush", Color.FromRgb(0x14, 0x16, 0x1F));
            SetFrozenBrush(resources, "SettingsSecondaryTextBrush", Color.FromRgb(0x4E, 0x55, 0x66));
            SetFrozenBrush(resources, "SettingsMutedTextBrush", Color.FromRgb(0x5D, 0x64, 0x75));
            SetFrozenBrush(resources, "SettingsBorderBrush", Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
            SetFrozenBrush(resources, "SettingsScrollThumbBrush", Color.FromArgb(0x3D, 0x00, 0x00, 0x00));
            SetFrozenBrush(resources, "SettingsErrorBrush", Color.FromRgb(0xC9, 0x2A, 0x2A));
            SetFrozenBrush(resources, "SettingsErrorBgBrush", Color.FromArgb(0x1E, 0xC9, 0x2A, 0x2A));
            SetFrozenBrush(resources, "SettingsWarningBrush", Color.FromRgb(0x9A, 0x5B, 0x00));
            SetFrozenBrush(resources, "SettingsWarningBgBrush", Color.FromArgb(0x1E, 0xD9, 0x77, 0x06));
            SetFrozenBrush(resources, "SettingsSuccessBrush", Color.FromRgb(0x12, 0x73, 0x47));
        }
    }

    private static void SetFrozenBrush(ResourceDictionary resources, string key, Color color)
    {
        if (resources[key] is SolidColorBrush existing && existing.IsFrozen && existing.Color == color)
        {
            return;
        }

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
