using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Notch;
using Moxi.Core.Platform;

namespace Moxi.App.ViewModels.Settings;

public sealed record MonitorOptionItem(string DeviceName, string DisplayLabel, bool IsPrimary, bool IsMissing = false)
{
    public override string ToString() => DisplayLabel;
}

public sealed record MonitorModeOption(string Mode, string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

public sealed record HorizontalPositionOption(HorizontalNotchPosition Position, string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

public sealed record PreviewMonitorItem(
    string DeviceName,
    string Label,
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsSelected,
    bool IsPrimary);

/// <summary>
/// Manages startup registration reconciliation, startup visibility, display selection,
/// horizontal positioning, and fullscreen suppression bound to <see cref="MoxiSettingsService"/>.
/// </summary>
public sealed partial class BehaviorSettingsViewModel : ObservableObject, IDisposable
{
    private readonly MoxiSettingsService _settingsService;
    private readonly IStartupService _startupService;
    private readonly IPlatformWindowService _windowService;
    private readonly Action<Action> _uiDispatch;
    private readonly TimeSpan _debounceDelay;
    private readonly object _stateSync = new();

    [Flags]
    private enum PendingFields
    {
        None = 0,
        StartHiddenInTray = 1 << 0,
        HideInFullscreen = 1 << 1,
        HorizontalPosition = 1 << 2,
        HorizontalOffsetDip = 1 << 3,
        MonitorMode = 1 << 4,
        PreferredMonitorDeviceName = 1 << 5,
        LaunchAtStartup = 1 << 6,
        All = StartHiddenInTray | HideInFullscreen | HorizontalPosition | HorizontalOffsetDip | MonitorMode | PreferredMonitorDeviceName | LaunchAtStartup,
    }

    private BehaviorSettings _pendingBehavior;
    private string _pendingMonitorMode;
    private string? _pendingPreferredMonitor;
    private bool _pendingLaunchAtStartup;
    private int? _pendingDebouncedOffset;
    private CancellationTokenSource? _debounceCts;
    private bool _hasPending;
    private PendingFields _dirtyFields;
    private long _changeSeq;
    private long _settingsEventSeq;
    private Task _activeWrites = Task.CompletedTask;
    private IReadOnlyList<DisplayInfo> _cachedDisplays = [];
    private bool _applying;
    private bool _disposed;

    [ObservableProperty]
    private bool _launchAtStartup;

    [ObservableProperty]
    private StartupRegistrationState _startupState = StartupRegistrationState.Disabled;

    [ObservableProperty]
    private string _startupStatusMessage = "Startup registration is off.";

    [ObservableProperty]
    private bool _hasStartupError;

    [ObservableProperty]
    private bool _isStartupWarning;

    [ObservableProperty]
    private bool _startHiddenInTray;

    [ObservableProperty]
    private bool _hideInFullscreen;

    [ObservableProperty]
    private string _monitorMode = DisplaySelectionPolicy.ModePrimary;

    [ObservableProperty]
    private string? _preferredMonitorDeviceName;

    [ObservableProperty]
    private bool _isPreferredMonitorMissing;

    [ObservableProperty]
    private HorizontalNotchPosition _horizontalPosition = HorizontalNotchPosition.Center;

    [ObservableProperty]
    private int _horizontalOffsetDip;

    [ObservableProperty]
    private string? _saveError;

    [ObservableProperty]
    private string? _recoveryMessage;

    [ObservableProperty]
    private bool _isReadOnly;

    [ObservableProperty]
    private bool _isResetConfirmationVisible;

    public BehaviorSettingsViewModel(
        MoxiSettingsService settingsService,
        IStartupService startupService,
        IPlatformWindowService windowService,
        Action<Action>? uiDispatch = null,
        TimeSpan? debounceDelay = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(startupService);
        ArgumentNullException.ThrowIfNull(windowService);

        _settingsService = settingsService;
        _startupService = startupService;
        _windowService = windowService;
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(250);

        var current = _settingsService.Current;
        _pendingBehavior = current.Behavior;
        _pendingMonitorMode = current.MonitorMode;
        _pendingPreferredMonitor = current.PreferredMonitorDeviceName;
        _pendingLaunchAtStartup = current.LaunchAtStartup;

        MonitorModeOptions =
        [
            new(DisplaySelectionPolicy.ModePrimary, "Primary display"),
            new(DisplaySelectionPolicy.ModeActive, "Active display (pointer)"),
            new(DisplaySelectionPolicy.ModeSpecific, "Specific display"),
        ];

        PositionOptions =
        [
            new(HorizontalNotchPosition.Center, "Center"),
            new(HorizontalNotchPosition.Left, "Left"),
            new(HorizontalNotchPosition.Right, "Right"),
        ];

        ApplySnapshot(current);
        ApplyLoadState(_settingsService.LoadState);
        RefreshMonitors();
        RefreshStartupState();

        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
        _windowService.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public IReadOnlyList<MonitorModeOption> MonitorModeOptions { get; }

    public IReadOnlyList<HorizontalPositionOption> PositionOptions { get; }

    public ObservableCollection<MonitorOptionItem> MonitorOptions { get; } = [];

    public ObservableCollection<PreviewMonitorItem> PreviewMonitors { get; } = [];

    public bool HasMultipleMonitors => PreviewMonitors.Count > 1;

    public bool IsSpecificMonitorSelected =>
        string.Equals(MonitorMode, DisplaySelectionPolicy.ModeSpecific, StringComparison.OrdinalIgnoreCase);

    public bool IsLeftPositionSelected
    {
        get => HorizontalPosition == HorizontalNotchPosition.Left;
        set
        {
            if (value)
            {
                HorizontalPosition = HorizontalNotchPosition.Left;
            }
        }
    }

    public bool IsCenterPositionSelected
    {
        get => HorizontalPosition == HorizontalNotchPosition.Center;
        set
        {
            if (value)
            {
                HorizontalPosition = HorizontalNotchPosition.Center;
            }
        }
    }

    public bool IsRightPositionSelected
    {
        get => HorizontalPosition == HorizontalNotchPosition.Right;
        set
        {
            if (value)
            {
                HorizontalPosition = HorizontalNotchPosition.Right;
            }
        }
    }

    public bool CanResetPosition => HorizontalPosition != HorizontalNotchPosition.Center || HorizontalOffsetDip != 0;

    public bool CanEdit => !IsReadOnly;

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool HasRecoveryBanner => !string.IsNullOrEmpty(RecoveryMessage);

    public const double PreviewTrackWidthDip = 264.0;
    public const double PreviewNotchWidthDip = 60.0;

    private bool? _rollbackStartupOsState;
    private bool _hasUnresolvedRollback;

    public string HorizontalOffsetDisplay => HorizontalOffsetDip == 0 ? "0 DIP" : $"{HorizontalOffsetDip:+0;-0;0} DIP";

    public string PreviewPositionSummary
    {
        get
        {
            var align = HorizontalPosition switch
            {
                HorizontalNotchPosition.Left => "Left",
                HorizontalNotchPosition.Right => "Right",
                _ => "Center",
            };
            return $"{align} · {HorizontalOffsetDisplay}";
        }
    }

    public string PreviewDisplaySummary
    {
        get
        {
            var displays = _cachedDisplays;
            var resolved = ResolvePreviewDisplay(displays);
            var index = -1;
            for (var i = 0; i < displays.Count; i++)
            {
                if (string.Equals(displays[i].DeviceName, resolved.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }

            var scale = (int)Math.Round(resolved.EffectiveDpiScaleX * 100);
            var label = index >= 0
                ? $"Display {index + 1}{(resolved.IsPrimary ? " (Primary)" : string.Empty)}"
                : "Synthetic display";
            var suffix = IsPreferredMonitorMissing ? " · Fallback" : string.Empty;
            return $"{label} — {(int)resolved.Width} × {(int)resolved.Height} · {scale}%{suffix}";
        }
    }

    /// <summary>
    /// Computes the horizontal preview coordinate using the shared <see cref="DisplaySelectionPolicy.CalculatePlacement"/>
    /// formula mapped linearly onto the synthetic preview track width for the resolved display.
    /// </summary>
    public double PreviewOffsetX
    {
        get
        {
            var resolved = ResolvePreviewDisplay(_cachedDisplays);
            const double hostWidth = NotchGeometrySpec.DefaultHostWidthDip;
            const double visibleWidth = NotchGeometrySpec.DefaultCollapsedWidth + (NotchGeometrySpec.DefaultShoulderWidth * 2.0);
            var placement = DisplaySelectionPolicy.CalculatePlacement(
                resolved,
                hostWidth,
                hostHeightDip: NotchGeometrySpec.DefaultHostHeightDip,
                HorizontalPosition,
                HorizontalOffsetDip,
                visibleWidthDip: visibleWidth);

            if (resolved.DipWidth > 0 && resolved.DipWidth < hostWidth)
            {
                var centerRatio = Math.Clamp(
                    ((placement.Left + (hostWidth / 2.0)) - resolved.DipLeft) / resolved.DipWidth,
                    0.0,
                    1.0);
                return Math.Round(Math.Clamp(
                    (centerRatio * PreviewTrackWidthDip) - (PreviewNotchWidthDip / 2.0),
                    0.0,
                    PreviewTrackWidthDip - PreviewNotchWidthDip), 2);
            }

            var usableHostRange = resolved.DipWidth - hostWidth;
            var ratio = usableHostRange > 0
                ? Math.Clamp((placement.Left - resolved.DipLeft) / usableHostRange, 0.0, 1.0)
                : 0.5;
            return Math.Round(ratio * (PreviewTrackWidthDip - PreviewNotchWidthDip), 2);
        }
    }

    public bool HasUnresolvedRollback
    {
        get
        {
            lock (_stateSync)
            {
                return _hasUnresolvedRollback;
            }
        }
    }

    public bool HasPendingChanges
    {
        get
        {
            lock (_stateSync)
            {
                return _hasPending || _pendingDebouncedOffset.HasValue || _hasUnresolvedRollback || !_activeWrites.IsCompleted;
            }
        }
    }

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnRecoveryMessageChanged(string? value) => OnPropertyChanged(nameof(HasRecoveryBanner));

    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    partial void OnMonitorModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsSpecificMonitorSelected));
        UpdateMissingMonitorFlag();
        RefreshPreviewState();
        if (!_applying)
        {
            QueueUpdate(PendingFields.MonitorMode, b => b, monitorMode: value);
        }
    }

    partial void OnPreferredMonitorDeviceNameChanged(string? value)
    {
        UpdateMissingMonitorFlag();
        RefreshPreviewState();
        if (!_applying)
        {
            QueueUpdate(PendingFields.PreferredMonitorDeviceName, b => b, preferredMonitor: value);
        }
    }

    partial void OnStartHiddenInTrayChanged(bool value)
    {
        if (!_applying)
        {
            QueueUpdate(PendingFields.StartHiddenInTray, b => b with { StartHiddenInTray = value });
        }
    }

    partial void OnHideInFullscreenChanged(bool value)
    {
        if (!_applying)
        {
            QueueUpdate(PendingFields.HideInFullscreen, b => b with { HideInFullscreen = value });
        }
    }

    partial void OnHorizontalPositionChanged(HorizontalNotchPosition value)
    {
        OnPropertyChanged(nameof(IsLeftPositionSelected));
        OnPropertyChanged(nameof(IsCenterPositionSelected));
        OnPropertyChanged(nameof(IsRightPositionSelected));
        OnPropertyChanged(nameof(CanResetPosition));
        OnPropertyChanged(nameof(PreviewPositionSummary));
        OnPropertyChanged(nameof(PreviewOffsetX));
        if (!_applying)
        {
            QueueUpdate(PendingFields.HorizontalPosition, b => b with { HorizontalPosition = value });
        }
    }

    partial void OnHorizontalOffsetDipChanged(int value)
    {
        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(CanResetPosition));
        OnPropertyChanged(nameof(PreviewPositionSummary));
        OnPropertyChanged(nameof(PreviewOffsetX));
        if (!_applying)
        {
            var clamped = Math.Clamp(value, BehaviorSettings.MinHorizontalOffsetDip, BehaviorSettings.MaxHorizontalOffsetDip);
            ScheduleDebouncedOffsetPersist(clamped);
        }
    }

    partial void OnLaunchAtStartupChanged(bool value)
    {
        if (_applying || IsReadOnly)
        {
            return;
        }

        var priorOsEnabled = _startupService.GetState().State == StartupRegistrationState.Enabled;
        var result = _startupService.SetEnabled(value);
        StartupState = result.State;
        StartupStatusMessage = result.Message;
        IsStartupWarning = result.State is StartupRegistrationState.OwnershipConflict or StartupRegistrationState.DisabledByUser or StartupRegistrationState.Stale;
        HasStartupError = !result.Succeeded;

        if (!result.Succeeded)
        {
            // Never silently claim registration succeeded.
            _applying = true;
            try
            {
                LaunchAtStartup = _startupService.GetState().State == StartupRegistrationState.Enabled;
            }
            finally
            {
                _applying = false;
            }

            return;
        }

        // Remember prior OS state so Discard/rollback can restore Windows registration if persistence fails.
        _rollbackStartupOsState ??= priorOsEnabled;
        _hasUnresolvedRollback = false;
        QueueUpdate(
            PendingFields.LaunchAtStartup,
            b => b with { StartupOptInConfirmed = value },
            launchAtStartup: value);
    }

    public void RefreshStartupState()
    {
        var result = _startupService.GetState();
        StartupState = result.State;
        StartupStatusMessage = result.Message;
        IsStartupWarning = result.State is StartupRegistrationState.OwnershipConflict or StartupRegistrationState.DisabledByUser or StartupRegistrationState.Stale;
        HasStartupError = !result.Succeeded || result.State is StartupRegistrationState.Stale or StartupRegistrationState.MissingExecutable;

        _applying = true;
        try
        {
            LaunchAtStartup = result.State == StartupRegistrationState.Enabled;
        }
        finally
        {
            _applying = false;
        }
    }

    public void RefreshMonitors()
    {
        var displays = _windowService.GetDisplays();
        _cachedDisplays = displays;
        MonitorOptions.Clear();

        for (var i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            var scale = (int)Math.Round(d.EffectiveDpiScaleX * 100);
            var primarySuffix = d.IsPrimary ? " (Primary)" : string.Empty;
            var label = $"Display {i + 1}{primarySuffix} — {(int)d.Width} × {(int)d.Height} · {scale}%";
            MonitorOptions.Add(new MonitorOptionItem(d.DeviceName, label, d.IsPrimary));
        }

        if (!string.IsNullOrWhiteSpace(PreferredMonitorDeviceName)
            && !DisplaySelectionPolicy.IsPreferredDisplayAvailable(displays, PreferredMonitorDeviceName))
        {
            MonitorOptions.Add(new MonitorOptionItem(
                PreferredMonitorDeviceName,
                "Saved display (disconnected — using Primary)",
                IsPrimary: false,
                IsMissing: true));
        }

        UpdateMissingMonitorFlag();
        RefreshPreviewState();
    }

    [RelayCommand]
    private void ResetPosition()
    {
        CancelDebounce();
        lock (_stateSync)
        {
            _pendingDebouncedOffset = null;
        }

        _applying = true;
        try
        {
            HorizontalPosition = HorizontalNotchPosition.Center;
            HorizontalOffsetDip = 0;
        }
        finally
        {
            _applying = false;
        }

        OnPropertyChanged(nameof(IsLeftPositionSelected));
        OnPropertyChanged(nameof(IsCenterPositionSelected));
        OnPropertyChanged(nameof(IsRightPositionSelected));
        OnPropertyChanged(nameof(CanResetPosition));
        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(PreviewPositionSummary));
        OnPropertyChanged(nameof(PreviewOffsetX));
        QueueUpdate(
            PendingFields.HorizontalPosition | PendingFields.HorizontalOffsetDip,
            b => b with
            {
                HorizontalPosition = HorizontalNotchPosition.Center,
                HorizontalOffsetDip = 0,
            });
    }

    [RelayCommand]
    private void RequestResetBehavior() => IsResetConfirmationVisible = true;

    [RelayCommand]
    private void CancelResetBehavior() => IsResetConfirmationVisible = false;

    [RelayCommand]
    public async Task<bool> ConfirmResetBehaviorAsync()
    {
        IsResetConfirmationVisible = false;
        CancelDebounce();

        // Capture prior owned OS state before removing startup registration.
        var priorOsEnabled = _startupService.GetState().State == StartupRegistrationState.Enabled;
        var startupResult = _startupService.SetEnabled(false);
        StartupState = startupResult.State;
        StartupStatusMessage = startupResult.Succeeded
            ? "Startup registration is off."
            : startupResult.Message;
        IsStartupWarning = startupResult.State is StartupRegistrationState.OwnershipConflict or StartupRegistrationState.DisabledByUser or StartupRegistrationState.Stale;
        HasStartupError = !startupResult.Succeeded;

        if (startupResult.Succeeded)
        {
            _rollbackStartupOsState ??= priorOsEnabled;
        }

        var keepStartup = !startupResult.Succeeded && LaunchAtStartup;

        _applying = true;
        try
        {
            StartHiddenInTray = false;
            HideInFullscreen = false;
            HorizontalPosition = HorizontalNotchPosition.Center;
            HorizontalOffsetDip = 0;
            MonitorMode = DisplaySelectionPolicy.ModePrimary;
            PreferredMonitorDeviceName = null;
            LaunchAtStartup = keepStartup;
        }
        finally
        {
            _applying = false;
        }

        OnPropertyChanged(nameof(IsSpecificMonitorSelected));
        OnPropertyChanged(nameof(IsLeftPositionSelected));
        OnPropertyChanged(nameof(IsCenterPositionSelected));
        OnPropertyChanged(nameof(IsRightPositionSelected));
        OnPropertyChanged(nameof(CanResetPosition));
        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(PreviewPositionSummary));
        OnPropertyChanged(nameof(PreviewOffsetX));
        UpdateMissingMonitorFlag();
        RefreshPreviewState();

        lock (_stateSync)
        {
            _pendingDebouncedOffset = null;
            _pendingBehavior = new BehaviorSettings { StartupOptInConfirmed = keepStartup };
            _pendingMonitorMode = DisplaySelectionPolicy.ModePrimary;
            _pendingPreferredMonitor = null;
            _pendingLaunchAtStartup = keepStartup;
            _dirtyFields = PendingFields.All;
            _hasPending = true;
            _changeSeq++;
        }

        return await TrackWriteAsync(PersistCoreAsync).ConfigureAwait(false);
    }

    public async Task<bool> FlushPendingAsync()
    {
        CancelDebounce();

        int? debouncedOffset;
        Task prior;
        lock (_stateSync)
        {
            debouncedOffset = _pendingDebouncedOffset;
            _pendingDebouncedOffset = null;
            if (debouncedOffset.HasValue)
            {
                _pendingBehavior = BehaviorValidator.Normalize(_pendingBehavior with { HorizontalOffsetDip = debouncedOffset.Value });
                _dirtyFields |= PendingFields.HorizontalOffsetDip;
                _hasPending = true;
                _changeSeq++;
            }

            prior = _activeWrites;
        }

        try
        {
            await prior.ConfigureAwait(false);
        }
        catch
        {
            // Retained pending state retries below.
        }

        bool shouldReconcileRollback;
        lock (_stateSync)
        {
            if (!_hasPending)
            {
                shouldReconcileRollback = _hasUnresolvedRollback;
                if (!shouldReconcileRollback)
                {
                    return true;
                }
            }
            else
            {
                shouldReconcileRollback = false;
            }
        }

        if (shouldReconcileRollback)
        {
            return DiscardPendingChanges().Succeeded;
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

        return await TrackWriteAsync(PersistCoreAsync).ConfigureAwait(false);
    }

    public SettingsReconciliationResult DiscardPendingChanges()
    {
        CancelDebounce();

        bool? osToRestore;
        lock (_stateSync)
        {
            var authoritative = _settingsService.Current;
            _pendingBehavior = authoritative.Behavior;
            _pendingMonitorMode = authoritative.MonitorMode;
            _pendingPreferredMonitor = authoritative.PreferredMonitorDeviceName;
            _pendingLaunchAtStartup = authoritative.LaunchAtStartup;
            _pendingDebouncedOffset = null;
            _dirtyFields = PendingFields.None;
            _hasPending = false;
            _changeSeq++;
            osToRestore = _rollbackStartupOsState;
            _rollbackStartupOsState = null;
        }

        StartupRegistrationResult? rollbackResult = null;
        if (osToRestore.HasValue)
        {
            rollbackResult = _startupService.SetEnabled(osToRestore.Value);
            if (!rollbackResult.Succeeded)
            {
                // Preserve rollback intent and unresolved flag so subsequent close/exit cannot bypass it.
                lock (_stateSync)
                {
                    _rollbackStartupOsState = osToRestore.Value;
                    _hasUnresolvedRollback = true;
                }
            }
            else
            {
                lock (_stateSync)
                {
                    _hasUnresolvedRollback = false;
                }
            }
        }
        else
        {
            lock (_stateSync)
            {
                _hasUnresolvedRollback = false;
            }
        }

        var snapshot = _settingsService.Current;
        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                SaveError = rollbackResult is { Succeeded: false }
                    ? $"Could not restore Windows startup state: {rollbackResult.Message}"
                    : null;
                ApplySnapshot(snapshot);
                RefreshStartupState();
                if (rollbackResult is { Succeeded: false })
                {
                    HasStartupError = true;
                    StartupStatusMessage = rollbackResult.Message;
                }

                OnPropertyChanged(nameof(HasUnresolvedRollback));
                OnPropertyChanged(nameof(HasPendingChanges));
            }
        });

        return rollbackResult is { Succeeded: false }
            ? SettingsReconciliationResult.Fail($"Startup registration: {rollbackResult.Message}")
            : SettingsReconciliationResult.Ok;
    }

    public void AcknowledgeRollbackFailure()
    {
        lock (_stateSync)
        {
            _hasUnresolvedRollback = false;
            _rollbackStartupOsState = null;
        }

        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                SaveError = null;
                OnPropertyChanged(nameof(HasUnresolvedRollback));
                OnPropertyChanged(nameof(HasPendingChanges));
            }
        });
    }

    private void ScheduleDebouncedOffsetPersist(int offsetDip)
    {
        CancellationToken token;
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _pendingDebouncedOffset = offsetDip;
            _changeSeq++;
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

                int? offsetToCommit;
                lock (_stateSync)
                {
                    if (_disposed || token.IsCancellationRequested || !_pendingDebouncedOffset.HasValue)
                    {
                        return;
                    }

                    offsetToCommit = _pendingDebouncedOffset;
                    _pendingDebouncedOffset = null;
                    _pendingBehavior = BehaviorValidator.Normalize(_pendingBehavior with { HorizontalOffsetDip = offsetToCommit.Value });
                    _dirtyFields |= PendingFields.HorizontalOffsetDip;
                    _hasPending = true;
                    _changeSeq++;
                }

                await TrackWriteAsync(PersistCoreAsync).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer slider tick, FlushPendingAsync, DiscardPendingChanges, or Dispose.
            }
        });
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

    private DisplayInfo ResolvePreviewDisplay(IReadOnlyList<DisplayInfo> displays)
    {
        var resolved = DisplaySelectionPolicy.ResolveDisplay(displays, MonitorMode, PreferredMonitorDeviceName);
        return resolved ?? new DisplayInfo("PREVIEW", IsPrimary: true, 1920, 1080, 1.0, 1.0, 0, 0);
    }

    private void RefreshPreviewState()
    {
        var displays = _cachedDisplays;
        var resolved = ResolvePreviewDisplay(displays);

        if (displays.Count > 1)
        {
            double minX = displays.Min(d => d.DipLeft);
            double minY = displays.Min(d => d.DipTop);
            double maxX = displays.Max(d => d.DipLeft + d.DipWidth);
            double maxY = displays.Max(d => d.DipTop + d.DipHeight);
            var spanX = Math.Max(1.0, maxX - minX);
            var spanY = Math.Max(1.0, maxY - minY);
            const double stripW = 240.0;
            const double stripH = 34.0;
            var scale = Math.Min(stripW / spanX, stripH / spanY);
            var offsetX = (stripW - (spanX * scale)) / 2.0;
            var offsetY = (stripH - (spanY * scale)) / 2.0;

            var canUpdateInPlace = PreviewMonitors.Count == displays.Count;
            if (!canUpdateInPlace)
            {
                PreviewMonitors.Clear();
            }

            for (var i = 0; i < displays.Count; i++)
            {
                var d = displays[i];
                var isSelected = string.Equals(d.DeviceName, resolved.DeviceName, StringComparison.OrdinalIgnoreCase);
                var item = new PreviewMonitorItem(
                    d.DeviceName,
                    $"{i + 1}",
                    Math.Round(offsetX + ((d.DipLeft - minX) * scale), 1),
                    Math.Round(offsetY + ((d.DipTop - minY) * scale), 1),
                    Math.Max(16.0, Math.Round((d.DipWidth * scale) - 2.0, 1)),
                    Math.Max(10.0, Math.Round((d.DipHeight * scale) - 2.0, 1)),
                    isSelected,
                    d.IsPrimary);

                if (canUpdateInPlace)
                {
                    if (!Equals(PreviewMonitors[i], item))
                    {
                        PreviewMonitors[i] = item;
                    }
                }
                else
                {
                    PreviewMonitors.Add(item);
                }
            }
        }
        else if (PreviewMonitors.Count > 0)
        {
            PreviewMonitors.Clear();
        }

        OnPropertyChanged(nameof(HasMultipleMonitors));
        OnPropertyChanged(nameof(PreviewDisplaySummary));
        OnPropertyChanged(nameof(PreviewPositionSummary));
        OnPropertyChanged(nameof(PreviewOffsetX));
    }

    private void QueueUpdate(
        PendingFields fields,
        Func<BehaviorSettings, BehaviorSettings> mutateBehavior,
        string? monitorMode = null,
        string? preferredMonitor = "__unchanged__",
        bool? launchAtStartup = null)
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _pendingBehavior = BehaviorValidator.Normalize(mutateBehavior(_pendingBehavior));
            if (monitorMode is not null)
            {
                _pendingMonitorMode = SettingsValidator.NormalizeMonitorMode(monitorMode);
            }

            if (preferredMonitor != "__unchanged__")
            {
                _pendingPreferredMonitor = preferredMonitor;
            }

            if (launchAtStartup.HasValue)
            {
                _pendingLaunchAtStartup = launchAtStartup.Value;
            }

            _dirtyFields |= fields;
            _hasPending = true;
            _changeSeq++;
        }

        _ = TrackWriteAsync(PersistCoreAsync);
    }

    private async Task<bool> PersistCoreAsync()
    {
        BehaviorSettings behavior;
        string monitorMode;
        string? preferredMonitor;
        bool launchAtStartup;
        PendingFields dirty;
        long seq;

        lock (_stateSync)
        {
            if (!_hasPending)
            {
                return true;
            }

            behavior = _pendingBehavior;
            monitorMode = _pendingMonitorMode;
            preferredMonitor = _pendingPreferredMonitor;
            launchAtStartup = _pendingLaunchAtStartup;
            dirty = _dirtyFields;
            seq = _changeSeq;
        }

        try
        {
            var updated = await _settingsService.UpdateAsync(s =>
            {
                var nextBehavior = s.Behavior;
                if (dirty.HasFlag(PendingFields.StartHiddenInTray))
                {
                    nextBehavior = nextBehavior with { StartHiddenInTray = behavior.StartHiddenInTray };
                }

                if (dirty.HasFlag(PendingFields.HideInFullscreen))
                {
                    nextBehavior = nextBehavior with { HideInFullscreen = behavior.HideInFullscreen };
                }

                if (dirty.HasFlag(PendingFields.HorizontalPosition))
                {
                    nextBehavior = nextBehavior with { HorizontalPosition = behavior.HorizontalPosition };
                }

                if (dirty.HasFlag(PendingFields.HorizontalOffsetDip))
                {
                    nextBehavior = nextBehavior with { HorizontalOffsetDip = behavior.HorizontalOffsetDip };
                }

                if (dirty.HasFlag(PendingFields.LaunchAtStartup))
                {
                    nextBehavior = nextBehavior with { StartupOptInConfirmed = behavior.StartupOptInConfirmed };
                }

                return s with
                {
                    Behavior = BehaviorValidator.Normalize(nextBehavior),
                    MonitorMode = dirty.HasFlag(PendingFields.MonitorMode) ? monitorMode : s.MonitorMode,
                    PreferredMonitorDeviceName = dirty.HasFlag(PendingFields.PreferredMonitorDeviceName) ? preferredMonitor : s.PreferredMonitorDeviceName,
                    LaunchAtStartup = dirty.HasFlag(PendingFields.LaunchAtStartup) ? launchAtStartup : s.LaunchAtStartup,
                };
            }).ConfigureAwait(false);

            bool anyRemaining;
            bool mergedExternal = false;
            lock (_stateSync)
            {
                if (_changeSeq == seq)
                {
                    _hasPending = false;
                    _dirtyFields = PendingFields.None;
                    _rollbackStartupOsState = null;
                    mergedExternal = updated.Behavior != behavior
                        || !string.Equals(updated.MonitorMode, monitorMode, StringComparison.Ordinal)
                        || !string.Equals(updated.PreferredMonitorDeviceName, preferredMonitor, StringComparison.Ordinal)
                        || updated.LaunchAtStartup != launchAtStartup;
                    _pendingBehavior = updated.Behavior;
                    _pendingMonitorMode = updated.MonitorMode;
                    _pendingPreferredMonitor = updated.PreferredMonitorDeviceName;
                    _pendingLaunchAtStartup = updated.LaunchAtStartup;
                }

                anyRemaining = _hasPending;
            }

            if (!anyRemaining)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        SaveError = null;
                        if (mergedExternal)
                        {
                            lock (_stateSync)
                            {
                                if (_changeSeq != seq)
                                {
                                    return;
                                }
                            }

                            ApplySnapshot(updated);
                        }
                    }
                });
            }

            return !anyRemaining;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var msg = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save behavior settings. Your changes are retained — retry or discard before closing.";
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = msg;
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
                return Task.FromResult(!_hasPending);
            }

            var prior = _activeWrites;
            var next = RunAfterAsync(prior, operation);
            _activeWrites = next;
            return next;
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
            // Retained pending state retries below.
        }

        return await operation().ConfigureAwait(false);
    }

    private void UpdateMissingMonitorFlag()
    {
        var displays = _cachedDisplays;
        IsPreferredMonitorMissing = IsSpecificMonitorSelected
            && !string.IsNullOrWhiteSpace(PreferredMonitorDeviceName)
            && !DisplaySelectionPolicy.IsPreferredDisplayAvailable(displays, PreferredMonitorDeviceName);
    }

    private void OnSettingsChanged(object? sender, MoxiSettings settings)
    {
        long seqAtQueue;
        long eventSeq;
        lock (_stateSync)
        {
            if (_hasPending || _pendingDebouncedOffset.HasValue)
            {
                return;
            }

            seqAtQueue = _changeSeq;
            eventSeq = ++_settingsEventSeq;
        }

        _uiDispatch(() =>
        {
            lock (_stateSync)
            {
                if (_disposed
                    || _hasPending
                    || _pendingDebouncedOffset.HasValue
                    || _changeSeq != seqAtQueue
                    || _settingsEventSeq != eventSeq)
                {
                    return;
                }

                var normalized = BehaviorValidator.Normalize(settings.Behavior);
                _pendingBehavior = normalized;
                _pendingMonitorMode = SettingsValidator.NormalizeMonitorMode(settings.MonitorMode);
                _pendingPreferredMonitor = settings.PreferredMonitorDeviceName;
                _pendingLaunchAtStartup = settings.LaunchAtStartup;
            }

            ApplySnapshot(settings);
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

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                RefreshMonitors();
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
        var behavior = BehaviorValidator.Normalize(settings.Behavior);
        _applying = true;
        try
        {
            StartHiddenInTray = behavior.StartHiddenInTray;
            HideInFullscreen = behavior.HideInFullscreen;
            HorizontalPosition = behavior.HorizontalPosition;
            HorizontalOffsetDip = behavior.HorizontalOffsetDip;
            MonitorMode = SettingsValidator.NormalizeMonitorMode(settings.MonitorMode);
            PreferredMonitorDeviceName = settings.PreferredMonitorDeviceName;
        }
        finally
        {
            _applying = false;
        }

        OnPropertyChanged(nameof(IsSpecificMonitorSelected));
        OnPropertyChanged(nameof(IsLeftPositionSelected));
        OnPropertyChanged(nameof(IsCenterPositionSelected));
        OnPropertyChanged(nameof(IsRightPositionSelected));
        OnPropertyChanged(nameof(CanResetPosition));
        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(PreviewPositionSummary));
        OnPropertyChanged(nameof(PreviewOffsetX));
        UpdateMissingMonitorFlag();
        RefreshPreviewState();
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
        _windowService.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }

    private static void DefaultUiDispatch(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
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
