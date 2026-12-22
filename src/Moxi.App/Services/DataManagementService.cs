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
        string? timerFilePath = null)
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
    }

    public Task<IReadOnlyList<DataCategoryInfo>> GetDataOverviewAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DataCategoryInfo>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var settingsBytes = SafeFileCleanup.TryMeasureOwnedStoreBytes(_settingsFilePath, "settings.json");
            var notesBytes = SafeFileCleanup.TryMeasureOwnedStoreBytes(_notesFilePath, "notes.dat");
            var timerBytes = SafeFileCleanup.TryMeasureOwnedStoreBytes(_timerFilePath, "timer.json");

            var notesCount = _notes.GetNotesSnapshot().Count;
            var clipboardCount = _clipboard.Entries.Count;
            var shelfCount = _shelf.Count;

            var settingsStatus = _settingsService.IsReadOnly
                ? "Read-only recovery"
                : settingsBytes.HasValue ? "Stored locally" : "Using defaults";

            var notesStatus = _notes.IsStorageBlocked
                ? "Storage recovery required"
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
                _ => timerBytes.HasValue ? "Stored locally" : "Default state",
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
                    _settingsFilePath,
                    settingsBytes,
                    null,
                    settingsStatus),
                new DataCategoryInfo(
                    DataCategoryId.Notes,
                    "Quick Notes",
                    "Personal notes encrypted locally using Windows DPAPI for your user account.",
                    DataStorageKind.PersistentFile,
                    _notesFilePath,
                    notesBytes,
                    notesCount,
                    notesStatus),
                new DataCategoryInfo(
                    DataCategoryId.Timer,
                    "Focus Timer",
                    "Timer durations, daily session counts, and active session recovery state.",
                    DataStorageKind.PersistentFile,
                    _timerFilePath,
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
            () => Task.Run<(bool Ok, IReadOnlyList<string> Failed)>(
                () => SafeFileCleanup.DeleteOwnedStoreFiles(_notesFilePath, "notes.dat"),
                cancellationToken),
            cancellationToken);
    }

    public Task<DataManagementResult> ResetTimerAsync(CancellationToken cancellationToken = default)
    {
        return _timer.ResetAllStateAsync(
            () => Task.Run<(bool Ok, IReadOnlyList<string> Failed)>(
                () => SafeFileCleanup.DeleteOwnedStoreFiles(_timerFilePath, "timer.json"),
                cancellationToken),
            cancellationToken);
    }

    public async Task<DataManagementResult> ResetApplicationPreferencesAsync(CancellationToken cancellationToken = default)
    {
        if (_settingsService.IsReadOnly)
        {
            return DataManagementResult.Fail(
                "Settings storage is in read-only recovery mode. Resolve the settings file issue before resetting preferences.");
        }

        var previous = _settingsService.Current;
        var startupWasEnabled = previous.Behavior.StartupOptInConfirmed || previous.LaunchAtStartup;

        if (_startupService is not null && startupWasEnabled)
        {
            var startupResult = _startupService.SetEnabled(false);
            if (!startupResult.Succeeded)
            {
                return DataManagementResult.Fail($"Could not disable Windows startup registration: {startupResult.Message}");
            }
        }

        var defaultShortcuts = ShortcutSettings.CreateDefault();
        if (_shortcutService is not null)
        {
            var statuses = _shortcutService.ApplyAll(defaultShortcuts);
            var failed = statuses.FirstOrDefault(s => !s.OperationSucceeded);
            if (failed is not null)
            {
                _ = _shortcutService.ApplyAll(previous.Shortcuts);
                if (_startupService is not null && startupWasEnabled)
                {
                    _ = _startupService.SetEnabled(true);
                }

                return DataManagementResult.Fail(
                    failed.ErrorMessage ?? "Could not restore default global keyboard shortcuts.");
            }
        }

        try
        {
            await _settingsService.UpdateAsync(_ => new MoxiSettings(), cancellationToken).ConfigureAwait(false);
            return DataManagementResult.Ok(
                "Application preferences restored to defaults. Quick Notes and Focus Timer data were preserved.");
        }
        catch (OperationCanceledException)
        {
            RollbackNativeRegistrations(previous, startupWasEnabled);
            return DataManagementResult.Cancelled("Preferences reset was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            RollbackNativeRegistrations(previous, startupWasEnabled);
            return DataManagementResult.Fail($"Could not save default preferences: {ex.Message}");
        }
    }

    public async Task<DataManagementResult> ExportNotesAsync(bool asJson, CancellationToken cancellationToken = default)
    {
        if (_notes.IsStorageBlocked)
        {
            return DataManagementResult.Fail("Quick Notes storage is blocked due to a load error and cannot be exported.");
        }

        if (_notes.HasUnsavedChanges)
        {
            var flushed = await _notes.FlushPendingSaveAsync(cancellationToken).ConfigureAwait(false);
            if (!flushed || _notes.HasUnsavedChanges || _notes.IsOverCharacterLimit)
            {
                return DataManagementResult.Fail(
                    "Resolve or save your current unsaved note edits before exporting so no text is omitted.");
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

        try
        {
            var nowUtc = DateTimeOffset.UtcNow;
            var content = asJson
                ? NotesExporter.ToJson(notes, nowUtc)
                : NotesExporter.ToMarkdown(notes, nowUtc);

            await _fileDialogService.WriteUtf8AtomicAsync(targetPath, content, cancellationToken).ConfigureAwait(false);
            return DataManagementResult.Ok(
                $"Exported {notes.Count} {(notes.Count == 1 ? "note" : "notes")} to {Path.GetFileName(targetPath)}.");
        }
        catch (OperationCanceledException)
        {
            return DataManagementResult.Cancelled("Quick Notes export was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return DataManagementResult.Fail($"Could not export Quick Notes: {ex.Message}");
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

        try
        {
            await _fileDialogService.WriteUtf8AtomicAsync(targetPath, report, cancellationToken).ConfigureAwait(false);
            return DataManagementResult.Ok($"Saved diagnostic report to {Path.GetFileName(targetPath)}.");
        }
        catch (OperationCanceledException)
        {
            return DataManagementResult.Cancelled("Diagnostic report save was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return DataManagementResult.Fail($"Could not save diagnostic report: {ex.Message}");
        }
    }

    private void RollbackNativeRegistrations(MoxiSettings previous, bool startupWasEnabled)
    {
        if (_shortcutService is not null)
        {
            _ = _shortcutService.ApplyAll(previous.Shortcuts);
        }

        if (_startupService is not null && startupWasEnabled)
        {
            _ = _startupService.SetEnabled(true);
        }
    }
}
