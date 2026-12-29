using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;
using Moxi.Core.Shortcuts;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Presentation row for a single configurable global keyboard shortcut.
/// </summary>
public sealed partial class ShortcutItemViewModel : ObservableObject
{
    [ObservableProperty]
    private ShortcutGesture? _gesture;

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isUnavailable;

    public ShortcutItemViewModel(ShortcutAction action, string title, string description, ShortcutGesture? gesture, bool isEnabled)
    {
        Action = action;
        Title = title;
        Description = description;
        _gesture = gesture;
        _isEnabled = isEnabled;
    }

    public ShortcutAction Action { get; }

    public string SearchId => Action switch
    {
        ShortcutAction.ToggleExpand => "shortcuts-toggle",
        ShortcutAction.ToggleVisibility => "shortcuts-visibility",
        ShortcutAction.TogglePin => "shortcuts-pin",
        ShortcutAction.OpenSettings => "shortcuts-settings",
        _ => string.Empty,
    };

    public string Title { get; }

    public string Description { get; }

    public bool HasGesture => Gesture is not null;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsActive => IsEnabled && HasGesture && !IsUnavailable && !IsRecording;

    public bool IsUnassigned => !HasGesture && !IsRecording;

    public string StateLabel => IsRecording
        ? "Recording…"
        : IsUnavailable
            ? "Unavailable"
            : !IsEnabled
                ? "Disabled"
                : HasGesture
                    ? "Active"
                    : "Not assigned";

    public string AccessibleStatus => IsRecording
        ? $"{Title}: Recording shortcut. Press a key combination with Ctrl, Alt, Win, or F1 to F24, or press Escape to cancel."
        : IsUnavailable
            ? $"{Title}: {(Gesture is not null ? Gesture.DisplayText : "Not assigned")}, unavailable. {ErrorMessage}"
            : !IsEnabled
                ? $"{Title}: {(Gesture is not null ? Gesture.DisplayText : "Not assigned")}, disabled."
                : Gesture is not null
                    ? $"{Title}: {Gesture.DisplayText}, active."
                    : $"{Title}: Not assigned.";

    public IReadOnlyList<string> KeyParts => Gesture is not null ? Gesture.KeyParts : [];

    public string StatusDisplay => IsRecording
        ? "Press keys…"
        : !IsEnabled
            ? "Disabled"
            : Gesture is not null
                ? Gesture.DisplayText
                : "Not assigned";

    partial void OnGestureChanged(ShortcutGesture? value)
    {
        OnPropertyChanged(nameof(HasGesture));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsUnassigned));
        OnPropertyChanged(nameof(KeyParts));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(AccessibleStatus));
    }

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(AccessibleStatus));
    }

    partial void OnIsRecordingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsUnassigned));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(AccessibleStatus));
    }

    partial void OnIsUnavailableChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(AccessibleStatus));
    }

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(AccessibleStatus));
    }
}

/// <summary>
/// Manages global keyboard shortcut recording, internal validation, transactional OS registration,
/// conflict feedback, rollback on persistence failure, and independent reset.
/// </summary>
public sealed partial class ShortcutsSettingsViewModel : ObservableObject, IDisposable
{
    private readonly MoxiSettingsService _settingsService;
    private readonly IShortcutRegistrationService? _registrationService;
    private readonly Action<Action> _uiDispatch;
    private readonly object _stateSync = new();

    private ShortcutSettings _currentSettings;
    private ShortcutSettings _pendingSettings;
    private readonly HashSet<ShortcutAction> _dirtyActions = [];
    private bool _resetAllPending;
    private bool _hasPending;
    private bool _hasUnresolvedRollback;
    private long _changeSeq;
    private long _settingsEventSeq;
    private Task _activeWrites = Task.CompletedTask;
    private bool _disposed;

    [ObservableProperty]
    private ShortcutAction? _recordingAction;

    [ObservableProperty]
    private string _recordingModifiersText = string.Empty;

    [ObservableProperty]
    private string? _saveError;

    [ObservableProperty]
    private string? _recoveryMessage;

    [ObservableProperty]
    private bool _isReadOnly;

    [ObservableProperty]
    private bool _isResetConfirmationVisible;

    [ObservableProperty]
    private string? _announcementMessage;

    public event EventHandler<string>? AnnouncementRaised;

    public ShortcutsSettingsViewModel(
        MoxiSettingsService settingsService,
        IShortcutRegistrationService? registrationService = null,
        Action<Action>? uiDispatch = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _registrationService = registrationService;
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;

        _currentSettings = ShortcutValidator.Normalize(_settingsService.Current.Shortcuts);
        _pendingSettings = _currentSettings;

        Items =
        [
            CreateItem(ShortcutAction.ToggleExpand, "Toggle notch", "Expand or collapse the Moxi notch from anywhere."),
            CreateItem(ShortcutAction.ToggleVisibility, "Show or hide Moxi", "Temporarily hide Moxi to the tray or restore it."),
            CreateItem(ShortcutAction.TogglePin, "Toggle pin", "Keep the notch open or return it to auto-collapse."),
            CreateItem(ShortcutAction.OpenSettings, "Open Settings", "Bring the Moxi Settings window to the front."),
        ];

        ApplyLoadState(_settingsService.LoadState);
        SyncRegistrationStatuses();

        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
    }

    public ObservableCollection<ShortcutItemViewModel> Items { get; }

    public bool IsRecording => RecordingAction.HasValue;

    public string RecordingActionTitle => RecordingAction is { } action ? GetItem(action).Title : string.Empty;

    public bool HasRecordingModifiers => !string.IsNullOrEmpty(RecordingModifiersText);

    public bool CanEdit => !IsReadOnly;

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool HasRecoveryBanner => !string.IsNullOrEmpty(RecoveryMessage);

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

    partial void OnRecordingActionChanged(ShortcutAction? value)
    {
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(RecordingActionTitle));
    }

    partial void OnRecordingModifiersTextChanged(string value) => OnPropertyChanged(nameof(HasRecordingModifiers));

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnRecoveryMessageChanged(string? value) => OnPropertyChanged(nameof(HasRecoveryBanner));

    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    [RelayCommand]
    public void BeginRecording(ShortcutAction action)
    {
        if (IsReadOnly)
        {
            return;
        }

        foreach (var item in Items)
        {
            item.IsRecording = item.Action == action;
            if (item.Action == action)
            {
                item.ErrorMessage = null;
            }
        }

        RecordingModifiersText = string.Empty;
        RecordingAction = action;
        RaiseAnnouncement($"Recording shortcut for {GetItem(action).Title}. Press a key combination with Ctrl, Alt, Win, or F1 to F24, or press Escape to cancel.");
    }

    [RelayCommand]
    public void CancelRecording()
    {
        var wasRecording = IsRecording;
        foreach (var item in Items)
        {
            item.IsRecording = false;
        }

        RecordingModifiersText = string.Empty;
        RecordingAction = null;
        if (wasRecording)
        {
            RaiseAnnouncement("Shortcut recording cancelled.");
        }
    }

    public void UpdateRecordingModifiers(ShortcutModifiers modifiers)
    {
        if (!IsRecording)
        {
            return;
        }

        if (modifiers == ShortcutModifiers.None)
        {
            RecordingModifiersText = string.Empty;
            return;
        }

        var parts = new List<string>(4);
        if (modifiers.HasFlag(ShortcutModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(ShortcutModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(ShortcutModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (modifiers.HasFlag(ShortcutModifiers.Win))
        {
            parts.Add("Win");
        }

        RecordingModifiersText = $"{string.Join(" + ", parts)} + …";
    }

    /// <summary>
    /// Validates and transactionally applies a captured shortcut gesture for <paramref name="action"/>.
    /// Rolls back the OS registration if persistence fails.
    /// </summary>
    public async Task<bool> ApplyRecordedGestureAsync(ShortcutAction action, ShortcutGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        CancelRecording();

        var item = GetItem(action);
        if (IsReadOnly)
        {
            item.ErrorMessage = "Settings are in read-only recovery mode.";
            return false;
        }

        var validation = ShortcutValidator.ValidateBinding(action, gesture, _currentSettings);
        if (!validation.IsValid)
        {
            item.ErrorMessage = validation.ErrorMessage;
            RaiseAnnouncement(validation.ErrorMessage ?? "Invalid shortcut.");
            return false;
        }

        var previousBinding = _currentSettings.GetBinding(action);
        var nextBinding = new ShortcutBinding(action, gesture, IsEnabled: true);

        if (_registrationService is not null)
        {
            var status = await InvokeOnDispatcherAsync(() => _registrationService.ApplyBinding(nextBinding)).ConfigureAwait(false);
            if (!status.OperationSucceeded)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        var message = status.ErrorMessage ?? "Could not register this shortcut.";
                        item.ErrorMessage = message;
                        item.IsUnavailable = !status.IsRegistered;
                        RaiseAnnouncement(message);
                    }
                });
                return false;
            }
        }

        var nextSettings = _currentSettings.WithBinding(nextBinding);
        var persisted = await PersistBindingAsync(nextBinding, nextSettings).ConfigureAwait(false);
        if (!persisted)
        {
            // Roll back OS registration on the owning HWND dispatcher thread.
            if (_registrationService is not null)
            {
                var rollback = await InvokeOnDispatcherAsync(() => _registrationService.ApplyBinding(previousBinding)).ConfigureAwait(false);
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        item.ErrorMessage = rollback.OperationSucceeded
                            ? "Could not save shortcut. Previous binding was restored."
                            : "Could not save shortcut and rollback failed. Verify active shortcut.";
                    }
                });
            }
            else
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        item.ErrorMessage = "Could not save shortcut. Previous binding was restored.";
                    }
                });
            }

            return false;
        }

        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                item.ErrorMessage = null;
                item.IsUnavailable = false;
                ApplyLatestSnapshot();
                RaiseAnnouncement($"{item.Title} shortcut set to {gesture.DisplayText}.");
            }
        });
        return true;
    }

    [RelayCommand]
    public async Task<bool> ClearBindingAsync(ShortcutAction action)
    {
        CancelRecording();
        if (IsReadOnly)
        {
            return false;
        }

        var previousBinding = _currentSettings.GetBinding(action);
        var clearedBinding = new ShortcutBinding(action, null, IsEnabled: true);
        if (_registrationService is not null)
        {
            var clearStatus = await InvokeOnDispatcherAsync(() => _registrationService.ApplyBinding(clearedBinding)).ConfigureAwait(false);
            if (!clearStatus.OperationSucceeded)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        GetItem(action).ErrorMessage = clearStatus.ErrorMessage;
                    }
                });
                return false;
            }
        }

        var nextSettings = _currentSettings.WithBinding(clearedBinding);
        var persisted = await PersistBindingAsync(clearedBinding, nextSettings).ConfigureAwait(false);
        if (!persisted)
        {
            if (_registrationService is not null)
            {
                var rollback = await InvokeOnDispatcherAsync(() => _registrationService.ApplyBinding(previousBinding)).ConfigureAwait(false);
                if (!rollback.OperationSucceeded)
                {
                    _uiDispatch(() =>
                    {
                        if (!_disposed)
                        {
                            GetItem(action).ErrorMessage = "Could not save change and restoring the previous shortcut failed.";
                        }
                    });
                }
            }

            return false;
        }

        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                var item = GetItem(action);
                item.ErrorMessage = null;
                item.IsUnavailable = false;
                ApplyLatestSnapshot();
            }
        });
        return true;
    }

    [RelayCommand]
    public async Task<bool> ToggleEnabledAsync(ShortcutAction action)
    {
        CancelRecording();
        if (IsReadOnly)
        {
            return false;
        }

        var previous = _currentSettings.GetBinding(action);
        var toggled = previous with { IsEnabled = !previous.IsEnabled };

        if (_registrationService is not null)
        {
            var status = await InvokeOnDispatcherAsync(() => _registrationService.ApplyBinding(toggled)).ConfigureAwait(false);
            if (toggled.IsAssigned && !status.OperationSucceeded)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        GetItem(action).ErrorMessage = status.ErrorMessage;
                        GetItem(action).IsUnavailable = !status.IsRegistered;
                    }
                });
                return false;
            }
        }

        var nextSettings = _currentSettings.WithBinding(toggled);
        var persisted = await PersistBindingAsync(toggled, nextSettings).ConfigureAwait(false);
        if (!persisted)
        {
            if (_registrationService is not null)
            {
                _ = await InvokeOnDispatcherAsync(() => _registrationService.ApplyBinding(previous)).ConfigureAwait(false);
            }

            return false;
        }

        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                var item = GetItem(action);
                item.ErrorMessage = null;
                item.IsUnavailable = false;
                ApplyLatestSnapshot();
            }
        });
        return true;
    }

    [RelayCommand]
    private void RequestResetShortcuts() => IsResetConfirmationVisible = true;

    [RelayCommand]
    private void CancelResetShortcuts() => IsResetConfirmationVisible = false;

    [RelayCommand]
    public async Task<bool> ConfirmResetShortcutsAsync()
    {
        CancelRecording();
        IsResetConfirmationVisible = false;

        if (IsReadOnly)
        {
            return false;
        }

        var defaults = ShortcutSettings.CreateDefault();
        var previousSettings = _currentSettings;
        IReadOnlyList<ShortcutRegistrationStatus>? statuses = null;
        if (_registrationService is not null)
        {
            statuses = await InvokeOnDispatcherAsync(() => _registrationService.ApplyAll(defaults)).ConfigureAwait(false);
            var failed = statuses.FirstOrDefault(s => !s.OperationSucceeded);
            if (failed is not null)
            {
                // Restore previous working bindings after partial reset failure.
                _ = await InvokeOnDispatcherAsync(() => _registrationService.ApplyAll(previousSettings)).ConfigureAwait(false);
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        foreach (var s in statuses.Where(x => !x.OperationSucceeded))
                        {
                            var item = GetItem(s.Action);
                            item.ErrorMessage = s.ErrorMessage ?? "Default shortcut is unavailable.";
                            item.IsUnavailable = !s.IsRegistered;
                        }
                    }
                });
                return false;
            }
        }

        var persisted = await PersistResetAsync(defaults).ConfigureAwait(false);
        if (!persisted)
        {
            if (_registrationService is not null)
            {
                _ = await InvokeOnDispatcherAsync(() => _registrationService.ApplyAll(previousSettings)).ConfigureAwait(false);
            }

            return false;
        }

        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                ApplySnapshot(defaults);
                foreach (var item in Items)
                {
                    item.ErrorMessage = null;
                    item.IsUnavailable = false;
                }
            }
        });
        return true;
    }

    public async Task<bool> FlushPendingAsync()
    {
        Task prior;
        ShortcutSettings? toRetry = null;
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

        lock (_stateSync)
        {
            if (!_hasPending)
            {
                if (!_hasUnresolvedRollback)
                {
                    return true;
                }

                // Reconcile unresolved shortcut rollback before allowing closure/shutdown.
                return DiscardPendingChanges().Succeeded;
            }

            toRetry = _pendingSettings;
        }

        // Reconcile requested OS registration BEFORE committing pending preferences on retry.
        if (_registrationService is not null && toRetry is not null)
        {
            var retryStatuses = await InvokeOnDispatcherAsync(() => _registrationService.ApplyAll(toRetry)).ConfigureAwait(false);
            if (retryStatuses.Any(s => !s.OperationSucceeded))
            {
                _ = await InvokeOnDispatcherAsync(() => _registrationService.ApplyAll(_currentSettings)).ConfigureAwait(false);
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        foreach (var s in retryStatuses.Where(x => !x.OperationSucceeded))
                        {
                            var item = GetItem(s.Action);
                            item.ErrorMessage = s.ErrorMessage ?? "Could not re-register shortcut during retry.";
                            item.IsUnavailable = !s.IsRegistered;
                        }
                    }
                });
                return false;
            }
        }

        return await TrackWriteAsync(PersistPendingCoreAsync).ConfigureAwait(false);
    }

    public SettingsReconciliationResult DiscardPendingChanges()
    {
        ShortcutSettings authoritative;
        lock (_stateSync)
        {
            authoritative = _currentSettings;
            _pendingSettings = authoritative;
            _dirtyActions.Clear();
            _resetAllPending = false;
            _hasPending = false;
            _changeSeq++;
        }

        IReadOnlyList<ShortcutRegistrationStatus>? statuses = null;
        string? failedSummary = null;

        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                ApplySnapshot(authoritative);
                statuses = _registrationService?.ApplyAll(authoritative);
                if (statuses is not null)
                {
                    var failedActions = new List<string>();
                    foreach (var status in statuses)
                    {
                        var item = GetItem(status.Action);
                        if (status.OperationSucceeded)
                        {
                            item.ErrorMessage = null;
                            item.IsUnavailable = false;
                        }
                        else
                        {
                            failedActions.Add($"{ShortcutValidator.GetActionDisplayName(status.Action)} ({status.ErrorMessage ?? "registration failed"})");
                            item.ErrorMessage = status.ErrorMessage ?? "Could not restore previous shortcut.";
                            item.IsUnavailable = !status.IsRegistered;
                        }
                    }

                    if (failedActions.Count > 0)
                    {
                        lock (_stateSync)
                        {
                            _hasUnresolvedRollback = true;
                        }

                        failedSummary = $"Keyboard shortcuts: {string.Join("; ", failedActions)}";
                        SaveError = "Some previous shortcuts could not be restored with Windows.";
                    }
                    else
                    {
                        lock (_stateSync)
                        {
                            _hasUnresolvedRollback = false;
                        }

                        SaveError = null;
                    }
                }
                else
                {
                    lock (_stateSync)
                    {
                        _hasUnresolvedRollback = false;
                    }

                    SaveError = null;
                    foreach (var item in Items)
                    {
                        item.ErrorMessage = null;
                        item.IsUnavailable = false;
                    }
                }

                OnPropertyChanged(nameof(HasUnresolvedRollback));
                OnPropertyChanged(nameof(HasPendingChanges));
            }
        });

        return failedSummary is not null
            ? SettingsReconciliationResult.Fail(failedSummary)
            : SettingsReconciliationResult.Ok;
    }

    public void AcknowledgeRollbackFailure()
    {
        lock (_stateSync)
        {
            _hasUnresolvedRollback = false;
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

    public void SyncRegistrationStatuses()
    {
        if (_registrationService is null)
        {
            return;
        }

        foreach (var item in Items)
        {
            if (_registrationService.Statuses.TryGetValue(item.Action, out var status))
            {
                item.IsUnavailable = !status.IsRegistered && !string.IsNullOrEmpty(status.ErrorMessage);
                item.ErrorMessage = status.ErrorMessage;
            }
        }
    }

    private Task<bool> PersistBindingAsync(ShortcutBinding binding, ShortcutSettings next)
    {
        lock (_stateSync)
        {
            _pendingSettings = next;
            _dirtyActions.Add(binding.Action);
            _hasPending = true;
            _changeSeq++;
        }

        return TrackWriteAsync(PersistPendingCoreAsync);
    }

    private Task<bool> PersistResetAsync(ShortcutSettings defaults)
    {
        lock (_stateSync)
        {
            _pendingSettings = defaults;
            _dirtyActions.Clear();
            _resetAllPending = true;
            _hasPending = true;
            _changeSeq++;
        }

        return TrackWriteAsync(PersistPendingCoreAsync);
    }

    private async Task<bool> PersistPendingCoreAsync()
    {
        ShortcutSettings snapshot;
        ShortcutAction[] dirtyActions;
        bool resetAll;
        long seq;
        lock (_stateSync)
        {
            if (!_hasPending)
            {
                return true;
            }

            snapshot = _pendingSettings;
            dirtyActions = [.. _dirtyActions];
            resetAll = _resetAllPending;
            seq = _changeSeq;
        }

        try
        {
            var updated = await _settingsService.UpdateAsync(s =>
            {
                var merged = resetAll
                    ? snapshot
                    : dirtyActions.Aggregate(s.Shortcuts, (acc, act) => acc.WithBinding(snapshot.GetBinding(act)));
                return s with { Shortcuts = merged };
            }).ConfigureAwait(false);

            bool mergedExternal;
            lock (_stateSync)
            {
                _currentSettings = updated.Shortcuts;
                _hasUnresolvedRollback = false;
                mergedExternal = updated.Shortcuts != snapshot;
                if (_changeSeq == seq)
                {
                    _hasPending = false;
                    _dirtyActions.Clear();
                    _resetAllPending = false;
                    _pendingSettings = updated.Shortcuts;
                }
            }

            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = null;
                    if (mergedExternal)
                    {
                        ApplyLatestSnapshot();
                    }
                }
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var msg = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save shortcuts. Try again or discard changes.";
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

    private ShortcutItemViewModel CreateItem(ShortcutAction action, string title, string description)
    {
        var binding = _currentSettings.GetBinding(action);
        return new ShortcutItemViewModel(action, title, description, binding.Gesture, binding.IsEnabled);
    }

    private ShortcutItemViewModel GetItem(ShortcutAction action) => Items.First(i => i.Action == action);

    private void ApplyLatestSnapshot()
    {
        ShortcutSettings latest;
        lock (_stateSync)
        {
            latest = _currentSettings;
        }

        ApplySnapshot(latest);
    }

    private void ApplySnapshot(ShortcutSettings settings)
    {
        _currentSettings = ShortcutValidator.Normalize(settings);
        foreach (var item in Items)
        {
            var binding = _currentSettings.GetBinding(item.Action);
            item.Gesture = binding.Gesture;
            item.IsEnabled = binding.IsEnabled;
        }
    }

    private void ApplyLoadState(SettingsLoadState state)
    {
        IsReadOnly = state.IsReadOnly;
        RecoveryMessage = state.Message;
        if (state.IsReadOnly)
        {
            CancelRecording();
        }
    }

    private Task<T> InvokeOnDispatcherAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiDispatch(() =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    private void RaiseAnnouncement(string message)
    {
        AnnouncementMessage = message;
        AnnouncementRaised?.Invoke(this, message);
    }

    private void OnSettingsChanged(object? sender, MoxiSettings settings)
    {
        long seqAtQueue;
        long eventSeq;
        lock (_stateSync)
        {
            if (_hasPending)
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
                    || _changeSeq != seqAtQueue
                    || _settingsEventSeq != eventSeq)
                {
                    return;
                }

                _pendingSettings = ShortcutValidator.Normalize(settings.Shortcuts);
            }

            ApplySnapshot(settings.Shortcuts);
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

        CancelRecording();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _settingsService.LoadStateChanged -= OnLoadStateChanged;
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
