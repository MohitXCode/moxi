using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.App.Services;
using Moxi.Core.Configuration;
using Moxi.Core.Notch;

namespace Moxi.App.ViewModels.Settings;

public enum NotchPreviewMode
{
    Collapsed = 0,
    Media = 1,
    Expanded = 2,
}

public sealed partial class AccentPresetOption : ObservableObject
{
    private readonly Action<string>? _onSelected;
    private bool _isSelected;
    private bool _updatingFromModel;

    public AccentPresetOption(string name, string hex, Brush swatchBrush, Brush checkmarkBrush, Action<string>? onSelected = null)
    {
        Name = name;
        Hex = hex;
        SwatchBrush = swatchBrush;
        CheckmarkBrush = checkmarkBrush;
        _onSelected = onSelected;
    }

    public string Name { get; }

    public string Hex { get; }

    public Brush SwatchBrush { get; }

    public Brush CheckmarkBrush { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value && !_updatingFromModel)
            {
                _onSelected?.Invoke(Hex);
            }
        }
    }

    internal void SetSelectedFromModel(bool selected)
    {
        if (_isSelected == selected)
        {
            return;
        }

        _updatingFromModel = true;
        try
        {
            _isSelected = selected;
            OnPropertyChanged(nameof(IsSelected));
        }
        finally
        {
            _updatingFromModel = false;
        }
    }
}

/// <summary>
/// Manages Appearance &amp; Personalization settings bound to the authoritative <see cref="MoxiSettingsService"/>.
/// Uses shared <see cref="ColorContrast"/> palette derivation for preview accuracy, supports live instant
/// preview callbacks independent of debounced disk writes, and performs transactional appearance resets.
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

    private long _changeSeq;
    private long _opacityRev;
    private long _widthRev;
    private long _heightRev;
    private long _collapsedRadiusRev;
    private long _expandedRadiusRev;

    private bool _pendingReset;
    private long _resetRev;

    private readonly Dictionary<string, (Func<MoxiSettings, MoxiSettings> Apply, long Revision)> _pendingDiscrete = new(StringComparer.Ordinal);
    // Retains discrete edits that committed after a failed reset so retrying the older reset never overwrites them.
    private readonly Dictionary<string, (Func<MoxiSettings, MoxiSettings> Apply, long Revision)> _committedAfterReset = new(StringComparer.Ordinal);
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
    private bool _showCollapsedMediaTitle;

    [ObservableProperty]
    private NotchPreviewMode _previewMode = NotchPreviewMode.Collapsed;

    [ObservableProperty]
    private bool _isPreviewLightBackdrop;

    [ObservableProperty]
    private bool _isCompactHeight;

    [ObservableProperty]
    private bool _isResetConfirmationVisible;

    private CollapsedPresentationSpec _previewMediaSpec;
    private Brush _accentColorPreviewBrush = Brushes.Transparent;
    private Brush _backgroundColorPreviewBrush = Brushes.Transparent;
    private Brush _previewBackgroundBrush = Brushes.Transparent;
    private Brush _previewAccentBrush = Brushes.Transparent;
    private Brush _previewPrimaryTextBrush = Brushes.Transparent;
    private Brush _previewSecondaryTextBrush = Brushes.Transparent;
    private Brush _previewMutedTextBrush = Brushes.Transparent;
    private Brush _previewSecondarySurfaceBrush = Brushes.Transparent;
    private Brush _previewSubtleBorderBrush = Brushes.Transparent;

    [ObservableProperty]
    private string? _saveError;

    [ObservableProperty]
    private bool _isReadOnly;

    [ObservableProperty]
    private string? _recoveryMessage;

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
                var color = ThemeService.CreateColorFromHex(p.Hex, Color.FromRgb(0x8B, 0x9C, 0xFF));
                var brush = FreezeBrush(color);
                var checkmarkColor = ColorContrast.ShouldUseDarkForeground((color.R, color.G, color.B))
                    ? Color.FromRgb(0x07, 0x08, 0x0A)
                    : Color.FromRgb(0xFF, 0xFF, 0xFF);
                var checkmarkBrush = FreezeBrush(checkmarkColor);
                return new AccentPresetOption(p.Name, p.Hex, brush, checkmarkBrush, hex => SelectAccentPreset(hex));
            })
            .ToArray();

        ApplySnapshot(_settingsService.Current);
        UpdateSelectedAccentSwatch(AccentColorHex);
        RefreshPreviewMediaSpec();
        RefreshAllPreviewBrushes();
        ApplyLoadState(_settingsService.LoadState);
        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
    }

    public IReadOnlyList<AccentPresetOption> CuratedAccents { get; }

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool HasRecoveryBanner => !string.IsNullOrEmpty(RecoveryMessage);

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
        get => PreviewMode == NotchPreviewMode.Collapsed;
        set
        {
            if (value)
            {
                PreviewMode = NotchPreviewMode.Collapsed;
            }
        }
    }

    public bool IsPreviewMedia
    {
        get => PreviewMode == NotchPreviewMode.Media;
        set
        {
            if (value)
            {
                PreviewMode = NotchPreviewMode.Media;
            }
        }
    }

    public bool IsPreviewExpanded
    {
        get => PreviewMode == NotchPreviewMode.Expanded;
        set
        {
            if (value)
            {
                PreviewMode = NotchPreviewMode.Expanded;
            }
            else if (PreviewMode == NotchPreviewMode.Expanded)
            {
                PreviewMode = NotchPreviewMode.Collapsed;
            }
        }
    }

    public bool IsPreviewCollapsedOrMedia => PreviewMode != NotchPreviewMode.Expanded;

    public bool IsPreviewDarkBackdrop
    {
        get => !IsPreviewLightBackdrop;
        set
        {
            if (value)
            {
                IsPreviewLightBackdrop = false;
            }
        }
    }

    public double PreviewCollapsedWidth =>
        IsPreviewMedia ? _previewMediaSpec.TargetWidth : CollapsedWidth;

    public bool PreviewCollapsedShowArtwork => IsPreviewMedia && _previewMediaSpec.ShowMediaArtwork;

    public bool PreviewCollapsedShowTitle => IsPreviewMedia && _previewMediaSpec.ShowMediaTitle;

    public bool PreviewCollapsedShowPlaybackBars => IsPreviewMedia && _previewMediaSpec.ShowPlaybackBars;

    public bool PreviewCollapsedShowClock => !IsPreviewMedia || _previewMediaSpec.ShowClock;

    public string PreviewCollapsedSafeMediaTitle => IsPreviewMedia ? _previewMediaSpec.SafeMediaTitle : string.Empty;

    public string OpacityText => $"{Math.Round(NotchBackgroundOpacity * 100.0):0}%";

    public string CollapsedWidthText => $"{CollapsedWidth} px";

    public string CollapsedHeightText => $"{CollapsedHeight} px";

    public string CollapsedRadiusText => $"{CollapsedCornerRadius} px";

    public string ExpandedRadiusText => $"{ExpandedCornerRadius} px";

    public double EffectiveCollapsedCornerRadius =>
        NotchGeometrySpec.CalculateSignatureGeometry(CollapsedWidth, CollapsedHeight, CollapsedCornerRadius).CornerRadius;

    public bool IsCollapsedRadiusClamped => EffectiveCollapsedCornerRadius < CollapsedCornerRadius - 0.1;

    public string CollapsedRadiusEffectiveNote =>
        IsCollapsedRadiusClamped ? $"Effective radius: {EffectiveCollapsedCornerRadius:0} px for current size" : string.Empty;

    public double EffectiveExpandedCornerRadius =>
        NotchGeometrySpec.CalculateSignatureGeometry(332.0, 96.0, ExpandedCornerRadius).CornerRadius;

    public CornerRadius PreviewCollapsedCornerRadius => new(0, 0, EffectiveCollapsedCornerRadius, EffectiveCollapsedCornerRadius);

    public CornerRadius PreviewExpandedCornerRadius => new(0, 0, EffectiveExpandedCornerRadius, EffectiveExpandedCornerRadius);

    public Brush AccentColorPreviewBrush => _accentColorPreviewBrush;

    public Brush BackgroundColorPreviewBrush => _backgroundColorPreviewBrush;

    public Brush PreviewBackgroundBrush => _previewBackgroundBrush;

    public Brush PreviewAccentBrush => _previewAccentBrush;

    public Brush PreviewPrimaryTextBrush => _previewPrimaryTextBrush;

    public Brush PreviewSecondaryTextBrush => _previewSecondaryTextBrush;

    public Brush PreviewMutedTextBrush => _previewMutedTextBrush;

    public Brush PreviewSecondarySurfaceBrush => _previewSecondarySurfaceBrush;

    public Brush PreviewSubtleBorderBrush => _previewSubtleBorderBrush;

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnRecoveryMessageChanged(string? value) => OnPropertyChanged(nameof(HasRecoveryBanner));

    partial void OnAccentHexErrorChanged(string? value) => OnPropertyChanged(nameof(HasAccentHexError));

    partial void OnBackgroundHexErrorChanged(string? value) => OnPropertyChanged(nameof(HasBackgroundHexError));

    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    partial void OnPreviewModeChanged(NotchPreviewMode value)
    {
        OnPropertyChanged(nameof(IsPreviewCollapsed));
        OnPropertyChanged(nameof(IsPreviewMedia));
        OnPropertyChanged(nameof(IsPreviewExpanded));
        OnPropertyChanged(nameof(IsPreviewCollapsedOrMedia));
        NotifyPreviewCollapsedPresentationChanged();
    }

    partial void OnIsPreviewLightBackdropChanged(bool value) => OnPropertyChanged(nameof(IsPreviewDarkBackdrop));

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
        UpdateSelectedAccentSwatch(value);
        _accentColorPreviewBrush = FreezeBrush(ThemeService.CreateColorFromHex(value, Color.FromRgb(0x7A, 0x97, 0xFF)));
        RefreshPreviewPaletteBrushes();
        OnPropertyChanged(nameof(AccentColorPreviewBrush));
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
            AccentHexError = "Enter a 6-digit hex color (e.g. #7A97FF).";
        }
    }

    partial void OnNotchBackgroundHexChanged(string value)
    {
        _backgroundColorPreviewBrush = FreezeBrush(ThemeService.CreateColorFromHex(value, Color.FromRgb(0x07, 0x08, 0x0A)));
        RefreshPreviewBackgroundBrush();
        RefreshPreviewPaletteBrushes();
        OnPropertyChanged(nameof(BackgroundColorPreviewBrush));
        NotifyPreviewPaletteChanged();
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
            BackgroundHexError = "Enter a 6-digit hex color (e.g. #07080A).";
        }
    }

    partial void OnNotchBackgroundOpacityChanged(double value)
    {
        RefreshPreviewBackgroundBrush();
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
                _opacityRev = ++_changeSeq;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapsedWidthChanged(int value)
    {
        RefreshPreviewMediaSpec();
        OnPropertyChanged(nameof(CollapsedWidthText));
        OnPropertyChanged(nameof(EffectiveCollapsedCornerRadius));
        OnPropertyChanged(nameof(IsCollapsedRadiusClamped));
        OnPropertyChanged(nameof(CollapsedRadiusEffectiveNote));
        OnPropertyChanged(nameof(PreviewCollapsedCornerRadius));
        NotifyPreviewCollapsedPresentationChanged();
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinCollapsedWidth, AppearanceSettings.MaxCollapsedWidth);
            lock (_stateSync)
            {
                _pendingCollapsedWidth = clamped;
                _widthRev = ++_changeSeq;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapsedHeightChanged(int value)
    {
        OnPropertyChanged(nameof(CollapsedHeightText));
        OnPropertyChanged(nameof(EffectiveCollapsedCornerRadius));
        OnPropertyChanged(nameof(IsCollapsedRadiusClamped));
        OnPropertyChanged(nameof(CollapsedRadiusEffectiveNote));
        OnPropertyChanged(nameof(PreviewCollapsedCornerRadius));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinCollapsedHeight, AppearanceSettings.MaxCollapsedHeight);
            lock (_stateSync)
            {
                _pendingCollapsedHeight = clamped;
                _heightRev = ++_changeSeq;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapsedCornerRadiusChanged(int value)
    {
        OnPropertyChanged(nameof(CollapsedRadiusText));
        OnPropertyChanged(nameof(EffectiveCollapsedCornerRadius));
        OnPropertyChanged(nameof(IsCollapsedRadiusClamped));
        OnPropertyChanged(nameof(CollapsedRadiusEffectiveNote));
        OnPropertyChanged(nameof(PreviewCollapsedCornerRadius));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinCollapsedCornerRadius, AppearanceSettings.MaxCollapsedCornerRadius);
            lock (_stateSync)
            {
                _pendingCollapsedRadius = clamped;
                _collapsedRadiusRev = ++_changeSeq;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnExpandedCornerRadiusChanged(int value)
    {
        OnPropertyChanged(nameof(ExpandedRadiusText));
        OnPropertyChanged(nameof(EffectiveExpandedCornerRadius));
        OnPropertyChanged(nameof(PreviewExpandedCornerRadius));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, AppearanceSettings.MinExpandedCornerRadius, AppearanceSettings.MaxExpandedCornerRadius);
            lock (_stateSync)
            {
                _pendingExpandedRadius = clamped;
                _expandedRadiusRev = ++_changeSeq;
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

    partial void OnShowCollapsedMediaTitleChanged(bool value)
    {
        RefreshPreviewMediaSpec();
        NotifyPreviewCollapsedPresentationChanged();
        if (!_applyingFromService)
        {
            QueueDiscretePersist(nameof(ShowCollapsedMediaTitle), s => s with { Appearance = s.Appearance with { ShowCollapsedMediaTitle = value } });
        }
    }

    private void NotifyPreviewCollapsedPresentationChanged()
    {
        OnPropertyChanged(nameof(PreviewCollapsedWidth));
        OnPropertyChanged(nameof(PreviewCollapsedShowArtwork));
        OnPropertyChanged(nameof(PreviewCollapsedShowTitle));
        OnPropertyChanged(nameof(PreviewCollapsedShowPlaybackBars));
        OnPropertyChanged(nameof(PreviewCollapsedShowClock));
        OnPropertyChanged(nameof(PreviewCollapsedSafeMediaTitle));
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
    private async Task RetryLoadAsync()
    {
        try
        {
            var loaded = await _settingsService.RetryLoadAsync().ConfigureAwait(false);
            var state = _settingsService.LoadState;
            _uiDispatch(() =>
            {
                if (_disposed)
                {
                    return;
                }

                ApplyLoadState(state);
                ApplySnapshot(loaded);
                if (!state.IsReadOnly && !HasAnyPendingEdits())
                {
                    SaveError = null;
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = "Could not reload settings. Try again later.";
                }
            });
        }
    }

    /// <summary>
    /// Transactionally resets only <c>Theme</c> and <c>Appearance</c> to defaults.
    /// Pending edits remain intact if persistence fails, failed reset intent is retained for Retry,
    /// and newer edits made after the reset request are preserved.
    /// </summary>
    [RelayCommand]
    public async Task<bool> ConfirmResetAppearanceAsync()
    {
        IsResetConfirmationVisible = false;
        CancelDebounce();

        lock (_stateSync)
        {
            _pendingReset = true;
            _resetRev = ++_changeSeq;
            var superseded = _committedAfterReset
                .Where(kv => kv.Value.Revision <= _resetRev)
                .Select(kv => kv.Key)
                .ToArray();
            foreach (var k in superseded)
            {
                _committedAfterReset.Remove(k);
            }
        }

        return await TrackWriteAsync(FlushPendingBatchCoreAsync).ConfigureAwait(false);
    }

    public void DiscardPendingChanges()
    {
        CancelDebounce();
        lock (_stateSync)
        {
            _pendingReset = false;
            _pendingOpacity = null;
            _pendingCollapsedWidth = null;
            _pendingCollapsedHeight = null;
            _pendingCollapsedRadius = null;
            _pendingExpandedRadius = null;
            _changeSeq++;
            _opacityRev = _changeSeq;
            _widthRev = _changeSeq;
            _heightRev = _changeSeq;
            _collapsedRadiusRev = _changeSeq;
            _expandedRadiusRev = _changeSeq;
            _resetRev = _changeSeq;
            _pendingDiscrete.Clear();
            _committedAfterReset.Clear();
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
            // Prior write errors retain their pending edits/reset intent for retry below.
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
        bool doReset;
        long resetRev;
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
        List<(string Key, Func<MoxiSettings, MoxiSettings> Apply, long Revision)> committedAfterReset;

        lock (_stateSync)
        {
            doReset = _pendingReset;
            resetRev = _resetRev;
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
            committedAfterReset = _committedAfterReset.Select(kv => (kv.Key, kv.Value.Apply, kv.Value.Revision)).ToList();
        }

        if (!doReset && !opacity.HasValue && !width.HasValue && !height.HasValue && !cRadius.HasValue && !eRadius.HasValue && discrete.Count == 0)
        {
            return true;
        }

        try
        {
            await _settingsService.UpdateAsync(s =>
            {
                var next = s;
                if (doReset)
                {
                    next = next with
                    {
                        Theme = MoxiSettings.DefaultTheme,
                        Appearance = new AppearanceSettings(),
                    };

                    // Re-apply discrete/slider edits that already committed after the failed reset.
                    foreach (var committed in committedAfterReset.OrderBy(e => e.Revision))
                    {
                        if (committed.Revision > resetRev)
                        {
                            next = committed.Apply(next);
                        }
                    }
                }

                // Apply only edits that are not superseded by a newer reset.
                foreach (var entry in discrete.OrderBy(e => e.Revision))
                {
                    if (!doReset || entry.Revision > resetRev)
                    {
                        next = entry.Apply(next);
                    }
                }

                var app = next.Appearance;
                if (opacity.HasValue && (!doReset || opRev > resetRev))
                {
                    app = app with { NotchBackgroundOpacity = opacity.Value };
                }

                if (width.HasValue && (!doReset || wRev > resetRev))
                {
                    app = app with { CollapsedWidth = width.Value };
                }

                if (height.HasValue && (!doReset || hRev > resetRev))
                {
                    app = app with { CollapsedHeight = height.Value };
                }

                if (cRadius.HasValue && (!doReset || crRev > resetRev))
                {
                    app = app with { CollapsedCornerRadius = cRadius.Value };
                }

                if (eRadius.HasValue && (!doReset || erRev > resetRev))
                {
                    app = app with { ExpandedCornerRadius = eRadius.Value };
                }

                return next with { Appearance = app };
            }).ConfigureAwait(false);

            bool anyRemaining;
            lock (_stateSync)
            {
                if (doReset && _resetRev == resetRev)
                {
                    _pendingReset = false;
                    _committedAfterReset.Clear();
                }
                else if (_pendingReset && !doReset)
                {
                    // Record committed slider values so a subsequent retry of an older failed reset preserves them.
                    if (opacity.HasValue && opRev > _resetRev)
                    {
                        var val = opacity.Value;
                        _committedAfterReset[nameof(NotchBackgroundOpacity)] = (s => s with { Appearance = s.Appearance with { NotchBackgroundOpacity = val } }, opRev);
                    }

                    if (width.HasValue && wRev > _resetRev)
                    {
                        var val = width.Value;
                        _committedAfterReset[nameof(CollapsedWidth)] = (s => s with { Appearance = s.Appearance with { CollapsedWidth = val } }, wRev);
                    }

                    if (height.HasValue && hRev > _resetRev)
                    {
                        var val = height.Value;
                        _committedAfterReset[nameof(CollapsedHeight)] = (s => s with { Appearance = s.Appearance with { CollapsedHeight = val } }, hRev);
                    }

                    if (cRadius.HasValue && crRev > _resetRev)
                    {
                        var val = cRadius.Value;
                        _committedAfterReset[nameof(CollapsedCornerRadius)] = (s => s with { Appearance = s.Appearance with { CollapsedCornerRadius = val } }, crRev);
                    }

                    if (eRadius.HasValue && erRev > _resetRev)
                    {
                        var val = eRadius.Value;
                        _committedAfterReset[nameof(ExpandedCornerRadius)] = (s => s with { Appearance = s.Appearance with { ExpandedCornerRadius = val } }, erRev);
                    }

                    foreach (var entry in discrete)
                    {
                        if (entry.Revision > _resetRev)
                        {
                            _committedAfterReset[entry.Key] = (entry.Apply, entry.Revision);
                        }
                    }
                }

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

                // Clear any older edits captured before the committed reset revision.
                if (doReset)
                {
                    if (_opacityRev <= resetRev)
                    {
                        _pendingOpacity = null;
                    }

                    if (_widthRev <= resetRev)
                    {
                        _pendingCollapsedWidth = null;
                    }

                    if (_heightRev <= resetRev)
                    {
                        _pendingCollapsedHeight = null;
                    }

                    if (_collapsedRadiusRev <= resetRev)
                    {
                        _pendingCollapsedRadius = null;
                    }

                    if (_expandedRadiusRev <= resetRev)
                    {
                        _pendingExpandedRadius = null;
                    }

                    var staleKeys = _pendingDiscrete
                        .Where(kv => kv.Value.Revision <= resetRev)
                        .Select(kv => kv.Key)
                        .ToArray();
                    foreach (var k in staleKeys)
                    {
                        _pendingDiscrete.Remove(k);
                    }
                }

                anyRemaining = HasAnyPendingEditsLocked();
            }

            if (!anyRemaining)
            {
                var authoritative = _settingsService.Current;
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        SaveError = null;
                        if (doReset)
                        {
                            AccentHexError = null;
                            BackgroundHexError = null;
                            ApplySnapshot(authoritative);
                        }
                    }
                });
            }

            return !anyRemaining;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var message = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : doReset
                    ? "Could not reset appearance settings. Your changes are retained — retry or discard before closing."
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

            revision = ++_changeSeq;
            _pendingDiscrete[key] = (updater, revision);
        }

        _ = TrackWriteAsync(() => PersistSingleDiscreteCoreAsync(key, updater, revision));
    }

    private async Task<bool> PersistSingleDiscreteCoreAsync(string key, Func<MoxiSettings, MoxiSettings> updater, long revision)
    {
        lock (_stateSync)
        {
            if (_pendingReset && revision <= _resetRev)
            {
                return true;
            }
        }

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

                if (_pendingReset && revision > _resetRev)
                {
                    _committedAfterReset[key] = (updater, revision);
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
            // Prior failure retained its pending edit or reset intent.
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
        _pendingReset
        || _pendingOpacity.HasValue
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
                ApplyLoadState(state);
            }
        });
    }

    private void ApplyLoadState(SettingsLoadState state)
    {
        IsReadOnly = state.IsReadOnly;
        RecoveryMessage = state.Message;
    }

    private void ApplySnapshot(MoxiSettings settings)
    {
        var appearance = AppearanceValidator.Normalize(settings.Appearance);
        bool keepTheme, keepAccent, keepBg, keepMotion, keepShowMediaTitle, keepOpacity, keepWidth, keepHeight, keepCRadius, keepERadius;
        lock (_stateSync)
        {
            keepTheme = _pendingDiscrete.ContainsKey(nameof(Theme)) || _pendingReset;
            keepAccent = _pendingDiscrete.ContainsKey(nameof(AccentColorHex)) || _pendingReset;
            keepBg = _pendingDiscrete.ContainsKey(nameof(NotchBackgroundHex)) || _pendingReset;
            keepMotion = _pendingDiscrete.ContainsKey(nameof(MotionMode)) || _pendingReset;
            keepShowMediaTitle = _pendingDiscrete.ContainsKey(nameof(ShowCollapsedMediaTitle)) || _pendingReset;
            keepOpacity = _pendingOpacity.HasValue || _pendingReset;
            keepWidth = _pendingCollapsedWidth.HasValue || _pendingReset;
            keepHeight = _pendingCollapsedHeight.HasValue || _pendingReset;
            keepCRadius = _pendingCollapsedRadius.HasValue || _pendingReset;
            keepERadius = _pendingExpandedRadius.HasValue || _pendingReset;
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

            if (!keepShowMediaTitle)
            {
                ShowCollapsedMediaTitle = appearance.ShowCollapsedMediaTitle;
            }
        }
        finally
        {
            _applyingFromService = false;
        }
    }

    private void RefreshPreviewMediaSpec()
    {
        _previewMediaSpec = CollapsedPresentationPolicy.Resolve(
            new CollapsedPresentationInput(
                BaseCollapsedWidth: CollapsedWidth,
                MaxDisplayWidth: NotchGeometrySpec.AdaptiveCombinedMaxWidth,
                HasActiveMedia: true,
                IsMediaPlaying: true,
                ShowMediaTitle: ShowCollapsedMediaTitle,
                MediaTitle: "Midnight Drive",
                HasActiveTimer: false,
                IsTimerRunning: false,
                IsTimerBreak: false));
    }

    private void RefreshAllPreviewBrushes()
    {
        _accentColorPreviewBrush = FreezeBrush(ThemeService.CreateColorFromHex(AccentColorHex, Color.FromRgb(0x7A, 0x97, 0xFF)));
        _backgroundColorPreviewBrush = FreezeBrush(ThemeService.CreateColorFromHex(NotchBackgroundHex, Color.FromRgb(0x07, 0x08, 0x0A)));
        RefreshPreviewBackgroundBrush();
        RefreshPreviewPaletteBrushes();
    }

    private void RefreshPreviewBackgroundBrush()
    {
        var alpha = (byte)Math.Clamp(Math.Round(NotchBackgroundOpacity * 255.0), 0, 255);
        _previewBackgroundBrush = FreezeBrush(ThemeService.CreateColorFromHex(NotchBackgroundHex, Color.FromRgb(0x05, 0x05, 0x05), alpha));
    }

    private void RefreshPreviewPaletteBrushes()
    {
        var palette = ColorContrast.DeriveNotchPalette(NotchBackgroundHex, AccentColorHex);
        _previewAccentBrush = FreezeBrush(Color.FromRgb(palette.AccentOnSurface.R, palette.AccentOnSurface.G, palette.AccentOnSurface.B));
        _previewPrimaryTextBrush = FreezeBrush(Color.FromRgb(palette.PrimaryText.R, palette.PrimaryText.G, palette.PrimaryText.B));
        _previewSecondaryTextBrush = FreezeBrush(Color.FromRgb(palette.SecondaryText.R, palette.SecondaryText.G, palette.SecondaryText.B));
        _previewMutedTextBrush = FreezeBrush(Color.FromRgb(palette.MutedText.R, palette.MutedText.G, palette.MutedText.B));
        _previewSecondarySurfaceBrush = FreezeBrush(Color.FromRgb(palette.SecondarySurface.R, palette.SecondarySurface.G, palette.SecondarySurface.B));
        _previewSubtleBorderBrush = FreezeBrush(Color.FromArgb(palette.SubtleBorder.A, palette.SubtleBorder.R, palette.SubtleBorder.G, palette.SubtleBorder.B));
    }

    private void NotifyPreviewPaletteChanged()
    {
        OnPropertyChanged(nameof(PreviewBackgroundBrush));
        OnPropertyChanged(nameof(PreviewAccentBrush));
        OnPropertyChanged(nameof(PreviewPrimaryTextBrush));
        OnPropertyChanged(nameof(PreviewSecondaryTextBrush));
        OnPropertyChanged(nameof(PreviewMutedTextBrush));
        OnPropertyChanged(nameof(PreviewSecondarySurfaceBrush));
        OnPropertyChanged(nameof(PreviewSubtleBorderBrush));
    }

    private void UpdateSelectedAccentSwatch(string normalizedHex)
    {
        foreach (var preset in CuratedAccents)
        {
            preset.SetSelectedFromModel(string.Equals(preset.Hex, normalizedHex, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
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
