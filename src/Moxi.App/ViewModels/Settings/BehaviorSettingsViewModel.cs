using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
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
    private readonly object _stateSync = new();

    private BehaviorSettings _pendingBehavior;
    private string _pendingMonitorMode;
    private string? _pendingPreferredMonitor;
    private bool _pendingLaunchAtStartup;
    private bool _hasPending;
    private long _changeSeq;
    private Task _activeWrites = Task.CompletedTask;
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
        Action<Action>? uiDispatch = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(startupService);
        ArgumentNullException.ThrowIfNull(windowService);

        _settingsService = settingsService;
        _startupService = startupService;
        _windowService = windowService;
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;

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
        RefreshStartupState();
        RefreshMonitors();

        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
        _windowService.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public IReadOnlyList<MonitorModeOption> MonitorModeOptions { get; }

    public IReadOnlyList<HorizontalPositionOption> PositionOptions { get; }

    public ObservableCollection<MonitorOptionItem> MonitorOptions { get; } = [];

    public bool IsSpecificMonitorSelected =>
        string.Equals(MonitorMode, DisplaySelectionPolicy.ModeSpecific, StringComparison.OrdinalIgnoreCase);

    public bool CanEdit => !IsReadOnly;

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool HasRecoveryBanner => !string.IsNullOrEmpty(RecoveryMessage);

    public const double PreviewTrackWidthDip = 264.0;
    public const double PreviewNotchWidthDip = 60.0;

    private bool? _rollbackStartupOsState;
    private bool _hasUnresolvedRollback;

    public string HorizontalOffsetDisplay => HorizontalOffsetDip == 0 ? "0 DIP" : $"{HorizontalOffsetDip:+0;-0;0} DIP";

    /// <summary>
    /// Computes the horizontal preview coordinate using the shared <see cref="DisplaySelectionPolicy.CalculatePlacement"/>
    /// formula mapped linearly onto the synthetic preview track width.
    /// </summary>
    public double PreviewOffsetX
    {
        get
        {
            var syntheticMonitor = new DisplayInfo("PREVIEW", IsPrimary: true, 1920, 1080, 1.0, 1.0, 0, 0);
            const double hostWidth = 440.0;
            var placement = DisplaySelectionPolicy.CalculatePlacement(
                syntheticMonitor,
                hostWidth,
                hostHeightDip: 340.0,
                HorizontalPosition,
                HorizontalOffsetDip);
            var usableHostRange = syntheticMonitor.DipWidth - hostWidth;
            var ratio = usableHostRange > 0 ? Math.Clamp(placement.Left / usableHostRange, 0.0, 1.0) : 0.5;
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
                return _hasPending || _hasUnresolvedRollback || !_activeWrites.IsCompleted;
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
        if (!_applying)
        {
            QueueUpdate(b => b, monitorMode: value);
        }
    }

    partial void OnPreferredMonitorDeviceNameChanged(string? value)
    {
        UpdateMissingMonitorFlag();
        if (!_applying)
        {
            QueueUpdate(b => b, preferredMonitor: value);
        }
    }

    partial void OnStartHiddenInTrayChanged(bool value)
    {
        if (!_applying)
        {
            QueueUpdate(b => b with { StartHiddenInTray = value });
        }
    }

    partial void OnHideInFullscreenChanged(bool value)
    {
        if (!_applying)
        {
            QueueUpdate(b => b with { HideInFullscreen = value });
        }
    }

    partial void OnHorizontalPositionChanged(HorizontalNotchPosition value)
    {
        OnPropertyChanged(nameof(PreviewOffsetX));
        if (!_applying)
        {
            QueueUpdate(b => b with { HorizontalPosition = value });
        }
    }

    partial void OnHorizontalOffsetDipChanged(int value)
    {
        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(PreviewOffsetX));
        if (!_applying)
        {
            var clamped = Math.Clamp(value, BehaviorSettings.MinHorizontalOffsetDip, BehaviorSettings.MaxHorizontalOffsetDip);
            QueueUpdate(b => b with { HorizontalOffsetDip = clamped });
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
            b => b with { StartupOptInConfirmed = value },
            launchAtStartup: value);
    }

    public void RefreshStartupState()
    {
        var result = _startupService.GetState();
        StartupState = result.State;
        StartupStatusMessage = result.Message;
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
    }

    [RelayCommand]
    private void ResetPosition()
    {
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

        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(PreviewOffsetX));
        QueueUpdate(b => b with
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

        // Capture prior owned OS state before removing startup registration.
        var priorOsEnabled = _startupService.GetState().State == StartupRegistrationState.Enabled;
        var startupResult = _startupService.SetEnabled(false);
        StartupState = startupResult.State;
        StartupStatusMessage = startupResult.Succeeded
            ? "Startup registration is off."
            : startupResult.Message;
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
        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(PreviewOffsetX));
        UpdateMissingMonitorFlag();

        lock (_stateSync)
        {
            _pendingBehavior = new BehaviorSettings { StartupOptInConfirmed = keepStartup };
            _pendingMonitorMode = DisplaySelectionPolicy.ModePrimary;
            _pendingPreferredMonitor = null;
            _pendingLaunchAtStartup = keepStartup;
            _hasPending = true;
            _changeSeq++;
        }

        return await TrackWriteAsync(PersistCoreAsync).ConfigureAwait(false);
    }

    public async Task<bool> FlushPendingAsync()
    {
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
        bool? osToRestore;
        lock (_stateSync)
        {
            var authoritative = _settingsService.Current;
            _pendingBehavior = authoritative.Behavior;
            _pendingMonitorMode = authoritative.MonitorMode;
            _pendingPreferredMonitor = authoritative.PreferredMonitorDeviceName;
            _pendingLaunchAtStartup = authoritative.LaunchAtStartup;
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

    private void QueueUpdate(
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
            seq = _changeSeq;
        }

        try
        {
            await _settingsService.UpdateAsync(s => s with
            {
                Behavior = behavior,
                MonitorMode = monitorMode,
                PreferredMonitorDeviceName = preferredMonitor,
                LaunchAtStartup = launchAtStartup,
            }).ConfigureAwait(false);

            bool anyRemaining;
            lock (_stateSync)
            {
                if (_changeSeq == seq)
                {
                    _hasPending = false;
                    _rollbackStartupOsState = null;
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
        var displays = _windowService.GetDisplays();
        IsPreferredMonitorMissing = IsSpecificMonitorSelected
            && !string.IsNullOrWhiteSpace(PreferredMonitorDeviceName)
            && !DisplaySelectionPolicy.IsPreferredDisplayAvailable(displays, PreferredMonitorDeviceName);
    }

    private void OnSettingsChanged(object? sender, MoxiSettings settings)
    {
        lock (_stateSync)
        {
            if (_hasPending)
            {
                return;
            }
        }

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
        OnPropertyChanged(nameof(HorizontalOffsetDisplay));
        OnPropertyChanged(nameof(PreviewOffsetX));
        UpdateMissingMonitorFlag();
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
