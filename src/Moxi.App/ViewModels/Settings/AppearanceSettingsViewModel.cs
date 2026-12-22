using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.App.Services;
using Moxi.Core.Configuration;

namespace Moxi.App.ViewModels.Settings;

public sealed record AccentPresetOption(string Name, string Hex, Brush SwatchBrush);

/// <summary>
/// Manages Appearance &amp; Personalization settings bound to the authoritative <see cref="MoxiSettingsService"/>.
/// Supports live theme switching, curated and validated custom hex colors, surface-only opacity,
/// safe notch geometry bounds, motion intensity, live preview state, and isolated appearance reset.
/// </summary>
public sealed partial class AppearanceSettingsViewModel : ObservableObject, IDisposable
{
    private readonly MoxiSettingsService _settingsService;
    private readonly Action<Action> _uiDispatch;
    private readonly TimeSpan _debounceDelay;
    private readonly object _stateSync = new();

    private CancellationTokenSource? _debounceCts;
    private Task _activeWrites = Task.CompletedTask;

    private double? _pendingOpacity;
    private int? _pendingCollapsedWidth;
    private int? _pendingCollapsedHeight;
    private int? _pendingCollapsedRadius;
    private int? _pendingExpandedRadius;

    private long _opacityRev;
    private long _widthRev;
    private long _heightRev;
    private long _collapsedRadiusRev;
    private long _expandedRadiusRev;

    private readonly Dictionary<string, (Func<MoxiSettings, MoxiSettings> Apply, long Revision)> _pendingDiscrete = new(StringComparer.Ordinal);
    private long _discreteRevision;
    private bool _applyingFromService;
    private bool _disposed;

    [ObservableProperty]
    private string _theme = MoxiSettings.DefaultTheme;

    [ObservableProperty]
    private string _accentColorHex = AppearanceSettings.DefaultAccentHex;

    [ObservableProperty]
    private string _accentHexInput = AppearanceSettings.DefaultAccentHex;

    [ObservableProperty]
    private string? _accentHexError;

    [ObservableProperty]
    private string _notchBackgroundHex = AppearanceSettings.DefaultBackgroundHex;

    [ObservableProperty]
    private string _backgroundHexInput = AppearanceSettings.DefaultBackgroundHex;

    [ObservableProperty]
    private string? _backgroundHexError;

    [ObservableProperty]
    private double _notchBackgroundOpacity = AppearanceSettings.DefaultBackgroundOpacity;

    [ObservableProperty]
    private int _collapsedWidth = AppearanceSettings.DefaultCollapsedWidth;

    [ObservableProperty]
    private int _collapsedHeight = AppearanceSettings.DefaultCollapsedHeight;

    [ObservableProperty]
    private int _collapsedCornerRadius = AppearanceSettings.DefaultCollapsedCornerRadius;

    [ObservableProperty]
    private int _expandedCornerRadius = AppearanceSettings.DefaultExpandedCornerRadius;

    [ObservableProperty]
    private string _motionMode = AppearanceSettings.DefaultMotionMode;

    [ObservableProperty]
    private bool _isPreviewExpanded;

    [ObservableProperty]
    private bool _isResetConfirmationVisible;

    [ObservableProperty]
    private string? _saveError;

    [ObservableProperty]
    private bool _isReadOnly;

    public AppearanceSettingsViewModel(
        MoxiSettingsService settingsService,
        TimeSpan? debounceDelay = null,
        Action<Action>? uiDispatch = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(250);
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;

        CuratedAccents = AppearanceSettings.CuratedAccents
            .Select(p =>
            {
                var brush = new SolidColorBrush(ThemeService.CreateColorFromHex(p.Hex, Color.FromRgb(0x8B, 0x9C, 0xFF)));
                brush.Freeze();
                return new AccentPresetOption(p.Name, p.Hex, brush);
            })
            .ToArray();

        ApplySnapshot(_settingsService.Current);
        IsReadOnly = _settingsService.IsReadOnly;
        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
    }

    public IReadOnlyList<AccentPresetOption> CuratedAccents { get; }

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool HasAccentHexError => !string.IsNullOrEmpty(AccentHexError);

    public bool HasBackgroundHexError => !string.IsNullOrEmpty(BackgroundHexError);

    public bool CanEdit => !IsReadOnly;

    public bool HasPendingChanges
    {
        get
        {
            lock (_stateSync)
            {
                return HasAnyPendingEditsLocked() || !_activeWrites.IsCompleted;
            }
        }
    }

    public bool IsThemeSystem
    {
        get => Theme == "System";
        set
        {
            if (value)
            {
                Theme = "System";
            }
        }
    }

    public bool IsThemeDark
    {
        get => Theme == "Dark";
        set
        {
            if (value)
            {
                Theme = "Dark";
            }
        }
    }

    public bool IsThemeLight
    {
        get => Theme == "Light";
        set
        {
            if (value)
            {
                Theme = "Light";
            }
        }
    }

    public bool IsMotionDefault
    {
        get => MotionMode == "Default";
        set
        {
            if (value)
            {
                MotionMode = "Default";
            }
        }
    }

    public bool IsMotionSubtle
    {
        get => MotionMode == "Subtle";
        set
        {
            if (value)
            {
                MotionMode = "Subtle";
            }
        }
    }

    public bool IsMotionOff
    {
        get => MotionMode == "Off";
        set
        {
            if (value)
            {
                MotionMode = "Off";
            }
        }
    }

    public bool IsPreviewCollapsed
    {
        get => !IsPreviewExpanded;
        set
        {
            if (value)
            {
                IsPreviewExpanded = false;
            }
        }
    }

    public string OpacityText => $"{Math.Round(NotchBackgroundOpacity * 100.0):0}%";

    public string CollapsedWidthText => $"{CollapsedWidth} px";

    public string CollapsedHeightText => $"{CollapsedHeight} px";

    public string CollapsedRadiusText => $"{CollapsedCornerRadius} px";

    public string ExpandedRadiusText => $"{ExpandedCornerRadius} px";

    public CornerRadius PreviewCollapsedCornerRadius => new(0, 0, CollapsedCornerRadius, CollapsedCornerRadius);

    public CornerRadius PreviewExpandedCornerRadius => new(0, 0, ExpandedCornerRadius, ExpandedCornerRadius);

    public Brush PreviewBackgroundBrush
    {
        get
        {
            var alpha = (byte)Math.Clamp(Math.Round(NotchBackgroundOpacity * 255.0), 0, 255);
            var brush = new SolidColorBrush(ThemeService.CreateColorFromHex(NotchBackgroundHex, Color.FromRgb(0x05, 0x05, 0x05), alpha));
            brush.Freeze();
            return brush;
        }
    }

    public Brush PreviewAccentBrush
    {
        get
        {
            var brush = new SolidColorBrush(ThemeService.CreateColorFromHex(AccentColorHex, Color.FromRgb(0x8B, 0x9C, 0xFF)));
            brush.Freeze();
            return brush;
        }
    }

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnAccentHexErrorChanged(string? value) => OnPropertyChanged(nameof(HasAccentHexError));

    partial void OnBackgroundHexErrorChanged(string? value) => OnPropertyChanged(nameof(HasBackgroundHexError));

    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    partial void OnIsPreviewExpandedChanged(bool value) => OnPropertyChanged(nameof(IsPreviewCollapsed));

    partial void OnThemeChanged(string value)
    {
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(IsThemeLight));
        if (!_applyingFromService)
        {
            var normalized = SettingsValidator.NormalizeTheme(value);
            QueueDiscretePersist(nameof(Theme), s => s with { Theme = normalized });
        }
    }

    partial void OnAccentColorHexChanged(string value)
    {
        OnPropertyChanged(nameof(PreviewAccentBrush));
        if (!_applyingFromService)
        {
            var normalized = AppearanceValidator.TryNormalizeHex(value, out var hex) ? hex : AppearanceSettings.DefaultAccentHex;
            QueueDiscretePersist(nameof(AccentColorHex), s => s with { Appearance = s.Appearance with { AccentColorHex = normalized } });
        }
    }

    partial void OnAccentHexInputChanged(string value)
    {
        if (_applyingFromService)
        {
            AccentHexError = null;
            return;
        }

        if (AppearanceValidator.TryNormalizeHex(value, out var normalized))
        {
            AccentHexError = null;
            if (!string.Equals(AccentColorHex, normalized, StringComparison.Ordinal))
            {
                AccentColorHex = normalized;
            }
        }
        else
        {
            AccentHexError = "Enter a 6-digit hex color (e.g. #8B9CFF).";
        }
    }

    partial void OnNotchBackgroundHexChanged(string value)
    {
        OnPropertyChanged(nameof(PreviewBackgroundBrush));
        if (!_applyingFromService)
        {
            var normalized = AppearanceValidator.TryNormalizeHex(value, out var hex) ? hex : AppearanceSettings.DefaultBackgroundHex;
            QueueDiscretePersist(nameof(NotchBackgroundHex), s => s with { Appearance = s.Appearance with { NotchBackgroundHex = normalized } });
        }
    }

    partial void OnBackgroundHexInputChanged(string value)
    {
        if (_applyingFromService)
        {
            BackgroundHexError = null;
            return;
        }

        if (AppearanceValidator.TryNormalizeHex(value, out var normalized))
        {
            BackgroundHexError = null;
            if (!string.Equals(NotchBackgroundHex, normalized, StringComparison.Ordinal))
            {
                NotchBackgroundHex = normalized;
            }
        }
        else
        {
            BackgroundHexError = "Enter a 6-digit hex color (e.g. #050505).";
        }
    }

    partial void OnNotchBackgroundOpacityChanged(double value)
    {
        OnPropertyChanged(nameof(OpacityText));
        OnPropertyChanged(nameof(PreviewBackgroundBrush));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(
                double.IsNaN(value) || double.IsInfinity(value) ? AppearanceSettings.DefaultBackgroundOpacity : value,
                AppearanceSettings.MinBackgroundOpacity,
                AppearanceSettings.MaxBackgroundOpacity);
            lock (_stateSync)
            {
                _pendingOpacity = clamped;
                _opacityRev++;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapsedWidthChanged(int value)
    {
        OnPropertyChanged(nameof(CollapsedWidthText));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinCollapsedWidth, AppearanceSettings.MaxCollapsedWidth);
            lock (_stateSync)
            {
                _pendingCollapsedWidth = clamped;
                _widthRev++;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapsedHeightChanged(int value)
    {
        OnPropertyChanged(nameof(CollapsedHeightText));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinCollapsedHeight, AppearanceSettings.MaxCollapsedHeight);
            lock (_stateSync)
            {
                _pendingCollapsedHeight = clamped;
                _heightRev++;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapsedCornerRadiusChanged(int value)
    {
        OnPropertyChanged(nameof(CollapsedRadiusText));
        OnPropertyChanged(nameof(PreviewCollapsedCornerRadius));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinCollapsedCornerRadius, AppearanceSettings.MaxCollapsedCornerRadius);
            lock (_stateSync)
            {
                _pendingCollapsedRadius = clamped;
                _collapsedRadiusRev++;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnExpandedCornerRadiusChanged(int value)
    {
        OnPropertyChanged(nameof(ExpandedRadiusText));
        OnPropertyChanged(nameof(PreviewExpandedCornerRadius));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinExpandedCornerRadius, AppearanceSettings.MaxExpandedCornerRadius);
            lock (_stateSync)
            {
                _pendingExpandedRadius = clamped;
                _expandedRadiusRev++;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnMotionModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsMotionDefault));
        OnPropertyChanged(nameof(IsMotionSubtle));
        OnPropertyChanged(nameof(IsMotionOff));
        if (!_applyingFromService)
        {
            var normalized = AppearanceValidator.NormalizeMotionMode(value);
            QueueDiscretePersist(nameof(MotionMode), s => s with { Appearance = s.Appearance with { MotionMode = normalized } });
        }
    }

    [RelayCommand]
    private void SelectAccentPreset(string? hex)
    {
        if (AppearanceValidator.TryNormalizeHex(hex, out var normalized))
        {
            AccentHexInput = normalized;
        }
    }

    [RelayCommand]
    private void RequestResetAppearance() => IsResetConfirmationVisible = true;

    [RelayCommand]
    private void CancelResetAppearance() => IsResetConfirmationVisible = false;

    [RelayCommand]
    public async Task ConfirmResetAppearanceAsync()
    {
        IsResetConfirmationVisible = false;
        CancelDebounce();

        // Clear any pending appearance-only edits before writing reset defaults so stale sliders cannot re-apply.
        lock (_stateSync)
        {
            _pendingOpacity = null;
            _pendingCollapsedWidth = null;
            _pendingCollapsedHeight = null;
            _pendingCollapsedRadius = null;
            _pendingExpandedRadius = null;
            _opacityRev++;
            _widthRev++;
            _heightRev++;
            _collapsedRadiusRev++;
            _expandedRadiusRev++;
            _pendingDiscrete.Clear();
            _discreteRevision++;
        }

        _ = await TrackWriteAsync(async () =>
        {
            try
            {
                await _settingsService.UpdateAsync(s => s with
                {
                    Theme = MoxiSettings.DefaultTheme,
                    Appearance = new AppearanceSettings(),
                }).ConfigureAwait(false);

                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        ApplySnapshot(_settingsService.Current);
                        SaveError = null;
                    }
                });
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        SaveError = "Could not reset appearance settings. Try again later.";
                    }
                });
                return false;
            }
        }).ConfigureAwait(false);
    }

    public void DiscardPendingChanges()
    {
        CancelDebounce();
        lock (_stateSync)
        {
            _pendingOpacity = null;
            _pendingCollapsedWidth = null;
            _pendingCollapsedHeight = null;
            _pendingCollapsedRadius = null;
            _pendingExpandedRadius = null;
            _opacityRev++;
            _widthRev++;
            _heightRev++;
            _collapsedRadiusRev++;
            _expandedRadiusRev++;
            _pendingDiscrete.Clear();
            _discreteRevision++;
        }

        var authoritative = _settingsService.Current;
        _uiDispatch(() =>
        {
            if (_disposed)
            {
                return;
            }

            SaveError = null;
            AccentHexError = null;
            BackgroundHexError = null;
            ApplySnapshot(authoritative);
        });
    }

    public async Task<bool> FlushPendingAsync()
    {
        CancelDebounce();

        Task prior;
        lock (_stateSync)
        {
            prior = _activeWrites;
        }

        try
        {
            await prior.ConfigureAwait(false);
        }
        catch
        {
            // Prior write errors retain their pending edits for retry below.
        }

        if (!HasAnyPendingEdits())
        {
            return true;
        }

        if (_settingsService.IsReadOnly)
        {
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = "Settings are in read-only recovery mode and cannot be saved.";
                }
            });
            return false;
        }

        return await TrackWriteAsync(FlushPendingBatchCoreAsync).ConfigureAwait(false);
    }

    private async Task<bool> FlushPendingBatchCoreAsync()
    {
        double? opacity;
        long opRev;
        int? width;
        long wRev;
        int? height;
        long hRev;
        int? cRadius;
        long crRev;
        int? eRadius;
        long erRev;
        List<(string Key, Func<MoxiSettings, MoxiSettings> Apply, long Revision)> discrete;

        lock (_stateSync)
        {
            opacity = _pendingOpacity;
            opRev = _opacityRev;
            width = _pendingCollapsedWidth;
            wRev = _widthRev;
            height = _pendingCollapsedHeight;
            hRev = _heightRev;
            cRadius = _pendingCollapsedRadius;
            crRev = _collapsedRadiusRev;
            eRadius = _pendingExpandedRadius;
            erRev = _expandedRadiusRev;
            discrete = _pendingDiscrete.Select(kv => (kv.Key, kv.Value.Apply, kv.Value.Revision)).ToList();
        }

        if (!opacity.HasValue && !width.HasValue && !height.HasValue && !cRadius.HasValue && !eRadius.HasValue && discrete.Count == 0)
        {
            return true;
        }

        try
        {
            await _settingsService.UpdateAsync(s =>
            {
                var next = s;
                foreach (var entry in discrete)
                {
                    next = entry.Apply(next);
                }

                var app = next.Appearance;
                if (opacity.HasValue)
                {
                    app = app with { NotchBackgroundOpacity = opacity.Value };
                }

                if (width.HasValue)
                {
                    app = app with { CollapsedWidth = width.Value };
                }

                if (height.HasValue)
                {
                    app = app with { CollapsedHeight = height.Value };
                }

                if (cRadius.HasValue)
                {
                    app = app with { CollapsedCornerRadius = cRadius.Value };
                }

                if (eRadius.HasValue)
                {
                    app = app with { ExpandedCornerRadius = eRadius.Value };
                }

                return next with { Appearance = app };
            }).ConfigureAwait(false);

            bool anyRemaining;
            lock (_stateSync)
            {
                if (opacity.HasValue && _opacityRev == opRev)
                {
                    _pendingOpacity = null;
                }

                if (width.HasValue && _widthRev == wRev)
                {
                    _pendingCollapsedWidth = null;
                }

                if (height.HasValue && _heightRev == hRev)
                {
                    _pendingCollapsedHeight = null;
                }

                if (cRadius.HasValue && _collapsedRadiusRev == crRev)
                {
                    _pendingCollapsedRadius = null;
                }

                if (eRadius.HasValue && _expandedRadiusRev == erRev)
                {
                    _pendingExpandedRadius = null;
                }

                foreach (var entry in discrete)
                {
                    if (_pendingDiscrete.TryGetValue(entry.Key, out var current) && current.Revision == entry.Revision)
                    {
                        _pendingDiscrete.Remove(entry.Key);
                    }
                }

                anyRemaining = HasAnyPendingEditsLocked();
            }

            if (!anyRemaining)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        SaveError = null;
                    }
                });
            }

            return !anyRemaining;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var message = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save appearance settings. Your changes are retained — retry or discard before closing.";
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = message;
                }
            });
            return false;
        }
    }

    private void ScheduleDebouncedPersist()
    {
        CancellationToken token;
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_debounceDelay, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                await TrackWriteAsync(FlushPendingBatchCoreAsync).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer slider adjustment, flush, or disposal.
            }
        }, token);
    }

    private void QueueDiscretePersist(string key, Func<MoxiSettings, MoxiSettings> updater)
    {
        long revision;
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            revision = ++_discreteRevision;
            _pendingDiscrete[key] = (updater, revision);
        }

        _ = TrackWriteAsync(() => PersistSingleDiscreteCoreAsync(key, updater, revision));
    }

    private async Task<bool> PersistSingleDiscreteCoreAsync(string key, Func<MoxiSettings, MoxiSettings> updater, long revision)
    {
        try
        {
            await _settingsService.UpdateAsync(updater).ConfigureAwait(false);

            bool anyRemaining;
            lock (_stateSync)
            {
                if (_pendingDiscrete.TryGetValue(key, out var current) && current.Revision == revision)
                {
                    _pendingDiscrete.Remove(key);
                }

                anyRemaining = HasAnyPendingEditsLocked();
            }

            if (!anyRemaining)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        SaveError = null;
                    }
                });
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var message = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save appearance settings. Your changes are retained — retry or discard before closing.";
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = message;
                }
            });
            return false;
        }
    }

    private Task<bool> TrackWriteAsync(Func<Task<bool>> operation)
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return Task.FromResult(!HasAnyPendingEditsLocked());
            }

            var prior = _activeWrites;
            var chained = RunAfterAsync(prior, operation);
            _activeWrites = chained;
            return chained;
        }
    }

    private static async Task<bool> RunAfterAsync(Task prior, Func<Task<bool>> operation)
    {
        try
        {
            await prior.ConfigureAwait(false);
        }
        catch
        {
            // Prior failure retained its pending edit.
        }

        return await operation().ConfigureAwait(false);
    }

    private bool HasAnyPendingEdits()
    {
        lock (_stateSync)
        {
            return HasAnyPendingEditsLocked();
        }
    }

    private bool HasAnyPendingEditsLocked() =>
        _pendingOpacity.HasValue
        || _pendingCollapsedWidth.HasValue
        || _pendingCollapsedHeight.HasValue
        || _pendingCollapsedRadius.HasValue
        || _pendingExpandedRadius.HasValue
        || _pendingDiscrete.Count > 0;

    private void OnSettingsChanged(object? sender, MoxiSettings settings)
    {
        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                ApplySnapshot(settings);
            }
        });
    }

    private void OnLoadStateChanged(object? sender, SettingsLoadState state)
    {
        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                IsReadOnly = state.IsReadOnly;
            }
        });
    }

    private void ApplySnapshot(MoxiSettings settings)
    {
        var appearance = AppearanceValidator.Normalize(settings.Appearance);
        bool keepTheme, keepAccent, keepBg, keepMotion, keepOpacity, keepWidth, keepHeight, keepCRadius, keepERadius;
        lock (_stateSync)
        {
            keepTheme = _pendingDiscrete.ContainsKey(nameof(Theme));
            keepAccent = _pendingDiscrete.ContainsKey(nameof(AccentColorHex));
            keepBg = _pendingDiscrete.ContainsKey(nameof(NotchBackgroundHex));
            keepMotion = _pendingDiscrete.ContainsKey(nameof(MotionMode));
            keepOpacity = _pendingOpacity.HasValue;
            keepWidth = _pendingCollapsedWidth.HasValue;
            keepHeight = _pendingCollapsedHeight.HasValue;
            keepCRadius = _pendingCollapsedRadius.HasValue;
            keepERadius = _pendingExpandedRadius.HasValue;
        }

        _applyingFromService = true;
        try
        {
            if (!keepTheme)
            {
                Theme = SettingsValidator.NormalizeTheme(settings.Theme);
            }

            if (!keepAccent)
            {
                AccentColorHex = appearance.AccentColorHex;
                if (string.IsNullOrEmpty(AccentHexError))
                {
                    AccentHexInput = appearance.AccentColorHex;
                }
            }

            if (!keepBg)
            {
                NotchBackgroundHex = appearance.NotchBackgroundHex;
                if (string.IsNullOrEmpty(BackgroundHexError))
                {
                    BackgroundHexInput = appearance.NotchBackgroundHex;
                }
            }

            if (!keepOpacity)
            {
                NotchBackgroundOpacity = appearance.NotchBackgroundOpacity;
            }

            if (!keepWidth)
            {
                CollapsedWidth = appearance.CollapsedWidth;
            }

            if (!keepHeight)
            {
                CollapsedHeight = appearance.CollapsedHeight;
            }

            if (!keepCRadius)
            {
                CollapsedCornerRadius = appearance.CollapsedCornerRadius;
            }

            if (!keepERadius)
            {
                ExpandedCornerRadius = appearance.ExpandedCornerRadius;
            }

            if (!keepMotion)
            {
                MotionMode = appearance.MotionMode;
            }
        }
        finally
        {
            _applyingFromService = false;
        }
    }

    private void CancelDebounce()
    {
        lock (_stateSync)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }

    public void Dispose()
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        _settingsService.SettingsChanged -= OnSettingsChanged;
        _settingsService.LoadStateChanged -= OnLoadStateChanged;
    }

    private static void DefaultUiDispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _ = dispatcher.BeginInvoke(action);
        }
    }
}
