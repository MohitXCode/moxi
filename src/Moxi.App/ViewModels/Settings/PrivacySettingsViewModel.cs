using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.App.Services;
using Moxi.Core.Configuration;
using Moxi.Core.Privacy;
using Moxi.Core.Shortcuts;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// View model for the Settings "Privacy &amp; Data" page.
/// Synchronizes clipboard privacy controls, inspects local data categories on demand,
/// coordinates safe data removal/export, and builds strictly allowlisted diagnostic reports.
/// </summary>
public sealed partial class PrivacySettingsViewModel : ObservableObject, IDisposable
{
    public const string PrivacyPolicyUrl = "https://github.com/MohitXCode/moxi/blob/main/PRIVACY.md";

    private const string ActionClearClipboard = "ClearClipboard";
    private const string ActionDisableClipboard = "DisableClipboard";
    private const string ActionClearShelf = "ClearShelf";
    private const string ActionDeleteNotes = "DeleteNotes";
    private const string ActionResetTimer = "ResetTimer";
    private const string ActionResetPreferences = "ResetPreferences";

    private readonly DataManagementService _dataService;
    private readonly ClipboardViewModel _clipboard;
    private readonly Action<Action>? _uiDispatch;
    private readonly Func<Func<IReadOnlyList<ShortcutRegistrationStatus>>, CancellationToken, Task<IReadOnlyList<ShortcutRegistrationStatus>>>? _uiDispatchAsync;
    private readonly Action? _cancelPendingEdits;
    private readonly SynchronizationContext? _uiContext;
    private readonly object _opSync = new();
    private CancellationTokenSource? _overviewCts;
    private long _overviewRefreshSeq;
    private Task _activeOperation = Task.CompletedTask;
    private ConfirmationSnapshot? _confirmationSnapshot;
    private bool _disposed;

    private sealed record ConfirmationSnapshot(
        bool HasUnsavedNotesDraft,
        int NotesCount,
        long NotesRevision,
        int ClipboardCount,
        long ClipboardRevision,
        int ShelfCount,
        long ShelfRevision,
        bool IsTimerActive);

    [ObservableProperty]
    private bool _isLoadingOverview;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _pendingConfirmationAction;

    [ObservableProperty]
    private string _confirmationTitle = string.Empty;

    [ObservableProperty]
    private string _confirmationMessage = string.Empty;

    [ObservableProperty]
    private string _confirmationButtonText = "Confirm";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasStatusMessage;

    [ObservableProperty]
    private bool _isStatusError;

    [ObservableProperty]
    private string _diagnosticReportText = string.Empty;

    [ObservableProperty]
    private string _diagnosticCopyStatus = string.Empty;

    [ObservableProperty]
    private bool _hasUnresolvedReconciliation;

    [ObservableProperty]
    private string _reconciliationErrorMessage = string.Empty;

    [ObservableProperty]
    private string? _announcementMessage;

    public event EventHandler<string>? AnnouncementRaised;

    public PrivacySettingsViewModel(
        DataManagementService dataService,
        ClipboardViewModel clipboard,
        Action<Action>? uiDispatch = null,
        Action? cancelPendingEdits = null,
        Func<Func<IReadOnlyList<ShortcutRegistrationStatus>>, CancellationToken, Task<IReadOnlyList<ShortcutRegistrationStatus>>>? uiDispatchAsync = null)
    {
        ArgumentNullException.ThrowIfNull(dataService);
        ArgumentNullException.ThrowIfNull(clipboard);

        _dataService = dataService;
        _clipboard = clipboard;
        _uiDispatch = uiDispatch;
        _uiDispatchAsync = uiDispatchAsync;
        _cancelPendingEdits = cancelPendingEdits;
        _uiContext = SynchronizationContext.Current;
        _hasUnresolvedReconciliation = dataService.HasUnresolvedReconciliation;
        _reconciliationErrorMessage = dataService.ReconciliationErrorMessage;

        _clipboard.PropertyChanged += OnClipboardPropertyChanged;
        _clipboard.Entries.CollectionChanged += OnClipboardEntriesChanged;
    }

    public ObservableCollection<DataCategoryInfo> DataCategories { get; } = [];

    public bool HasPendingConfirmation => !string.IsNullOrEmpty(PendingConfirmationAction);

    public bool HasDiagnosticReport => !string.IsNullOrWhiteSpace(DiagnosticReportText);

    public bool HasDiagnosticCopyStatus => !string.IsNullOrWhiteSpace(DiagnosticCopyStatus);

    public bool IsClipboardEnabled => _clipboard.IsEnabled;

    public bool IsClipboardPaused => _clipboard.IsPaused;

    public string ClipboardStatusText => _clipboard.StatusBadgeText;

    public int ClipboardEntryCount => _clipboard.Entries.Count;

    public string ClipboardEntrySummary => ClipboardEntryCount switch
    {
        0 => "No entries in memory",
        1 => "1 entry in memory",
        _ => $"{ClipboardEntryCount} entries in memory",
    };

    public bool CanPauseOrResumeClipboard => _clipboard.IsEnabled;

    public bool CanClearClipboard => _clipboard.Entries.Count > 0;

    public bool IsNotBusy => !IsBusy;

    public bool HasActiveOperation
    {
        get
        {
            lock (_opSync)
            {
                return IsBusy || !_activeOperation.IsCompleted;
            }
        }
    }

    public Task WaitForPendingOperationAsync()
    {
        Task active;
        lock (_opSync)
        {
            active = _activeOperation;
        }

        return active;
    }

    public bool IsNotLoadingOverview => !IsLoadingOverview;

    public string ClipboardPauseButtonText => _clipboard.IsPaused ? "Resume monitoring" : "Pause monitoring";

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotBusy));
    }

    partial void OnIsLoadingOverviewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotLoadingOverview));
    }

    partial void OnPendingConfirmationActionChanged(string? value)
    {
        OnPropertyChanged(nameof(HasPendingConfirmation));
    }

    partial void OnDiagnosticReportTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDiagnosticReport));
    }

    partial void OnDiagnosticCopyStatusChanged(string value)
    {
        OnPropertyChanged(nameof(HasDiagnosticCopyStatus));
    }

    [RelayCommand]
    public async Task RefreshOverviewAsync()
    {
        if (_disposed)
        {
            return;
        }

        var refreshId = Interlocked.Increment(ref _overviewRefreshSeq);
        var nextCts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _overviewCts, nextCts);
        if (prev is not null)
        {
            try
            {
                prev.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed during shutdown.
            }
            finally
            {
                prev.Dispose();
            }
        }

        if (_disposed)
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _overviewCts, null, nextCts), nextCts))
            {
                nextCts.Dispose();
            }

            return;
        }

        CancellationToken token;
        try
        {
            token = nextCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        DispatchToUi(() =>
        {
            if (!_disposed && Volatile.Read(ref _overviewRefreshSeq) == refreshId)
            {
                IsLoadingOverview = true;
            }
        });
        try
        {
            var items = await _dataService.GetDataOverviewAsync(token).ConfigureAwait(false);
            DispatchToUi(() =>
            {
                if (_disposed || Volatile.Read(ref _overviewRefreshSeq) != refreshId)
                {
                    return;
                }

                if (DataCategories.Count == items.Count)
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Equals(DataCategories[i], items[i]))
                        {
                            DataCategories[i] = items[i];
                        }
                    }
                }
                else
                {
                    DataCategories.Clear();
                    foreach (var item in items)
                    {
                        DataCategories.Add(item);
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer refresh or disposal.
        }
        catch (ObjectDisposedException)
        {
            // Superseded by disposal.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            DispatchToUi(() =>
            {
                if (!_disposed && Volatile.Read(ref _overviewRefreshSeq) == refreshId)
                {
                    SetStatus("Could not inspect local storage.", isError: true);
                }
            });
        }
        finally
        {
            DispatchToUi(() =>
            {
                if (!_disposed && Volatile.Read(ref _overviewRefreshSeq) == refreshId)
                {
                    IsLoadingOverview = false;
                }
            });
        }
    }

    [RelayCommand]
    private async Task EnableClipboardAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        _clipboard.EnableCommand.Execute(null);
        NotifyClipboardState();
        SetStatus("Clipboard monitoring enabled for this session (memory-only).", isError: false);
        await RefreshOverviewAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task TogglePauseClipboardAsync()
    {
        if (!_clipboard.IsEnabled || IsBusy || _disposed)
        {
            return;
        }

        _clipboard.TogglePauseCommand.Execute(null);
        NotifyClipboardState();
        SetStatus(
            _clipboard.IsPaused
                ? "Clipboard monitoring paused."
                : "Clipboard monitoring resumed.",
            isError: false);
        await RefreshOverviewAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private void RequestClearClipboardConfirmation()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        SetConfirmation(
            ActionClearClipboard,
            "Clear clipboard history?",
            "Removes all entries (including pinned items) from Moxi's memory. Monitoring stays active and your Windows clipboard is unchanged. This cannot be undone.",
            "Clear history");
    }

    [RelayCommand]
    private void RequestDisableClipboardConfirmation()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        SetConfirmation(
            ActionDisableClipboard,
            "Disable and erase clipboard history?",
            "Stops clipboard monitoring and erases all stored entries (including pinned items) from memory. Your Windows clipboard is unchanged and you can re-enable monitoring later.",
            "Disable & erase");
    }

    [RelayCommand]
    private void RequestClearShelfConfirmation()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        SetConfirmation(
            ActionClearShelf,
            "Clear File Shelf references?",
            "Clears all temporary references from Moxi's File Shelf. Original files and folders on your disk are never modified or deleted. This cannot be undone.",
            "Clear shelf");
    }

    [RelayCommand]
    private void RequestDeleteNotesConfirmation()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        var draftNotice = _dataService.HasUnsavedNotesDraft
            ? " Unsaved or over-limit editor drafts will also be permanently discarded."
            : string.Empty;
        SetConfirmation(
            ActionDeleteNotes,
            "Delete all Quick Notes?",
            $"Permanently deletes all Quick Notes from memory and removes the local encrypted notes store.{draftNotice} Application preferences and Focus Timer data remain preserved. This cannot be undone.",
            "Delete all notes");
    }

    [RelayCommand]
    private void RequestResetTimerConfirmation()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        SetConfirmation(
            ActionResetTimer,
            "Reset Focus Timer data?",
            "Stops any active session, clears daily focus statistics, and deletes the local timer state file. Quick Notes and application preferences remain preserved. This cannot be undone.",
            "Reset timer");
    }

    [RelayCommand]
    private void RequestResetPreferencesConfirmation()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        SetConfirmation(
            ActionResetPreferences,
            "Reset application preferences?",
            "Restores General, Appearance, Widget layout, Behavior, and Shortcut settings to defaults, and removes Windows startup registration if enabled. Your Quick Notes and Focus Timer data are preserved.",
            "Reset preferences");
    }

    [RelayCommand]
    private void CancelPendingConfirmation()
    {
        _confirmationSnapshot = null;
        PendingConfirmationAction = null;
        ConfirmationTitle = string.Empty;
        ConfirmationMessage = string.Empty;
        ConfirmationButtonText = "Confirm";
    }

    [RelayCommand]
    public Task ConfirmPendingActionAsync()
    {
        var action = PendingConfirmationAction;
        var snapshot = _confirmationSnapshot;
        if (string.IsNullOrEmpty(action) || IsBusy || _disposed)
        {
            return Task.CompletedTask;
        }

        if (TryRefreshStaleConfirmation(action, snapshot))
        {
            return Task.CompletedTask;
        }

        CancelPendingConfirmation();
        return TrackOperationAsync(async () =>
        {
            IsBusy = true;
            try
            {
                DataManagementResult result;
                switch (action)
                {
                    case ActionClearClipboard:
                        result = _dataService.ClearClipboardHistory();
                        NotifyClipboardState();
                        break;
                    case ActionDisableClipboard:
                        _clipboard.DisableAndEraseCommand.Execute(null);
                        NotifyClipboardState();
                        result = DataManagementResult.Ok("Clipboard monitoring disabled and all in-memory history erased.");
                        break;
                    case ActionClearShelf:
                        result = _dataService.ClearFileShelf();
                        break;
                    case ActionDeleteNotes:
                        result = await _dataService.DeleteAllNotesAsync().ConfigureAwait(false);
                        break;
                    case ActionResetTimer:
                        result = await _dataService.ResetTimerAsync().ConfigureAwait(false);
                        break;
                    case ActionResetPreferences:
                        result = await _dataService.ResetApplicationPreferencesAsync(
                            _cancelPendingEdits,
                            DispatchShortcutsAsync).ConfigureAwait(false);
                        DispatchToUi(SyncReconciliationState);
                        break;
                    default:
                        return;
                }

                if (!result.IsCancelled)
                {
                    DispatchToUi(() => SetStatus(result.Message, isError: !result.Succeeded));
                }

                await RefreshOverviewAsync().ConfigureAwait(false);
            }
            finally
            {
                DispatchToUi(() => IsBusy = false);
            }
        });
    }

    private bool TryRefreshStaleConfirmation(string action, ConfirmationSnapshot? prior)
    {
        if (prior is null)
        {
            return false;
        }

        switch (action)
        {
            case ActionDeleteNotes:
                var hasDraftNow = _dataService.HasUnsavedNotesDraft;
                var notesCountNow = _dataService.NotesCount;
                var notesRevNow = _dataService.NotesRevision;
                if ((!prior.HasUnsavedNotesDraft && hasDraftNow)
                    || notesCountNow > prior.NotesCount
                    || notesRevNow > prior.NotesRevision)
                {
                    var draftNotice = hasDraftNow
                        ? " Unsaved or over-limit editor drafts will also be permanently discarded."
                        : string.Empty;
                    SetConfirmation(
                        ActionDeleteNotes,
                        "Quick Notes changed — confirm deletion?",
                        $"Quick Notes were created or edited since you opened this confirmation.{draftNotice} Permanently deletes all Quick Notes from memory and local storage. This cannot be undone.",
                        "Delete all notes");
                    return true;
                }
                break;

            case ActionClearClipboard when _clipboard.Entries.Count > prior.ClipboardCount
                || _dataService.ClipboardRevision > prior.ClipboardRevision:
                SetConfirmation(
                    ActionClearClipboard,
                    "Clipboard history updated — confirm clear?",
                    $"New clipboard entries were captured ({_clipboard.Entries.Count} in memory). Removes all entries (including pinned items) from Moxi's memory without changing your Windows clipboard.",
                    "Clear history");
                return true;

            case ActionDisableClipboard when _clipboard.Entries.Count > prior.ClipboardCount
                || _dataService.ClipboardRevision > prior.ClipboardRevision:
                SetConfirmation(
                    ActionDisableClipboard,
                    "Clipboard history updated — confirm disable & erase?",
                    $"New clipboard entries were captured ({_clipboard.Entries.Count} in memory). Stops monitoring and erases all stored entries from memory. Your Windows clipboard is unchanged.",
                    "Disable & erase");
                return true;

            case ActionClearShelf when _dataService.ShelfCount > prior.ShelfCount
                || _dataService.ShelfRevision > prior.ShelfRevision:
                SetConfirmation(
                    ActionClearShelf,
                    "File Shelf updated — confirm clear?",
                    $"File Shelf items were added or replaced since you opened this confirmation ({_dataService.ShelfCount} references). Clears all temporary references from Moxi's File Shelf without modifying or deleting original files.",
                    "Clear shelf");
                return true;

            case ActionResetTimer when !prior.IsTimerActive && _dataService.IsTimerActive:
                SetConfirmation(
                    ActionResetTimer,
                    "Focus Timer is now active — confirm reset?",
                    "A Focus Timer session started since you opened this confirmation. Confirming stops the active session, clears daily focus statistics, and deletes the local timer state file.",
                    "Reset timer");
                return true;
        }

        return false;
    }

    [RelayCommand]
    public Task RetryPreferencesResetAsync()
    {
        if (IsBusy || _disposed)
        {
            return Task.CompletedTask;
        }

        return TrackOperationAsync(async () =>
        {
            IsBusy = true;
            try
            {
                var result = await _dataService.ResetApplicationPreferencesAsync(
                    _cancelPendingEdits,
                    DispatchShortcutsAsync).ConfigureAwait(false);
                DispatchToUi(() =>
                {
                    SyncReconciliationState();
                    if (!result.IsCancelled)
                    {
                        SetStatus(result.Message, isError: !result.Succeeded);
                    }
                });
                await RefreshOverviewAsync().ConfigureAwait(false);
            }
            finally
            {
                DispatchToUi(() => IsBusy = false);
            }
        });
    }

    public async Task<SettingsReconciliationResult> RetryRollbackRestorationAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return SettingsReconciliationResult.Ok;
        }

        var result = await _dataService.RetryRollbackRestorationAsync(DispatchShortcutsAsync, cancellationToken).ConfigureAwait(false);
        DispatchToUi(SyncReconciliationState);
        return result.Succeeded
            ? SettingsReconciliationResult.Ok
            : SettingsReconciliationResult.Fail(result.Message);
    }

    private async Task<IReadOnlyList<ShortcutRegistrationStatus>> DispatchShortcutsAsync(
        Func<IReadOnlyList<ShortcutRegistrationStatus>> work,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_uiDispatchAsync is not null)
        {
            return await _uiDispatchAsync(work, cancellationToken).ConfigureAwait(false);
        }

        if (_uiDispatch is not null)
        {
            var tcs = new TaskCompletionSource<IReadOnlyList<ShortcutRegistrationStatus>>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            _uiDispatch(() =>
            {
                if (cancellationToken.IsCancellationRequested || tcs.Task.IsCompleted)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    tcs.TrySetResult(work());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return await tcs.Task.ConfigureAwait(false);
        }

        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            var tcs = new TaskCompletionSource<IReadOnlyList<ShortcutRegistrationStatus>>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            _uiContext.Post(_ =>
            {
                if (cancellationToken.IsCancellationRequested || tcs.Task.IsCompleted)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    tcs.TrySetResult(work());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }, null);
            return await tcs.Task.ConfigureAwait(false);
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                throw new InvalidOperationException("WPF dispatcher is shutting down.");
            }

            return await dispatcher.InvokeAsync(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return work();
                },
                System.Windows.Threading.DispatcherPriority.Normal,
                cancellationToken).Task.ConfigureAwait(false);
        }

        return work();
    }

    [RelayCommand]
    public void AcknowledgeReconciliationFailure()
    {
        _dataService.AcknowledgeReconciliationFailure();
        SyncReconciliationState();
    }

    private void SyncReconciliationState()
    {
        HasUnresolvedReconciliation = _dataService.HasUnresolvedReconciliation;
        ReconciliationErrorMessage = _dataService.ReconciliationErrorMessage;
    }

    [RelayCommand]
    public async Task ExportNotesMarkdownAsync()
    {
        await ExportNotesCoreAsync(asJson: false).ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task ExportNotesJsonAsync()
    {
        await ExportNotesCoreAsync(asJson: true).ConfigureAwait(false);
    }

    private Task ExportNotesCoreAsync(bool asJson)
    {
        if (IsBusy || _disposed)
        {
            return Task.CompletedTask;
        }

        return TrackOperationAsync(async () =>
        {
            IsBusy = true;
            try
            {
                var result = await _dataService.ExportNotesAsync(asJson).ConfigureAwait(false);
                if (!result.IsCancelled)
                {
                    DispatchToUi(() => SetStatus(result.Message, isError: !result.Succeeded));
                }
            }
            finally
            {
                DispatchToUi(() => IsBusy = false);
            }
        });
    }

    [RelayCommand]
    public void GenerateDiagnosticReport()
    {
        DiagnosticCopyStatus = string.Empty;
        DiagnosticReportText = _dataService.GenerateDiagnosticReport();
        RaiseAnnouncement("Privacy-safe diagnostic report generated.");
    }

    [RelayCommand]
    public void CopyDiagnosticReport()
    {
        if (string.IsNullOrWhiteSpace(DiagnosticReportText))
        {
            GenerateDiagnosticReport();
        }

        var copied = _dataService.CopyDiagnosticReport(DiagnosticReportText);
        DiagnosticCopyStatus = copied
            ? "Copied diagnostic report to clipboard."
            : "Could not copy to clipboard.";
        RaiseAnnouncement(DiagnosticCopyStatus);
    }

    [RelayCommand]
    public Task SaveDiagnosticReportAsync()
    {
        if (IsBusy || _disposed)
        {
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(DiagnosticReportText))
        {
            GenerateDiagnosticReport();
        }

        return TrackOperationAsync(async () =>
        {
            IsBusy = true;
            try
            {
                var result = await _dataService.SaveDiagnosticReportAsync(DiagnosticReportText).ConfigureAwait(false);
                if (!result.IsCancelled)
                {
                    DispatchToUi(() => SetStatus(result.Message, isError: !result.Succeeded));
                }
            }
            finally
            {
                DispatchToUi(() => IsBusy = false);
            }
        });
    }

    private Task TrackOperationAsync(Func<Task> operation)
    {
        Task next;
        lock (_opSync)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            next = RunAfterAsync(_activeOperation, operation);
            _activeOperation = next;
        }

        return next;
    }

    private static async Task RunAfterAsync(Task prior, Func<Task> operation)
    {
        try
        {
            await prior.ConfigureAwait(false);
        }
        catch
        {
            // Prior operation error already surfaced via status banner.
        }

        await operation().ConfigureAwait(false);
    }

    [RelayCommand]
    private static void OpenPrivacyDocumentation()
    {
        try
        {
            Process.Start(new ProcessStartInfo(PrivacyPolicyUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch failures when no browser is registered.
        }
    }

    private void SetConfirmation(string action, string title, string message, string buttonText)
    {
        _confirmationSnapshot = new ConfirmationSnapshot(
            _dataService.HasUnsavedNotesDraft,
            _dataService.NotesCount,
            _dataService.NotesRevision,
            _clipboard.Entries.Count,
            _dataService.ClipboardRevision,
            _dataService.ShelfCount,
            _dataService.ShelfRevision,
            _dataService.IsTimerActive);
        PendingConfirmationAction = action;
        ConfirmationTitle = title;
        ConfirmationMessage = message;
        ConfirmationButtonText = buttonText;
        RaiseAnnouncement($"{title} {message}");
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
        HasStatusMessage = !string.IsNullOrWhiteSpace(message);
        if (HasStatusMessage)
        {
            RaiseAnnouncement(message);
        }
    }

    private void RaiseAnnouncement(string message)
    {
        AnnouncementMessage = message;
        AnnouncementRaised?.Invoke(this, message);
    }

    private void OnClipboardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ClipboardViewModel.IsEnabled)
            or nameof(ClipboardViewModel.IsPaused)
            or nameof(ClipboardViewModel.StatusBadgeText))
        {
            DispatchToUi(NotifyClipboardState);
        }
    }

    private void OnClipboardEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        DispatchToUi(NotifyClipboardState);
    }

    private void NotifyClipboardState()
    {
        OnPropertyChanged(nameof(IsClipboardEnabled));
        OnPropertyChanged(nameof(IsClipboardPaused));
        OnPropertyChanged(nameof(ClipboardStatusText));
        OnPropertyChanged(nameof(ClipboardEntryCount));
        OnPropertyChanged(nameof(ClipboardEntrySummary));
        OnPropertyChanged(nameof(CanPauseOrResumeClipboard));
        OnPropertyChanged(nameof(CanClearClipboard));
        OnPropertyChanged(nameof(ClipboardPauseButtonText));
    }

    private void DispatchToUi(Action action)
    {
        if (_uiDispatch is not null)
        {
            _uiDispatch(action);
        }
        else if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(_ => action(), null);
        }
        else if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingConfirmation();
        Interlocked.Increment(ref _overviewRefreshSeq);
        _clipboard.PropertyChanged -= OnClipboardPropertyChanged;
        _clipboard.Entries.CollectionChanged -= OnClipboardEntriesChanged;

        var cts = Interlocked.Exchange(ref _overviewCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
        }
    }
}
