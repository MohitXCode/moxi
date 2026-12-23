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
    private (bool IsDark, string BgHex, byte BgAlpha, string AccentHex, bool HighContrast)? _lastAppliedKey;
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

    public void Apply(MoxiSettings settings) => Apply(settings, forceHighContrast: false);

    internal void Apply(MoxiSettings settings, bool forceHighContrast)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = AppearanceValidator.Normalize(settings.Appearance);
        var bgAlpha = (byte)Math.Clamp(Math.Round(normalized.NotchBackgroundOpacity * 255.0), 0, 255);
        var isDark = ResolveIsDark(settings.Theme);
        var isHighContrast = forceHighContrast || SystemParameters.HighContrast;
        var key = (isDark, normalized.NotchBackgroundHex, bgAlpha, normalized.AccentColorHex, isHighContrast);

        bool themeChanged;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _lastSettings = settings;
            if (_lastAppliedKey == key)
            {
                return;
            }

            themeChanged = _lastAppliedKey is null || _lastAppliedKey.Value.IsDark != isDark || _lastAppliedKey.Value.HighContrast != isHighContrast;
            _lastAppliedKey = key;
        }

        IsEffectiveDarkTheme = isDark;

        var app = Application.Current;
        if (app is not null)
        {
            void ApplyResources()
            {
                if (isHighContrast)
                {
                    ApplyHighContrastBrushes(app.Resources);
                    return;
                }

                ApplyBrushes(app.Resources, normalized, bgAlpha, isDark);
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

        if (themeChanged)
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
        SetFrozenBrush(resources, "MoxiAccentSubtleBrush", controlBg);
        SetFrozenBrush(resources, "MoxiElevatedSurfaceBrush", controlBg);
        SetFrozenBrush(resources, "MoxiSecondarySurfaceBrush", controlBg);
        SetFrozenBrush(resources, "MoxiPrimaryTextBrush", windowText);
        SetFrozenBrush(resources, "MoxiSecondaryTextBrush", windowText);
        SetFrozenBrush(resources, "MoxiMutedTextBrush", grayText);
        SetFrozenBrush(resources, "MoxiSubtleBorderBrush", windowText);
        SetFrozenBrush(resources, "MoxiHoverSurfaceBrush", highlight);
        SetFrozenBrush(resources, "MoxiPressedSurfaceBrush", hotTrack);
        SetFrozenBrush(resources, "MoxiScrollThumbBrush", windowText);

        SetFrozenBrush(resources, "SettingsAccentBrush", highlight);
        SetFrozenBrush(resources, "SettingsAccentInkBrush", highlightText);
        SetFrozenBrush(resources, "SettingsWindowBgBrush", windowBg);
        SetFrozenBrush(resources, "SettingsSidebarBgBrush", controlBg);
        SetFrozenBrush(resources, "SettingsContentSurfaceBrush", windowBg);
        SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", controlBg);
        SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", highlight);
        SetFrozenBrush(resources, "SettingsPrimaryTextBrush", windowText);
        SetFrozenBrush(resources, "SettingsSecondaryTextBrush", windowText);
        SetFrozenBrush(resources, "SettingsMutedTextBrush", grayText);
        SetFrozenBrush(resources, "SettingsBorderBrush", windowText);
        SetFrozenBrush(resources, "SettingsScrollThumbBrush", windowText);
        SetFrozenBrush(resources, "SettingsErrorBrush", hotTrack);
        SetFrozenBrush(resources, "SettingsErrorBgBrush", controlBg);
        SetFrozenBrush(resources, "SettingsSuccessBrush", highlight);
    }

    private static void ApplyBrushes(ResourceDictionary resources, AppearanceSettings appearance, byte bgAlpha, bool isDark)
    {
        // Notch brushes are derived strictly from the notch background so Settings theme never breaks notch contrast.
        var notchBg = CreateColorFromHex(appearance.NotchBackgroundHex, Color.FromRgb(0x05, 0x05, 0x05), bgAlpha);
        var palette = ColorContrast.DeriveNotchPalette(appearance.NotchBackgroundHex, appearance.AccentColorHex);
        var accent = Color.FromRgb(palette.AccentOnSurface.R, palette.AccentOnSurface.G, palette.AccentOnSurface.B);
        var accentSubtle = Color.FromArgb(0x2E, accent.R, accent.G, accent.B);

        SetFrozenBrush(resources, "MoxiBackgroundBrush", notchBg);
        SetFrozenBrush(resources, "MoxiAccentBrush", accent);
        SetFrozenBrush(resources, "MoxiAccentSubtleBrush", accentSubtle);
        SetFrozenBrush(resources, "MoxiElevatedSurfaceBrush", Color.FromRgb(palette.ElevatedSurface.R, palette.ElevatedSurface.G, palette.ElevatedSurface.B));
        SetFrozenBrush(resources, "MoxiSecondarySurfaceBrush", Color.FromRgb(palette.SecondarySurface.R, palette.SecondarySurface.G, palette.SecondarySurface.B));
        SetFrozenBrush(resources, "MoxiPrimaryTextBrush", Color.FromRgb(palette.PrimaryText.R, palette.PrimaryText.G, palette.PrimaryText.B));
        SetFrozenBrush(resources, "MoxiSecondaryTextBrush", Color.FromRgb(palette.SecondaryText.R, palette.SecondaryText.G, palette.SecondaryText.B));
        SetFrozenBrush(resources, "MoxiMutedTextBrush", Color.FromRgb(palette.MutedText.R, palette.MutedText.G, palette.MutedText.B));
        SetFrozenBrush(resources, "MoxiSubtleBorderBrush", Color.FromArgb(palette.SubtleBorder.A, palette.SubtleBorder.R, palette.SubtleBorder.G, palette.SubtleBorder.B));
        SetFrozenBrush(resources, "MoxiHoverSurfaceBrush", Color.FromArgb(palette.HoverSurface.A, palette.HoverSurface.R, palette.HoverSurface.G, palette.HoverSurface.B));
        SetFrozenBrush(resources, "MoxiPressedSurfaceBrush", Color.FromArgb(palette.PressedSurface.A, palette.PressedSurface.R, palette.PressedSurface.G, palette.PressedSurface.B));
        SetFrozenBrush(resources, "MoxiScrollThumbBrush", Color.FromArgb(palette.ScrollThumb.A, palette.ScrollThumb.R, palette.ScrollThumb.G, palette.ScrollThumb.B));

        // Settings window uses its own independent accent/surface/text tokens.
        var settingsAccentRaw = CreateColorFromHex(appearance.AccentColorHex, Color.FromRgb(0x8B, 0x9C, 0xFF));
        var settingsBg = isDark ? (R: (byte)0x1B, G: (byte)0x1B, B: (byte)0x1F) : (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF);
        var settingsAccentRatio = ColorContrast.GetContrastRatio((settingsAccentRaw.R, settingsAccentRaw.G, settingsAccentRaw.B), settingsBg);
        var settingsAccent = settingsAccentRatio >= ColorContrast.LargeTextOrUiAaRatio
            ? settingsAccentRaw
            : (isDark ? Color.FromRgb(0x9E, 0xAD, 0xFF) : Color.FromRgb(0x45, 0x56, 0xC8));
        var settingsAccentInk = ColorContrast.ShouldUseDarkForeground((settingsAccent.R, settingsAccent.G, settingsAccent.B))
            ? Color.FromRgb(0x12, 0x12, 0x16)
            : Color.FromRgb(0xFF, 0xFF, 0xFF);

        SetFrozenBrush(resources, "SettingsAccentBrush", settingsAccent);
        SetFrozenBrush(resources, "SettingsAccentInkBrush", settingsAccentInk);

        if (isDark)
        {
            SetFrozenBrush(resources, "SettingsWindowBgBrush", Color.FromRgb(0x10, 0x10, 0x12));
            SetFrozenBrush(resources, "SettingsSidebarBgBrush", Color.FromRgb(0x15, 0x15, 0x18));
            SetFrozenBrush(resources, "SettingsContentSurfaceBrush", Color.FromRgb(0x1B, 0x1B, 0x1F));
            SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", Color.FromRgb(0x22, 0x22, 0x27));
            SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", Color.FromRgb(0x29, 0x29, 0x2F));
            SetFrozenBrush(resources, "SettingsPrimaryTextBrush", Color.FromRgb(0xF5, 0xF5, 0xF7));
            SetFrozenBrush(resources, "SettingsSecondaryTextBrush", Color.FromRgb(0xB4, 0xB4, 0xBE));
            SetFrozenBrush(resources, "SettingsMutedTextBrush", Color.FromRgb(0x96, 0x96, 0xA1));
            SetFrozenBrush(resources, "SettingsBorderBrush", Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "SettingsScrollThumbBrush", Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "SettingsErrorBrush", Color.FromRgb(0xF0, 0x80, 0x80));
            SetFrozenBrush(resources, "SettingsErrorBgBrush", Color.FromArgb(0x26, 0xF0, 0x80, 0x80));
            SetFrozenBrush(resources, "SettingsSuccessBrush", Color.FromRgb(0x66, 0xD9, 0xB3));
        }
        else
        {
            SetFrozenBrush(resources, "SettingsWindowBgBrush", Color.FromRgb(0xF5, 0xF5, 0xF7));
            SetFrozenBrush(resources, "SettingsSidebarBgBrush", Color.FromRgb(0xEC, 0xEC, 0xF0));
            SetFrozenBrush(resources, "SettingsContentSurfaceBrush", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetFrozenBrush(resources, "SettingsElevatedSurfaceBrush", Color.FromRgb(0xF0, 0xF0, 0xF4));
            SetFrozenBrush(resources, "SettingsHoverSurfaceBrush", Color.FromRgb(0xE4, 0xE4, 0xEA));
            SetFrozenBrush(resources, "SettingsPrimaryTextBrush", Color.FromRgb(0x16, 0x16, 0x1A));
            SetFrozenBrush(resources, "SettingsSecondaryTextBrush", Color.FromRgb(0x4A, 0x4A, 0x54));
            SetFrozenBrush(resources, "SettingsMutedTextBrush", Color.FromRgb(0x5E, 0x5E, 0x69));
            SetFrozenBrush(resources, "SettingsBorderBrush", Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
            SetFrozenBrush(resources, "SettingsScrollThumbBrush", Color.FromArgb(0x3D, 0x00, 0x00, 0x00));
            SetFrozenBrush(resources, "SettingsErrorBrush", Color.FromRgb(0xB8, 0x2F, 0x2F));
            SetFrozenBrush(resources, "SettingsErrorBgBrush", Color.FromArgb(0x1E, 0xC2, 0x3B, 0x3B));
            SetFrozenBrush(resources, "SettingsSuccessBrush", Color.FromRgb(0x16, 0x7A, 0x58));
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
