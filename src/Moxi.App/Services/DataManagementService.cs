using System.Globalization;
using System.IO;
using Moxi.App.ViewModels;
using Moxi.Core.Behavior;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Privacy;
using Moxi.Core.Shortcuts;
using Moxi.Platform.Windows;
using Moxi.Platform.Windows.Privacy;

namespace Moxi.App.Services;

/// <summary>
/// Coordinates local data inspection, safe deletion, Quick Notes export,
/// preference resets, and privacy-safe diagnostic report generation.
/// </summary>
public sealed class DataManagementService
{
    public const string SafeSettingsDisplayPath = @"%LOCALAPPDATA%\Moxi\settings.json";
    public const string SafeNotesDisplayPath = @"%LOCALAPPDATA%\Moxi\notes\notes.dat";
    public const string SafeTimerDisplayPath = @"%LOCALAPPDATA%\Moxi\timer.json";

    private readonly MoxiSettingsService _settingsService;
    private readonly ClipboardViewModel _clipboard;
    private readonly ShelfViewModel _shelf;
    private readonly NotesViewModel _notes;
    private readonly TimerViewModel _timer;
    private readonly IDiagnosticEnvironmentProvider _environmentProvider;
    private readonly IDataFileDialogService _fileDialogService;
    private readonly IClipboardService _clipboardService;
    private readonly IStartupService? _startupService;
    private readonly IShortcutRegistrationService? _shortcutService;
    private readonly string _settingsFilePath;
    private readonly string _notesFilePath;
    private readonly string _timerFilePath;
    private readonly string _storageRoot;
    private MoxiSettings? _pendingRollbackPreviousSettings;
    private bool _pendingRollbackStartupWasEnabled;

    public DataManagementService(
        MoxiSettingsService settingsService,
        ClipboardViewModel clipboard,
        ShelfViewModel shelf,
        NotesViewModel notes,
        TimerViewModel timer,
        IDiagnosticEnvironmentProvider environmentProvider,
        IDataFileDialogService fileDialogService,
        IClipboardService clipboardService,
        IStartupService? startupService = null,
        IShortcutRegistrationService? shortcutService = null,
        string? settingsFilePath = null,
        string? notesFilePath = null,
        string? timerFilePath = null,
        string? storageRoot = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(shelf);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(timer);
        ArgumentNullException.ThrowIfNull(environmentProvider);
        ArgumentNullException.ThrowIfNull(fileDialogService);
        ArgumentNullException.ThrowIfNull(clipboardService);

        _settingsService = settingsService;
        _clipboard = clipboard;
        _shelf = shelf;
        _notes = notes;
        _timer = timer;
        _environmentProvider = environmentProvider;
        _fileDialogService = fileDialogService;
        _clipboardService = clipboardService;
        _startupService = startupService;
        _shortcutService = shortcutService;

        var defaultPaths = string.IsNullOrWhiteSpace(settingsFilePath)
            || string.IsNullOrWhiteSpace(notesFilePath)
            || string.IsNullOrWhiteSpace(timerFilePath)
            || string.IsNullOrWhiteSpace(storageRoot)
            ? new WindowsAppPaths()
            : null;
        _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? defaultPaths!.SettingsFilePath
            : settingsFilePath;
        _notesFilePath = string.IsNullOrWhiteSpace(notesFilePath)
            ? Path.Combine(defaultPaths!.ConfigDirectory, "notes", "notes.dat")
            : notesFilePath;
        _timerFilePath = string.IsNullOrWhiteSpace(timerFilePath)
            ? Path.Combine(defaultPaths!.ConfigDirectory, "timer.json")
            : timerFilePath;
        _storageRoot = string.IsNullOrWhiteSpace(storageRoot)
            ? Path.GetDirectoryName(Path.GetFullPath(_settingsFilePath)) ?? defaultPaths!.ConfigDirectory
            : storageRoot;
    }

    public bool HasUnresolvedReconciliation { get; private set; }

    public string ReconciliationErrorMessage { get; private set; } = string.Empty;

    public bool HasUnsavedNotesDraft => _notes.HasUnsavedChanges || _notes.IsOverCharacterLimit;

    public void AcknowledgeReconciliationFailure()
    {
        _pendingRollbackPreviousSettings = null;
        _pendingRollbackStartupWasEnabled = false;
        HasUnresolvedReconciliation = false;
        ReconciliationErrorMessage = string.Empty;
    }

    public DataManagementResult RetryRollbackRestoration(Action<Action>? runOnUi = null)
    {
        if (!HasUnresolvedReconciliation || _pendingRollbackPreviousSettings is null)
        {
            return DataManagementResult.Ok("No unresolved OS reconciliation remains.");
        }

        var rollbackError = RollbackNativeRegistrations(
            _pendingRollbackPreviousSettings,
            _pendingRollbackStartupWasEnabled,
            runOnUi);
        if (rollbackError is null)
        {
            AcknowledgeReconciliationFailure();
            return DataManagementResult.Ok("Previous OS startup and shortcut registrations restored.");
        }

        HasUnresolvedReconciliation = true;
        ReconciliationErrorMessage = rollbackError;
        return DataManagementResult.Fail(rollbackError);
    }

    public Task<IReadOnlyList<DataCategoryInfo>> GetDataOverviewAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DataCategoryInfo>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var settingsBytes = SafeFileCleanup.TryMeasureOwnedStoreBytes(_settingsFilePath, "settings.json", _storageRoot);
            var notesBytes = SafeFileCleanup.TryMeasureOwnedStoreBytes(_notesFilePath, "notes.dat", _storageRoot);
            var timerBytes = SafeFileCleanup.TryMeasureOwnedStoreBytes(_timerFilePath, "timer.json", _storageRoot);

            var notesCount = _notes.GetNotesSnapshot().Count;
            var clipboardCount = _clipboard.Entries.Count;
            var shelfCount = _shelf.Count;

            var settingsStatus = _settingsService.IsReadOnly
                ? "Read-only recovery"
                : !settingsBytes.HasValue
                    ? "Unavailable"
                    : settingsBytes.Value > 0 ? "Stored locally" : "Using defaults";

            var notesStatus = _notes.IsStorageBlocked
                ? "Storage recovery required"
                : !notesBytes.HasValue
                    ? "Unavailable"
                    : _notes.HasUnsavedChanges
                        ? $"{notesCount} {(notesCount == 1 ? "note" : "notes")} · Unsaved edits"
                        : notesCount == 0
                            ? "No notes saved"
                            : $"{notesCount} {(notesCount == 1 ? "note" : "notes")}";

            var timerStatus = _timer.State switch
            {
                Core.Timer.FocusTimerState.Running => "Active session",
                Core.Timer.FocusTimerState.Paused => "Paused session",
                Core.Timer.FocusTimerState.Completed => "Session completed",
                _ => !timerBytes.HasValue
                    ? "Unavailable"
                    : timerBytes.Value > 0 ? "Stored locally" : "Default state",
            };

            var clipboardStatus = _clipboard.IsEnabled
                ? (_clipboard.IsPaused ? $"Paused · {clipboardCount} in memory" : $"Monitoring · {clipboardCount} in memory")
                : "Disabled";

            var shelfStatus = shelfCount == 0
                ? "Empty (in memory)"
                : $"{shelfCount} of {_shelf.MaxItems} references";

            return
            [
                new DataCategoryInfo(
                    DataCategoryId.Preferences,
                    "Application Preferences",
                    "Theme, notch geometry, widget layout, display positioning, and shortcuts.",
                    DataStorageKind.PersistentFile,
                    SafeSettingsDisplayPath,
                    settingsBytes,
                    null,
                    settingsStatus),
                new DataCategoryInfo(
                    DataCategoryId.Notes,
                    "Quick Notes",
                    "Personal notes encrypted locally using Windows DPAPI for your user account.",
                    DataStorageKind.PersistentFile,
                    SafeNotesDisplayPath,
                    notesBytes,
                    notesCount,
                    notesStatus),
                new DataCategoryInfo(
                    DataCategoryId.Timer,
                    "Focus Timer",
                    "Timer durations, daily session counts, and active session recovery state.",
                    DataStorageKind.PersistentFile,
                    SafeTimerDisplayPath,
                    timerBytes,
                    null,
                    timerStatus),
                new DataCategoryInfo(
                    DataCategoryId.Clipboard,
                    "Clipboard History",
                    "Opt-in session history held in memory only and cleared automatically when Moxi exits.",
                    DataStorageKind.MemoryOnly,
                    "In memory only · Cleared on exit",
                    null,
                    clipboardCount,
                    clipboardStatus),
                new DataCategoryInfo(
                    DataCategoryId.Shelf,
                    "File Shelf References",
                    "Temporary file and folder references held in memory only; original files are never moved or deleted.",
                    DataStorageKind.MemoryOnly,
                    "In memory only · Cleared on exit",
                    null,
                    shelfCount,
                    shelfStatus),
            ];
        }, cancellationToken);
    }

    public DataManagementResult ClearClipboardHistory()
    {
        _clipboard.ConfirmClearCommand.Execute(null);
        return DataManagementResult.Ok("Clipboard history cleared from memory. Your Windows clipboard was not modified.");
    }

    public DataManagementResult ClearFileShelf()
    {
        _shelf.ConfirmClearCommand.Execute(null);
        return DataManagementResult.Ok("File Shelf references cleared. Original files on disk were not modified.");
    }

    public Task<DataManagementResult> DeleteAllNotesAsync(CancellationToken cancellationToken = default)
    {
        return _notes.DeleteAllNotesAsync(
            () => Task.Run<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>(
                () =>
                {
                    var (allOk, primaryDeleted, failed) = SafeFileCleanup.DeleteOwnedStoreFiles(_notesFilePath, "notes.dat", _storageRoot);
                    return (allOk, primaryDeleted, failed);
                },
                cancellationToken),
            cancellationToken);
    }

    public Task<DataManagementResult> ResetTimerAsync(CancellationToken cancellationToken = default)
    {
        return _timer.ResetAllStateAsync(
            () => Task.Run<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>(
                () =>
                {
                    var (allOk, primaryDeleted, failed) = SafeFileCleanup.DeleteOwnedStoreFiles(_timerFilePath, "timer.json", _storageRoot);
                    return (allOk, primaryDeleted, failed);
                },
                cancellationToken),
            cancellationToken);
    }

    public async Task<DataManagementResult> ResetApplicationPreferencesAsync(
        Action? cancelPendingEdits = null,
        Action<Action>? runOnUi = null,
        CancellationToken cancellationToken = default)
    {
        if (_settingsService.IsReadOnly)
        {
            return DataManagementResult.Fail(
                "Settings storage is in read-only recovery mode. Resolve the settings file issue before resetting preferences.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Cancel debounced slider/pending edits first so a delayed save cannot overwrite reset defaults.
        cancelPendingEdits?.Invoke();

        var previous = _settingsService.Current;
        var priorStartup = _startupService?.GetState();
        if (priorStartup?.State == StartupRegistrationState.OwnershipConflict)
        {
            return DataManagementResult.Fail(
                "Windows startup registration is owned by another path. Resolve it in Behavior settings before resetting preferences.");
        }

        var startupWasEnabled = priorStartup?.State == StartupRegistrationState.Enabled;
        if (_startupService is not null && startupWasEnabled)
        {
            var startupResult = _startupService.SetEnabled(false);
            if (!startupResult.Succeeded)
            {
                return DataManagementResult.Fail(
                    "Could not remove Windows startup registration. Application preferences were not changed.");
            }
        }

        var defaultShortcuts = ShortcutSettings.CreateDefault();
        if (_shortcutService is not null)
        {
            IReadOnlyList<ShortcutRegistrationStatus> statuses = [];
            InvokeOnUi(runOnUi, () => statuses = _shortcutService.ApplyAll(defaultShortcuts));
            var failed = statuses.FirstOrDefault(s => !s.OperationSucceeded);
            if (failed is not null)
            {
                var rollbackError = RollbackNativeRegistrations(previous, startupWasEnabled, runOnUi);
                if (rollbackError is not null)
                {
                    _pendingRollbackPreviousSettings = previous;
                    _pendingRollbackStartupWasEnabled = startupWasEnabled;
                    HasUnresolvedReconciliation = true;
                    ReconciliationErrorMessage = rollbackError;
                    return DataManagementResult.Fail(rollbackError);
                }

                return DataManagementResult.Fail(
                    failed.ErrorMessage ?? "Could not restore default global keyboard shortcuts. Previous settings were preserved.");
            }
        }

        try
        {
            await _settingsService.UpdateAsync(_ => new MoxiSettings(), cancellationToken).ConfigureAwait(false);
            AcknowledgeReconciliationFailure();
            return DataManagementResult.Ok(
                "Application preferences restored to defaults. Quick Notes and Focus Timer data were preserved.");
        }
        catch (OperationCanceledException)
        {
            var rollbackError = RollbackNativeRegistrations(previous, startupWasEnabled, runOnUi);
            if (rollbackError is not null)
            {
                _pendingRollbackPreviousSettings = previous;
                _pendingRollbackStartupWasEnabled = startupWasEnabled;
                HasUnresolvedReconciliation = true;
                ReconciliationErrorMessage = rollbackError;
                return DataManagementResult.Fail(rollbackError);
            }

            return DataManagementResult.Cancelled("Preferences reset was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollbackError = RollbackNativeRegistrations(previous, startupWasEnabled, runOnUi);
            if (rollbackError is not null)
            {
                _pendingRollbackPreviousSettings = previous;
                _pendingRollbackStartupWasEnabled = startupWasEnabled;
                HasUnresolvedReconciliation = true;
                ReconciliationErrorMessage = rollbackError;
                return DataManagementResult.Fail(rollbackError);
            }

            return DataManagementResult.Fail("Could not save default preferences. Previous settings and OS registrations were restored.");
        }
    }

    public async Task<DataManagementResult> ExportNotesAsync(bool asJson, CancellationToken cancellationToken = default)
    {
        if (_notes.IsStorageBlocked)
        {
            return DataManagementResult.Fail("Quick Notes storage is blocked due to a load error and cannot be exported.");
        }

        if (_notes.IsLoading)
        {
            return DataManagementResult.Fail("Quick Notes are still loading. Wait for loading to complete before exporting.");
        }

        if (_notes.IsOverCharacterLimit)
        {
            return DataManagementResult.Fail("Your current note exceeds the character limit. Trim the draft before exporting.");
        }

        if (_notes.HasUnsavedChanges)
        {
            var flushed = await _notes.FlushPendingSaveAsync(cancellationToken).ConfigureAwait(false);
            if (!flushed || _notes.HasUnsavedChanges || _notes.IsOverCharacterLimit)
            {
                return DataManagementResult.Fail(
                    "Save or resolve your current unsaved note edits before exporting so no text is omitted.");
            }
        }

        var notes = _notes.GetNotesSnapshot();
        var stamp = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var defaultFileName = asJson ? $"moxi-notes-{stamp}.json" : $"moxi-notes-{stamp}.md";
        var filter = asJson
            ? "JSON files (*.json)|*.json|All files (*.*)|*.*"
            : "Markdown files (*.md)|*.md|Text files (*.txt)|*.txt|All files (*.*)|*.*";

        var targetPath = await _fileDialogService.PromptSaveFileAsync(
            defaultFileName,
            filter,
            asJson ? "Export Quick Notes (JSON)" : "Export Quick Notes (Markdown)")
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return DataManagementResult.Cancelled("Quick Notes export was cancelled.");
        }

        if (IsProtectedInternalStorePath(targetPath))
        {
            return DataManagementResult.Fail("Choose a destination outside Moxi's internal configuration directory.");
        }

        try
        {
            var nowUtc = DateTimeOffset.UtcNow;
            var content = asJson
                ? NotesExporter.ToJson(notes, nowUtc)
                : NotesExporter.ToMarkdown(notes, nowUtc);

            await _fileDialogService.WriteUtf8AtomicAsync(targetPath, content, cancellationToken).ConfigureAwait(false);
            return DataManagementResult.Ok(
                $"Exported {notes.Count} {(notes.Count == 1 ? "note" : "notes")} as {(asJson ? "JSON" : "Markdown")}.");
        }
        catch (OperationCanceledException)
        {
            return DataManagementResult.Cancelled("Quick Notes export was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return DataManagementResult.Fail("Could not export Quick Notes to the selected destination.");
        }
    }

    public string GenerateDiagnosticReport()
    {
        var settings = _settingsService.Current;
        var loadState = _settingsService.LoadState;
        var metrics = _environmentProvider.GetProcessMetrics();

        var activeShortcutCount = _shortcutService is null
            ? 0
            : _shortcutService.Statuses.Values.Count(s => s.IsRegistered);
        var failedShortcutCount = _shortcutService is null
            ? 0
            : _shortcutService.Statuses.Values.Count(s => !s.OperationSucceeded);

        var clipboardStatus = _clipboard.IsEnabled
            ? (_clipboard.IsPaused ? "Paused" : "Enabled")
            : "Disabled";

        var startupState = _startupService is not null
            ? _startupService.GetState().State.ToString()
            : (settings.Behavior.StartupOptInConfirmed ? "OptInConfigured" : "Disabled");

        var settingsStoreStatus = loadState.IsReadOnly ? "ReadOnlyRecovery" : "Healthy";
        var notesStoreStatus = _notes.IsStorageBlocked ? "BlockedOrCorrupted" : "Healthy";
        var timerStoreStatus = _timer.HasError ? "Error" : "Healthy";

        var input = new DiagnosticReportInput(
            AppVersion: _environmentProvider.AppVersion,
            BuildConfiguration: _environmentProvider.BuildConfiguration,
            WindowsVersion: _environmentProvider.WindowsVersion,
            OsArchitecture: _environmentProvider.OsArchitecture,
            ProcessArchitecture: _environmentProvider.ProcessArchitecture,
            DotNetVersion: _environmentProvider.DotNetVersion,
            ThemeMode: settings.Theme,
            MonitorMode: settings.MonitorMode,
            ClipboardMonitoringStatus: clipboardStatus,
            StartupState: startupState,
            FullscreenDetectionEnabled: settings.Behavior.HideInFullscreen,
            SettingsStoreStatus: settingsStoreStatus,
            NotesStoreStatus: notesStoreStatus,
            TimerStoreStatus: timerStoreStatus,
            AssignedShortcutCount: activeShortcutCount,
            UnavailableShortcutCount: failedShortcutCount,
            WorkingSetMb: metrics.WorkingSetMb,
            PrivateMemoryMb: metrics.PrivateMemoryMb,
            HandleCount: metrics.HandleCount,
            ThreadCount: metrics.ThreadCount,
            GeneratedAtUtc: DateTimeOffset.UtcNow);

        return DiagnosticReportBuilder.Build(input);
    }

    public bool CopyDiagnosticReport(string report)
    {
        return !string.IsNullOrEmpty(report) && _clipboardService.TrySetText(report);
    }

    public async Task<DataManagementResult> SaveDiagnosticReportAsync(
        string report,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(report))
        {
            return DataManagementResult.Fail("Generate a diagnostic report before saving.");
        }

        var targetPath = await _fileDialogService.PromptSaveFileAsync(
            $"moxi-diagnostics-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.txt",
            "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            "Save Diagnostic Report")
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return DataManagementResult.Cancelled("Diagnostic report save was cancelled.");
        }

        if (IsProtectedInternalStorePath(targetPath))
        {
            return DataManagementResult.Fail("Choose a destination outside Moxi's internal configuration directory.");
        }

        try
        {
            await _fileDialogService.WriteUtf8AtomicAsync(targetPath, report, cancellationToken).ConfigureAwait(false);
            return DataManagementResult.Ok("Saved privacy-safe diagnostic report.");
        }
        catch (OperationCanceledException)
        {
            return DataManagementResult.Cancelled("Diagnostic report save was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return DataManagementResult.Fail("Could not save diagnostic report to the selected destination.");
        }
    }

    private bool IsProtectedInternalStorePath(string destinationPath)
    {
        try
        {
            var fullDest = Path.GetFullPath(destinationPath);
            var rootNorm = Path.GetFullPath(_storageRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(fullDest, Path.GetFullPath(_settingsFilePath), StringComparison.OrdinalIgnoreCase)
                || string.Equals(fullDest, Path.GetFullPath(_notesFilePath), StringComparison.OrdinalIgnoreCase)
                || string.Equals(fullDest, Path.GetFullPath(_timerFilePath), StringComparison.OrdinalIgnoreCase)
                || fullDest.StartsWith(rootNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }

    private string? RollbackNativeRegistrations(
        MoxiSettings previous,
        bool startupWasEnabled,
        Action<Action>? runOnUi)
    {
        var errors = new List<string>();

        if (_shortcutService is not null)
        {
            IReadOnlyList<ShortcutRegistrationStatus> rollbackStatuses = [];
            InvokeOnUi(runOnUi, () => rollbackStatuses = _shortcutService.ApplyAll(previous.Shortcuts));
            if (rollbackStatuses.Any(s => !s.OperationSucceeded))
            {
                errors.Add("Previous global keyboard shortcuts could not be restored.");
            }
        }

        if (_startupService is not null && startupWasEnabled)
        {
            var startupRollback = _startupService.SetEnabled(true);
            if (!startupRollback.Succeeded)
            {
                errors.Add("Previous Windows startup registration could not be restored.");
            }
        }

        return errors.Count == 0
            ? null
            : $"Preferences reset failed and OS rollback did not complete: {string.Join(" ", errors)}";
    }

    private static void InvokeOnUi(Action<Action>? runOnUi, Action action)
    {
        if (runOnUi is not null)
        {
            runOnUi(action);
        }
        else
        {
            action();
        }
    }
}
