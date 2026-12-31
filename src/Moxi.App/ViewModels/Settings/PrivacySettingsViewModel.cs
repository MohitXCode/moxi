using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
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
    private CancellationTokenSource? _overviewCts;
    private bool _disposed;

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

        var prev = Interlocked.Exchange(ref _overviewCts, new CancellationTokenSource());
        if (prev is not null)
        {
            try
            {
                prev.Cancel();
            }
            finally
            {
                prev.Dispose();
            }
        }

        var cts = _overviewCts;
        if (cts is null)
        {
            return;
        }

        DispatchToUi(() => IsLoadingOverview = true);
        try
        {
            var items = await _dataService.GetDataOverviewAsync(cts.Token).ConfigureAwait(false);
            DispatchToUi(() =>
            {
                if (_disposed || cts.IsCancellationRequested)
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
        finally
        {
            DispatchToUi(() =>
            {
                if (!_disposed)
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
        PendingConfirmationAction = null;
        ConfirmationTitle = string.Empty;
        ConfirmationMessage = string.Empty;
        ConfirmationButtonText = "Confirm";
    }

    [RelayCommand]
    public async Task ConfirmPendingActionAsync()
    {
        var action = PendingConfirmationAction;
        if (string.IsNullOrEmpty(action) || IsBusy || _disposed)
        {
            return;
        }

        CancelPendingConfirmation();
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
    }

    [RelayCommand]
    public async Task RetryPreferencesResetAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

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

    private async Task ExportNotesCoreAsync(bool asJson)
    {
        if (IsBusy || _disposed)
        {
            return;
        }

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
    public async Task SaveDiagnosticReportAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(DiagnosticReportText))
        {
            GenerateDiagnosticReport();
        }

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
