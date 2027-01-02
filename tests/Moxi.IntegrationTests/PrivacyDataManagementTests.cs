using System.IO;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Behavior;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Notes;
using Moxi.Core.Shelf;
using Moxi.Core.Shortcuts;
using Moxi.Core.Timer;
using Moxi.Platform.Windows.Notes;
using Moxi.Platform.Windows.Privacy;
using Moxi.Platform.Windows.Timer;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class PrivacyDataManagementTests
{
    private sealed class FakeClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;

        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public string? LastWrittenText { get; private set; }

        public bool StartMonitoring()
        {
            IsMonitoring = true;
            return true;
        }

        public void StopMonitoring()
        {
            IsMonitoring = false;
            IsPaused = false;
        }

        public void SetPaused(bool paused) => IsPaused = paused;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }

        public bool TrySetText(string text)
        {
            LastWrittenText = text;
            return true;
        }

        public void SimulateCapture(string text)
        {
            TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, false, true));
        }

        public void Dispose() => StopMonitoring();
    }

    private sealed class FakeShellFileService : IShellFileService
    {
        public ShellPathMetadata? InspectPath(string path) =>
            File.Exists(path)
                ? new ShellPathMetadata(path, Path.GetFileName(path), ".txt", false, new FileInfo(path).Length, ShelfItemStatus.Available)
                : null;

        public bool RevealInExplorer(string fullPath) => true;
    }

    private sealed class FakeDiagnosticEnvProvider : IDiagnosticEnvironmentProvider
    {
        public string AppVersion => "0.1.0-test";
        public string BuildConfiguration => "Release";
        public string WindowsVersion => "Windows 11";
        public string OsArchitecture => "X64";
        public string ProcessArchitecture => "X64";
        public string DotNetVersion => ".NET 10.0";
        public (double WorkingSetMb, double PrivateMemoryMb, int HandleCount, int ThreadCount) GetProcessMetrics() =>
            (42.0, 28.5, 500, 12);
    }

    private sealed class FakeFileDialogService : IDataFileDialogService
    {
        public string? NextPath { get; set; }

        public Task<string?> PromptSaveFileAsync(string defaultFileName, string filter, string title) =>
            Task.FromResult(NextPath);

        public Task WriteUtf8AtomicAsync(string destinationPath, string content, CancellationToken cancellationToken = default) =>
            new WindowsFileDialogService().WriteUtf8AtomicAsync(destinationPath, content, cancellationToken);
    }

    private sealed class FakeStartupService : IStartupService
    {
        public bool Enabled { get; set; }
        public StartupRegistrationState OverrideState { get; set; }
        public bool HasOverrideState { get; set; }
        public bool FailSetEnabled { get; set; }
        public bool FailDisableOnly { get; set; }
        public bool FailEnableOnly { get; set; }

        public StartupRegistrationResult GetState()
        {
            if (HasOverrideState)
            {
                return new StartupRegistrationResult(true, OverrideState, "Override");
            }

            return new StartupRegistrationResult(true, Enabled ? StartupRegistrationState.Enabled : StartupRegistrationState.Disabled, "OK");
        }

        public StartupRegistrationResult SetEnabled(bool enabled)
        {
            if (FailSetEnabled || (!enabled && FailDisableOnly) || (enabled && FailEnableOnly))
            {
                return new StartupRegistrationResult(false, StartupRegistrationState.Unavailable, "Simulated registry failure");
            }

            Enabled = enabled;
            HasOverrideState = false;
            return GetState();
        }
    }

    private sealed class FakeShortcutService : IShortcutRegistrationService
    {
        private readonly Dictionary<ShortcutAction, ShortcutRegistrationStatus> _statuses = new();
        public event EventHandler<ShortcutAction>? ShortcutPressed
        {
            add { }
            remove { }
        }

        public bool FailNextApply { get; set; }
        public ShortcutSettings? LastApplied { get; private set; }
        public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses => _statuses;

        public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding)
        {
            var status = new ShortcutRegistrationStatus(binding.Action, !FailNextApply, !FailNextApply, binding.Gesture, binding.Gesture);
            _statuses[binding.Action] = status;
            return status;
        }

        public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings)
        {
            if (FailNextApply)
            {
                return [new ShortcutRegistrationStatus(ShortcutAction.ToggleExpand, false, false, ErrorMessage: "Simulated conflict")];
            }

            LastApplied = settings;
            foreach (var binding in settings.Bindings)
            {
                _statuses[binding.Action] = new ShortcutRegistrationStatus(
                    binding.Action, true, binding.IsEnabled && binding.Gesture is not null, binding.Gesture, binding.Gesture);
            }

            return _statuses.Values.ToArray();
        }

        public string GetDisplayGesture(ShortcutAction action) => "Ctrl+Alt+Space";
        public void Dispose() { }
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        public MoxiSettings Stored { get; set; } = new();
        public bool ThrowOnSave { get; set; }

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Stored);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (ThrowOnSave)
            {
                throw new IOException("Simulated disk write error");
            }

            Stored = settings;
            return Task.CompletedTask;
        }
    }

    private static (
        string RootDir,
        MoxiSettingsService SettingsService,
        ClipboardViewModel Clipboard,
        ShelfViewModel Shelf,
        NotesViewModel Notes,
        TimerViewModel Timer,
        FakeClipboardService ClipboardSvc,
        FakeFileDialogService DialogSvc,
        FakeStartupService StartupSvc,
        FakeShortcutService ShortcutSvc,
        InMemorySettingsStore SettingsStore,
        DataManagementService DataSvc,
        PrivacySettingsViewModel PrivacyVm)
        CreateHarness(bool readOnlySettings = false)
    {
        var root = Path.Combine(Path.GetTempPath(), $"moxi-10e-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        var settingsPath = Path.Combine(root, "settings.json");
        var notesPath = Path.Combine(root, "notes", "notes.dat");
        var timerPath = Path.Combine(root, "timer.json");

        ISettingsStore store = readOnlySettings
            ? new JsonSettingsStore(settingsPath)
            : new InMemorySettingsStore();

        if (readOnlySettings)
        {
            File.WriteAllText(settingsPath, "{ \"schemaVersion\": 999 }");
        }

        var settingsService = new MoxiSettingsService(store);
        var clipboardSvc = new FakeClipboardService();
        var clipboardVm = new ClipboardViewModel(clipboardSvc, new ClipboardHistory());
        var shelfVm = new ShelfViewModel(new FileShelf(), new FakeShellFileService());
        var noteStore = new WindowsNoteStore(notesPath);
        var notesVm = new NotesViewModel(new NoteBook(), noteStore, autosaveDebounceMs: 40);
        var timerStore = new WindowsFocusTimerStore(timerPath);
        var timerVm = new TimerViewModel(new FocusTimerEngine(), timerStore);
        var envProvider = new FakeDiagnosticEnvProvider();
        var dialogSvc = new FakeFileDialogService();
        var startupSvc = new FakeStartupService();
        var shortcutSvc = new FakeShortcutService();

        var dataSvc = new DataManagementService(
            settingsService,
            clipboardVm,
            shelfVm,
            notesVm,
            timerVm,
            envProvider,
            dialogSvc,
            clipboardSvc,
            startupSvc,
            shortcutSvc,
            settingsPath,
            notesPath,
            timerPath);

        var privacyVm = new PrivacySettingsViewModel(dataSvc, clipboardVm, uiDispatch: a => a());
        return (root, settingsService, clipboardVm, shelfVm, notesVm, timerVm, clipboardSvc, dialogSvc, startupSvc, shortcutSvc, store as InMemorySettingsStore ?? new InMemorySettingsStore(), dataSvc, privacyVm);
    }

    [Fact]
    public async Task ClipboardPrivacy_SynchronizesWithClipboardViewModel()
    {
        var h = CreateHarness();
        try
        {
            Assert.False(h.PrivacyVm.IsClipboardEnabled);

            await h.PrivacyVm.EnableClipboardCommand.ExecuteAsync(null);
            Assert.True(h.PrivacyVm.IsClipboardEnabled);
            Assert.True(h.Clipboard.IsEnabled);

            h.ClipboardSvc.SimulateCapture("secret-entry");
            if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d)
            {
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }

            Assert.Equal(1, h.PrivacyVm.ClipboardEntryCount);

            await h.PrivacyVm.TogglePauseClipboardCommand.ExecuteAsync(null);
            Assert.True(h.PrivacyVm.IsClipboardPaused);
            Assert.True(h.Clipboard.IsPaused);

            h.PrivacyVm.RequestDisableClipboardConfirmationCommand.Execute(null);
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            await h.PrivacyVm.ConfirmPendingActionCommand.ExecuteAsync(null);

            Assert.False(h.PrivacyVm.IsClipboardEnabled);
            Assert.Equal(0, h.PrivacyVm.ClipboardEntryCount);
            Assert.Null(h.ClipboardSvc.LastWrittenText);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task FileShelf_Clear_PreservesOriginalDiskFiles()
    {
        var h = CreateHarness();
        try
        {
            var sampleFile = Path.Combine(h.RootDir, "important.txt");
            await File.WriteAllTextAsync(sampleFile, "user-content");

            await h.Shelf.AddPathsAsync([sampleFile]);
            Assert.Equal(1, h.Shelf.Count);

            h.PrivacyVm.RequestClearShelfConfirmationCommand.Execute(null);
            await h.PrivacyVm.ConfirmPendingActionCommand.ExecuteAsync(null);

            Assert.Equal(0, h.Shelf.Count);
            Assert.True(File.Exists(sampleFile));
            Assert.Equal("user-content", await File.ReadAllTextAsync(sampleFile));
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task QuickNotes_DeleteAll_CancelsPendingAutosaveAndDeletesStore()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Pending note edit";
            Assert.True(h.Notes.HasUnsavedChanges);

            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            await h.PrivacyVm.ConfirmPendingActionCommand.ExecuteAsync(null);

            await Task.Delay(120);
            Assert.Empty(h.Notes.GetNotesSnapshot());
            Assert.False(h.Notes.HasUnsavedChanges);
            Assert.False(File.Exists(Path.Combine(h.RootDir, "notes", "notes.dat")));
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task FocusTimer_Reset_StopsTimerAndRemovesFile()
    {
        var h = CreateHarness();
        try
        {
            await h.Timer.InitializeAsync();
            await h.Timer.StartOrPauseCommand.ExecuteAsync(null);
            Assert.Equal(FocusTimerState.Running, h.Timer.State);
            Assert.True(File.Exists(Path.Combine(h.RootDir, "timer.json")));

            h.PrivacyVm.RequestResetTimerConfirmationCommand.Execute(null);
            await h.PrivacyVm.ConfirmPendingActionCommand.ExecuteAsync(null);

            Assert.Equal(FocusTimerState.Idle, h.Timer.State);
            Assert.False(File.Exists(Path.Combine(h.RootDir, "timer.json")));
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreferencesReset_PreservesNotes_ReconcilesStartup_AndHandlesRollback()
    {
        var h = CreateHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            await h.SettingsService.UpdateAsync(s => s with
            {
                Theme = "Light",
                Behavior = s.Behavior with { StartupOptInConfirmed = true, HideInFullscreen = true },
            });
            h.StartupSvc.Enabled = true;

            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Keep my note";
            await h.Notes.FlushPendingSaveAsync();

            // Simulate write failure -> must roll back OS startup
            h.SettingsStore.ThrowOnSave = true;
            var failResult = await h.DataSvc.ResetApplicationPreferencesAsync();
            Assert.False(failResult.Succeeded);
            Assert.True(h.StartupSvc.Enabled);
            Assert.Equal("Light", h.SettingsService.Current.Theme);

            // Now succeed
            h.SettingsStore.ThrowOnSave = false;
            var okResult = await h.DataSvc.ResetApplicationPreferencesAsync();
            Assert.True(okResult.Succeeded);
            Assert.False(h.StartupSvc.Enabled);
            Assert.Equal(MoxiSettings.DefaultTheme, h.SettingsService.Current.Theme);
            Assert.Single(h.Notes.GetNotesSnapshot());
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreferencesReset_RejectsReadOnlyRecoveryState()
    {
        var h = CreateHarness(readOnlySettings: true);
        try
        {
            await h.SettingsService.LoadAsync();
            Assert.True(h.SettingsService.IsReadOnly);

            var result = await h.DataSvc.ResetApplicationPreferencesAsync();
            Assert.False(result.Succeeded);
            Assert.Contains("read-only", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task ExportNotes_WritesFiles_AndHandlesCancellation()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Exported UTF-8 Note ✓";
            await h.Notes.FlushPendingSaveAsync();

            // Cancelled dialog
            h.DialogSvc.NextPath = null;
            var cancelled = await h.DataSvc.ExportNotesAsync(asJson: false);
            Assert.True(cancelled.IsCancelled);

            var exportDir = Path.Combine(Path.GetTempPath(), $"moxi-export-{Guid.NewGuid():N}");
            Directory.CreateDirectory(exportDir);
            try
            {
                // Markdown export
                var mdPath = Path.Combine(exportDir, "export.md");
                h.DialogSvc.NextPath = mdPath;
                var mdResult = await h.DataSvc.ExportNotesAsync(asJson: false);
                Assert.True(mdResult.Succeeded);
                var mdText = await File.ReadAllTextAsync(mdPath);
                Assert.Contains("Exported UTF-8 Note ✓", mdText, StringComparison.Ordinal);

                // JSON export
                var jsonPath = Path.Combine(exportDir, "export.json");
                h.DialogSvc.NextPath = jsonPath;
                var jsonResult = await h.DataSvc.ExportNotesAsync(asJson: true);
                Assert.True(jsonResult.Succeeded);
                var jsonText = await File.ReadAllTextAsync(jsonPath);
                Assert.Contains("Exported UTF-8 Note", jsonText, StringComparison.Ordinal);
            }
            finally
            {
                Directory.Delete(exportDir, recursive: true);
            }
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task DiagnosticReport_NeverLeaksSensitiveUserContent()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "SECRET_NOTE_TOKEN_123";
            await h.Notes.FlushPendingSaveAsync();

            await h.PrivacyVm.EnableClipboardCommand.ExecuteAsync(null);
            h.ClipboardSvc.SimulateCapture("SECRET_CLIPBOARD_999");

            var secretFile = Path.Combine(h.RootDir, "SECRET_FILENAME_XYZ.txt");
            await File.WriteAllTextAsync(secretFile, "data");
            await h.Shelf.AddPathsAsync([secretFile]);

            h.PrivacyVm.GenerateDiagnosticReportCommand.Execute(null);
            var report = h.PrivacyVm.DiagnosticReportText;

            Assert.Contains("Moxi Diagnostic Report", report, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_NOTE_TOKEN_123", report, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_CLIPBOARD_999", report, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_FILENAME_XYZ", report, StringComparison.Ordinal);
            Assert.DoesNotContain(h.RootDir, report, StringComparison.OrdinalIgnoreCase);

            h.PrivacyVm.CopyDiagnosticReportCommand.Execute(null);
            Assert.Equal(report, h.ClipboardSvc.LastWrittenText);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task DataOverview_UsesSafeLocationHints_WithoutPersonalPaths()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();
            await h.Timer.InitializeAsync();

            var categories = await h.DataSvc.GetDataOverviewAsync();
            Assert.Equal(5, categories.Count);
            foreach (var category in categories)
            {
                Assert.DoesNotContain(h.RootDir, category.LocationHint, StringComparison.OrdinalIgnoreCase);
            }

            Assert.Contains(categories, c => c.LocationHint == DataManagementService.SafeSettingsDisplayPath);
            Assert.Contains(categories, c => c.LocationHint == DataManagementService.SafeNotesDisplayPath);
            Assert.Contains(categories, c => c.LocationHint == DataManagementService.SafeTimerDisplayPath);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task QuickNotes_DeleteAll_PreservesNotesWhenPrimaryLockedOrCancelled_AndWarnsOnUnsavedDraft()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Important unsaved draft";
            await h.Notes.FlushPendingSaveAsync();
            h.Notes.EditorText = "Important unsaved draft edited";
            Assert.True(h.Notes.HasUnsavedChanges);

            // Confirmation warns about unsaved draft
            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            Assert.Contains("Unsaved or over-limit editor drafts", h.PrivacyVm.ConfirmationMessage, StringComparison.Ordinal);
            h.PrivacyVm.CancelPendingConfirmationCommand.Execute(null);

            // Cancellation before execution preserves note & draft
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var cancelled = await h.DataSvc.DeleteAllNotesAsync(cts.Token);
                Assert.True(cancelled.IsCancelled);
                Assert.Single(h.Notes.GetNotesSnapshot());
                Assert.True(h.Notes.HasUnsavedChanges);
            }

            // Locked notes.dat prevents in-memory clear
            var notesFile = Path.Combine(h.RootDir, "notes", "notes.dat");
            using (new FileStream(notesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var failed = await h.DataSvc.DeleteAllNotesAsync();
                Assert.False(failed.Succeeded);
                Assert.Single(h.Notes.GetNotesSnapshot());
                Assert.Equal("Important unsaved draft edited", h.Notes.EditorText);
            }
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task PreferencesReset_HandlesOwnershipConflict_FailedRollback_Retry_AndExportProtection()
    {
        var h = CreateHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            await h.SettingsService.UpdateAsync(s => s with { Theme = "Light" });
            await h.Notes.InitializeAsync();

            // Export into Moxi internal store directory must be rejected
            h.DialogSvc.NextPath = Path.Combine(h.RootDir, "settings.json");
            var internalExport = await h.DataSvc.ExportNotesAsync(asJson: true);
            Assert.False(internalExport.Succeeded);

            // Startup ownership conflict blocks reset before modifying anything
            h.StartupSvc.HasOverrideState = true;
            h.StartupSvc.OverrideState = StartupRegistrationState.OwnershipConflict;
            var conflict = await h.DataSvc.ResetApplicationPreferencesAsync();
            Assert.False(conflict.Succeeded);
            h.StartupSvc.HasOverrideState = false;

            // Simulate enabled startup + persistence failure + startup rollback failure
            h.StartupSvc.Enabled = true;
            h.StartupSvc.FailEnableOnly = true;
            h.SettingsStore.ThrowOnSave = true;

            h.PrivacyVm.RequestResetPreferencesConfirmationCommand.Execute(null);
            await h.PrivacyVm.ConfirmPendingActionCommand.ExecuteAsync(null);
            Assert.True(h.PrivacyVm.HasUnresolvedReconciliation);

            // Retry after clearing failures succeeds and clears unresolved reconciliation
            h.StartupSvc.FailEnableOnly = false;
            h.SettingsStore.ThrowOnSave = false;
            await h.PrivacyVm.RetryPreferencesResetCommand.ExecuteAsync(null);
            Assert.False(h.PrivacyVm.HasUnresolvedReconciliation);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task ShutdownCoordinator_WithUnresolvedPrivacyReconciliation_DoesNotLoop_AndSupportsRetryCancelAndAcknowledge()
    {
        var h = CreateHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            await h.SettingsService.UpdateAsync(s => s with { Theme = "Light" });
            await h.Notes.InitializeAsync();
            await h.Timer.InitializeAsync();

            h.StartupSvc.Enabled = true;
            h.StartupSvc.FailEnableOnly = true;
            h.SettingsStore.ThrowOnSave = true;

            using var settingsVm = new SettingsViewModel(
                h.SettingsService,
                clipboardViewModel: h.Clipboard,
                startupService: h.StartupSvc,
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: h.DataSvc,
                uiDispatch: a => a());

            settingsVm.Privacy!.RequestResetPreferencesConfirmationCommand.Execute(null);
            await settingsVm.Privacy.ConfirmPendingActionCommand.ExecuteAsync(null);
            Assert.True(settingsVm.HasPendingChanges);
            Assert.True(settingsVm.Privacy.HasUnresolvedReconciliation);

            // 1. Retry fails -> user cancels -> does not loop, preserves unresolved reconciliation
            var flushCalls = 0;
            var canExitCancelled = await ShutdownCoordinator.RunAsync(
                hasUnsavedNotes: () => h.Notes.HasUnsavedChanges,
                flushNotesAsync: () => h.Notes.FlushPendingSaveAsync(),
                promptNotesFailure: () => ShutdownFailureChoice.Cancel,
                flushTimerAsync: () => h.Timer.FlushPendingSavesAsync(),
                promptTimerFailure: () => ShutdownFailureChoice.Cancel,
                cancelTimerShutdown: () => h.Timer.CancelShutdown(),
                flushSettingsAsync: async () =>
                {
                    flushCalls++;
                    return await settingsVm.FlushPendingAsync();
                },
                promptSettingsFailure: () => ShutdownFailureChoice.Cancel,
                hasUnsavedSettings: () => settingsVm.HasPendingChanges);

            Assert.False(canExitCancelled);
            Assert.Equal(1, flushCalls);
            Assert.True(settingsVm.HasPendingChanges);

            // 2. Retry succeeds on next exit -> restores startup (NOT defaults) and exits in 1 pass
            h.StartupSvc.FailEnableOnly = false;
            var secondFlushCalls = 0;
            var canExitRetrySuccess = await ShutdownCoordinator.RunAsync(
                hasUnsavedNotes: () => h.Notes.HasUnsavedChanges,
                flushNotesAsync: () => h.Notes.FlushPendingSaveAsync(),
                promptNotesFailure: () => ShutdownFailureChoice.Cancel,
                flushTimerAsync: () => h.Timer.FlushPendingSavesAsync(),
                promptTimerFailure: () => ShutdownFailureChoice.Cancel,
                cancelTimerShutdown: () => h.Timer.CancelShutdown(),
                flushSettingsAsync: async () =>
                {
                    secondFlushCalls++;
                    return await settingsVm.FlushPendingAsync();
                },
                promptSettingsFailure: () => ShutdownFailureChoice.Cancel,
                hasUnsavedSettings: () => settingsVm.HasPendingChanges);

            Assert.True(canExitRetrySuccess);
            Assert.Equal(1, secondFlushCalls);
            Assert.False(settingsVm.HasPendingChanges);
            Assert.True(h.StartupSvc.Enabled);
            Assert.Equal("Light", h.SettingsService.Current.Theme);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task NotesViewModel_DeleteAll_DisablesEditingDuringOperation_AndSafeUnderConcurrentDisposal()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Protected note";
            await h.Notes.FlushPendingSaveAsync();

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>(TaskCreationOptions.RunContinuationsAsynchronously);

            var deleteTask = h.Notes.DeleteAllNotesAsync(async () =>
            {
                entered.TrySetResult();
                return await release.Task;
            });

            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(h.Notes.IsDeleting);
            Assert.False(h.Notes.CanCreateOrEdit);

            // Editing/creating during active deletion must not mutate or lose data
            await h.Notes.CreateNoteCommand.ExecuteAsync(null);
            Assert.Single(h.Notes.GetNotesSnapshot());

            // Fail primary deletion -> note preserved and interaction restored
            release.SetResult((false, false, ["notes.dat"]));
            var result = await deleteTask.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(result.Succeeded);
            Assert.False(h.Notes.IsDeleting);
            Assert.True(h.Notes.CanCreateOrEdit);
            Assert.Single(h.Notes.GetNotesSnapshot());

            // Disposal during an active DeleteAllNotesAsync must not throw ObjectDisposedException
            var entered2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release2 = new TaskCompletionSource<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var deleteTask2 = h.Notes.DeleteAllNotesAsync(async () =>
            {
                entered2.TrySetResult();
                return await release2.Task;
            });
            await entered2.Task.WaitAsync(TimeSpan.FromSeconds(2));
            h.Notes.Dispose();
            release2.SetResult((true, true, []));
            var result2 = await deleteTask2.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(result2.Succeeded);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task TimerViewModel_ResetAll_RejectsBeforeInit_AndBlocksConflictingCommandsDuringReset()
    {
        var h = CreateHarness();
        try
        {
            // Before InitializeAsync -> rejected
            var preInit = await h.Timer.ResetAllStateAsync();
            Assert.False(preInit.Succeeded);

            await h.Timer.InitializeAsync();
            await h.Timer.StartOrPauseCommand.ExecuteAsync(null);
            Assert.Equal(FocusTimerState.Running, h.Timer.State);

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>(TaskCreationOptions.RunContinuationsAsynchronously);

            var resetTask = h.Timer.ResetAllStateAsync(async () =>
            {
                entered.TrySetResult();
                return await release.Task;
            });

            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(h.Timer.IsResetting);

            // Conflicting StartOrPause must not pause/mutate while resetting
            await h.Timer.StartOrPauseCommand.ExecuteAsync(null);
            Assert.Equal(FocusTimerState.Running, h.Timer.State);

            release.SetResult((true, true, []));
            var result = await resetTask.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(result.Succeeded);

            var resetDeadline = DateTime.UtcNow.AddSeconds(2);
            while (h.Timer.IsResetting && DateTime.UtcNow < resetDeadline)
            {
                await Task.Delay(10);
            }

            Assert.False(h.Timer.IsResetting);
            Assert.Equal(FocusTimerState.Idle, h.Timer.State);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    private sealed class ControllableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
        private long _timestamp = 1_000_000_000L;

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan delta)
        {
            _utcNow += delta;
            _timestamp += (long)(delta.TotalSeconds * TimestampFrequency);
        }
    }

    [Fact]
    public async Task DelayedDispatcher_AwaitsShortcutRegistrationAndRollback_AndHandlesCancellation()
    {
        var h = CreateHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            await h.SettingsService.UpdateAsync(s => s with { Theme = "Light" });
            await h.Notes.InitializeAsync();
            await h.Timer.InitializeAsync();

            var dispatchCalls = 0;
            var releaseDispatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<Func<IReadOnlyList<ShortcutRegistrationStatus>>, CancellationToken, Task<IReadOnlyList<ShortcutRegistrationStatus>>> delayedDispatch =
                async (work, ct) =>
                {
                    dispatchCalls++;
                    await releaseDispatch.Task.WaitAsync(ct);
                    return work();
                };

            using var privacyVm = new PrivacySettingsViewModel(
                h.DataSvc,
                h.Clipboard,
                uiDispatch: a => a(),
                uiDispatchAsync: delayedDispatch);

            // Simulate shortcut conflict -> awaits delayed dispatcher, then awaits delayed rollback
            h.ShortcutSvc.FailNextApply = true;
            var resetTask = h.DataSvc.ResetApplicationPreferencesAsync(null, delayedDispatch);

            // Must still be awaiting the delayed dispatcher (never treat uninitialized empty list as success)
            Assert.False(resetTask.IsCompleted);
            Assert.Equal(1, dispatchCalls);

            releaseDispatch.SetResult();
            var result = await resetTask.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(result.Succeeded);
            Assert.True(dispatchCalls >= 2);
            Assert.True(h.DataSvc.HasUnresolvedReconciliation);

            // Retry restoration succeeds when FailNextApply is cleared and awaits delayed dispatcher
            h.ShortcutSvc.FailNextApply = false;
            var retryRes = await privacyVm.RetryRollbackRestorationAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(retryRes.Succeeded);
            Assert.False(h.DataSvc.HasUnresolvedReconciliation);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task TimerViewModel_ResetAll_ReconcilesExpirationOnFailedReset_AndIgnoresStaleCompletionOnSuccess()
    {
        var root = Path.Combine(Path.GetTempPath(), $"moxi-timer-race-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var time = new ControllableTimeProvider();
            var store = new WindowsFocusTimerStore(Path.Combine(root, "timer.json"));
            var completionCount = 0;
            using var vm = new TimerViewModel(
                new FocusTimerEngine(time),
                store,
                time,
                (_, _) => completionCount++);

            await vm.InitializeAsync();
            await vm.StartOrPauseCommand.ExecuteAsync(null);
            Assert.Equal(FocusTimerState.Running, vm.State);

            // 1. Successful reset while timer expires -> completion MUST NOT fire
            var entered1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release1 = new TaskCompletionSource<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reset1 = vm.ResetAllStateAsync(async () =>
            {
                entered1.TrySetResult();
                return await release1.Task;
            });

            await entered1.Task.WaitAsync(TimeSpan.FromSeconds(2));
            time.Advance(TimeSpan.FromMinutes(30));
            release1.SetResult((true, true, []));
            var res1 = await reset1.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(res1.Succeeded);
            Assert.Equal(0, completionCount);

            var idleDeadline = DateTime.UtcNow.AddSeconds(2);
            while (vm.State != FocusTimerState.Idle && DateTime.UtcNow < idleDeadline)
            {
                await Task.Delay(10);
            }

            Assert.Equal(FocusTimerState.Idle, vm.State);

            // 2. Failed reset while timer expires -> reconciles expiration exactly once
            await vm.StartOrPauseCommand.ExecuteAsync(null);
            var entered2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release2 = new TaskCompletionSource<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reset2 = vm.ResetAllStateAsync(async () =>
            {
                entered2.TrySetResult();
                return await release2.Task;
            });

            await entered2.Task.WaitAsync(TimeSpan.FromSeconds(2));
            time.Advance(TimeSpan.FromMinutes(30));
            release2.SetResult((false, false, ["timer.json"]));
            var res2 = await reset2.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(res2.Succeeded);

            var deadline = DateTime.UtcNow.AddSeconds(2);
            while ((Volatile.Read(ref completionCount) == 0 || !vm.HasCompletionBanner) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }

            Assert.Equal(1, completionCount);
            Assert.True(vm.HasCompletionBanner);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task QueuedDispatcher_CancellationWhileQueued_PreventsLateNativeExecution_AndAsyncShutdownReconciles()
    {
        var h = CreateHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            await h.SettingsService.UpdateAsync(s => s with { Theme = "Light" });
            await h.Notes.InitializeAsync();
            await h.Timer.InitializeAsync();

            var queuedCallbacks = new Queue<Action>();
            Action<Action> queuedUiDispatch = action => queuedCallbacks.Enqueue(action);

            // Force unresolved reconciliation first (via sync dispatch)
            h.ShortcutSvc.FailNextApply = true;
            var failRes = await h.DataSvc.ResetApplicationPreferencesAsync();
            Assert.False(failRes.Succeeded);
            Assert.True(h.DataSvc.HasUnresolvedReconciliation);
            h.ShortcutSvc.FailNextApply = false;

            using var privacyVm = new PrivacySettingsViewModel(
                h.DataSvc,
                h.Clipboard,
                uiDispatch: queuedUiDispatch);

            // 1. Cancel while queued: callback is enqueued, then cancelled before queue drains.
            using var cts = new CancellationTokenSource();
            var retryTask = privacyVm.RetryRollbackRestorationAsync(cts.Token);
            Assert.Single(queuedCallbacks);

            cts.Cancel();
            var cancelResult = await retryTask.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(cancelResult.Succeeded);

            // Drain late callback: cancelled work MUST NOT invoke ApplyAll!
            var applyBeforeDrain = h.ShortcutSvc.LastApplied;
            queuedCallbacks.Dequeue().Invoke();
            Assert.Same(applyBeforeDrain, h.ShortcutSvc.LastApplied);
            Assert.True(h.DataSvc.HasUnresolvedReconciliation);

            // 2. Async shutdown reconciliation via promptSettingsFailureAsync with delayed dispatcher
            var delayRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var settingsVm = new SettingsViewModel(
                h.SettingsService,
                clipboardViewModel: h.Clipboard,
                startupService: h.StartupSvc,
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: h.DataSvc,
                uiDispatch: a => a());

            // Simulate FlushPendingAsync failing once, then promptSettingsFailureAsync awaiting DiscardPendingChangesAsync
            h.ShortcutSvc.FailNextApply = true;
            var canExit = await ShutdownCoordinator.RunAsync(
                hasUnsavedNotes: () => h.Notes.HasUnsavedChanges,
                flushNotesAsync: () => h.Notes.FlushPendingSaveAsync(),
                promptNotesFailure: () => ShutdownFailureChoice.Cancel,
                flushTimerAsync: () => h.Timer.FlushPendingSavesAsync(),
                promptTimerFailure: () => ShutdownFailureChoice.Cancel,
                cancelTimerShutdown: () => h.Timer.CancelShutdown(),
                flushSettingsAsync: () => settingsVm.FlushPendingAsync(),
                hasUnsavedSettings: () => settingsVm.HasPendingChanges,
                promptSettingsFailureAsync: async () =>
                {
                    // Allow restoration to succeed during async discard
                    h.ShortcutSvc.FailNextApply = false;
                    await Task.Yield();
                    var rb = await settingsVm.DiscardPendingChangesAsync();
                    Assert.True(rb.Succeeded);
                    return ShutdownFailureChoice.Discard;
                });

            Assert.True(canExit);
            Assert.False(h.DataSvc.HasUnresolvedReconciliation);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public void AboutSettingsViewModel_ExposesAuthoritativeVersionAndTrustedHttpsUrls()
    {
        var about = new AboutSettingsViewModel();

        Assert.Equal("Moxi", about.ProductName);
        Assert.Equal("Your desktop, simplified.", about.Tagline);
        Assert.False(string.IsNullOrWhiteSpace(about.VersionText));
        Assert.Equal("Pre-Alpha", about.DevelopmentStatus);

        string[] urls =
        [
            AboutSettingsViewModel.RepositoryUrl,
            AboutSettingsViewModel.DocsUrl,
            AboutSettingsViewModel.ChangelogUrl,
            AboutSettingsViewModel.IssuesUrl,
            AboutSettingsViewModel.SecurityUrl,
            AboutSettingsViewModel.LicenseUrl,
            AboutSettingsViewModel.PrivacyPolicyUrl,
            AboutSettingsViewModel.NoticesUrl,
        ];

        Assert.All(urls, u =>
        {
            Assert.True(Uri.TryCreate(u, UriKind.Absolute, out var uri));
            Assert.Equal(Uri.UriSchemeHttps, uri!.Scheme);
            Assert.Equal("github.com", uri.Host);
            Assert.StartsWith("/MohitXCode/moxi", uri.AbsolutePath, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void SettingsSearchCatalog_FindsPrivacyAndAboutEntriesWithoutExecutingActions()
    {
        var queries = new (string Query, SettingsSectionId ExpectedSection, string ExpectedId)[]
        {
            ("privacy", SettingsSectionId.Privacy, "privacy-overview"),
            ("storage", SettingsSectionId.Privacy, "privacy-storage"),
            ("export", SettingsSectionId.Privacy, "privacy-export"),
            ("diagnostics", SettingsSectionId.Privacy, "privacy-diagnostics"),
            ("delete", SettingsSectionId.Privacy, "privacy-storage"),
            ("documentation", SettingsSectionId.About, "about-project"),
            ("changelog", SettingsSectionId.About, "about-project"),
            ("security", SettingsSectionId.About, "about-support"),
            ("license", SettingsSectionId.About, "about-legal"),
        };

        foreach (var (query, section, id) in queries)
        {
            var results = SettingsSearchCatalog.Search(query);
            Assert.Contains(results, r => r.Section == section && r.Id == id);
        }
    }

    [Fact]
    public async Task PrivacyViewModel_AnnouncementsAndBusyGuard_PreventDuplicateActions()
    {
        var h = CreateHarness();
        try
        {
            var announcements = new List<string>();
            h.PrivacyVm.AnnouncementRaised += (_, msg) => announcements.Add(msg);

            h.PrivacyVm.GenerateDiagnosticReport();
            Assert.Contains(announcements, a => a.Contains("diagnostic report generated", StringComparison.OrdinalIgnoreCase));

            h.PrivacyVm.CopyDiagnosticReport();
            Assert.Contains(announcements, a => a.Contains("Copied diagnostic report", StringComparison.OrdinalIgnoreCase));

            h.PrivacyVm.RequestClearShelfConfirmationCommand.Execute(null);
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains(announcements, a => a.Contains("Clear File Shelf", StringComparison.OrdinalIgnoreCase));

            h.PrivacyVm.CancelPendingConfirmationCommand.Execute(null);
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.Equal(string.Empty, h.PrivacyVm.ConfirmationTitle);

            // While IsBusy is true, new confirmation requests and ConfirmPendingActionAsync must not execute.
            h.PrivacyVm.IsBusy = true;
            Assert.False(h.PrivacyVm.IsNotBusy);
            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            await h.PrivacyVm.ConfirmPendingActionAsync();
            h.PrivacyVm.IsBusy = false;
            Assert.True(h.PrivacyVm.IsNotBusy);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteNotesConfirmation_IncludesUnsavedDraftWarning_ForUnsavedAndOverLimitDrafts()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();

            // 1. Saved notes only -> no unsaved draft warning
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Saved synthetic note";
            Assert.True(await h.Notes.FlushPendingSaveAsync());
            Assert.False(h.DataSvc.HasUnsavedNotesDraft);

            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            Assert.DoesNotContain("Unsaved or over-limit editor drafts", h.PrivacyVm.ConfirmationMessage);
            h.PrivacyVm.CancelPendingConfirmationCommand.Execute(null);

            // 2. Unsaved draft -> warning present
            h.Notes.EditorText = "Unsaved synthetic edit";
            Assert.True(h.DataSvc.HasUnsavedNotesDraft);

            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            Assert.Contains("Unsaved or over-limit editor drafts will also be permanently discarded.", h.PrivacyVm.ConfirmationMessage);
            h.PrivacyVm.CancelPendingConfirmationCommand.Execute(null);

            // 3. Over-limit draft -> warning present
            h.Notes.EditorText = new string('x', h.Notes.MaxCharactersPerNote + 10);
            Assert.True(h.Notes.IsOverCharacterLimit);
            Assert.True(h.DataSvc.HasUnsavedNotesDraft);

            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            Assert.Contains("Unsaved or over-limit editor drafts will also be permanently discarded.", h.PrivacyVm.ConfirmationMessage);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task StaleDeleteNotesConfirmation_WhenDraftCreatedAfterOpening_RefreshesWarningAndPreservesUntilReconfirmed()
    {
        var h = CreateHarness();
        try
        {
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Initial saved note";
            Assert.True(await h.Notes.FlushPendingSaveAsync());

            // Open confirmation with no unsaved draft
            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            Assert.DoesNotContain("Unsaved or over-limit editor drafts", h.PrivacyVm.ConfirmationMessage);

            // User creates an unsaved draft in the notch before confirming
            h.Notes.EditorText = "Important unsaved edit";
            Assert.True(h.DataSvc.HasUnsavedNotesDraft);

            // First confirm must NOT delete; it must refresh the confirmation with the draft warning
            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("Quick Notes changed", h.PrivacyVm.ConfirmationTitle);
            Assert.Contains("Unsaved or over-limit editor drafts will also be permanently discarded.", h.PrivacyVm.ConfirmationMessage);
            Assert.Single(h.Notes.GetNotesSnapshot());

            // Renewed confirmation now proceeds
            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.Empty(h.Notes.GetNotesSnapshot());
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task StaleClipboardAndShelfAndTimerConfirmations_RefreshWhenScopeIncreases()
    {
        var h = CreateHarness();
        try
        {
            // Clipboard: new entry captured after confirmation opens
            h.Clipboard.EnableCommand.Execute(null);
            h.ClipboardSvc.SimulateCapture("first synthetic entry");
            if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d1)
            {
                d1.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }

            h.PrivacyVm.RequestClearClipboardConfirmationCommand.Execute(null);
            h.ClipboardSvc.SimulateCapture("second synthetic entry");
            if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d2)
            {
                d2.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("Clipboard history updated", h.PrivacyVm.ConfirmationTitle);
            Assert.Equal(2, h.Clipboard.Entries.Count);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.Empty(h.Clipboard.Entries);

            // Timer: active session starts after confirmation opens
            await h.Timer.InitializeAsync();
            h.PrivacyVm.RequestResetTimerConfirmationCommand.Execute(null);
            await h.Timer.StartOrPauseCommand.ExecuteAsync(null);
            Assert.True(h.DataSvc.IsTimerActive);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("Focus Timer is now active", h.PrivacyVm.ConfirmationTitle);
            Assert.True(h.DataSvc.IsTimerActive);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.False(h.DataSvc.IsTimerActive);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task SettingsViewModel_PageSwitchAndSearch_CancelsPendingPrivacyConfirmation()
    {
        var h = CreateHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            using var settingsVm = new SettingsViewModel(
                h.SettingsService,
                clipboardViewModel: h.Clipboard,
                startupService: h.StartupSvc,
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: h.DataSvc,
                uiDispatch: a => a());

            settingsVm.SelectedSection = SettingsSectionId.Privacy;
            settingsVm.Privacy!.RequestResetPreferencesConfirmationCommand.Execute(null);
            Assert.True(settingsVm.Privacy.HasPendingConfirmation);

            // Switching pages dismisses pending confirmation
            settingsVm.SelectedSection = SettingsSectionId.About;
            Assert.False(settingsVm.Privacy.HasPendingConfirmation);

            // Switching back does not resurrect it
            settingsVm.SelectedSection = SettingsSectionId.Privacy;
            Assert.False(settingsVm.Privacy.HasPendingConfirmation);

            // Entering search dismisses pending confirmation
            settingsVm.Privacy.RequestResetTimerConfirmationCommand.Execute(null);
            Assert.True(settingsVm.Privacy.HasPendingConfirmation);
            settingsVm.SearchText = "delete";
            Assert.False(settingsVm.Privacy.HasPendingConfirmation);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task PrivacyViewModel_RefreshOverview_OutOfOrderAndDisposal_PreservesNewestResultAndLoadingState()
    {
        var h = CreateHarness();
        try
        {
            // Sequential rapid refreshes: older is cancelled cleanly, IsLoadingOverview returns false only after latest
            var t1 = h.PrivacyVm.RefreshOverviewAsync();
            var t2 = h.PrivacyVm.RefreshOverviewAsync();
            await Task.WhenAll(t1, t2);

            Assert.False(h.PrivacyVm.IsLoadingOverview);
            Assert.Equal(5, h.PrivacyVm.DataCategories.Count);

            // Disposal during refresh must not throw or leave unobserved exceptions
            var t3 = h.PrivacyVm.RefreshOverviewAsync();
            h.PrivacyVm.Dispose();
            await t3;
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public async Task PrivacyViewModel_FlushPendingAsync_AwaitsInFlightPrivacyOperation()
    {
        var h = CreateHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            var writeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exportPath = Path.Combine(Path.GetTempPath(), $"moxi-slow-export-{Guid.NewGuid():N}.md");
            var slowDialog = new SlowFileDialogService(
                exportPath,
                writeGate.Task);

            var dataSvc = new DataManagementService(
                h.SettingsService, h.Clipboard, h.Shelf, h.Notes, h.Timer,
                new FakeDiagnosticEnvProvider(), slowDialog, h.ClipboardSvc,
                h.StartupSvc, h.ShortcutSvc,
                Path.Combine(h.RootDir, "settings.json"),
                Path.Combine(h.RootDir, "notes", "notes.dat"),
                Path.Combine(h.RootDir, "timer.json"),
                h.RootDir);

            using var settingsVm = new SettingsViewModel(
                h.SettingsService,
                clipboardViewModel: h.Clipboard,
                startupService: h.StartupSvc,
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: dataSvc,
                uiDispatch: a => a());

            var exportTask = settingsVm.Privacy!.ExportNotesMarkdownCommand.ExecuteAsync(null);
            Assert.True(settingsVm.HasPendingChanges);

            var flushTask = settingsVm.FlushPendingAsync();
            Assert.False(flushTask.IsCompleted);

            writeGate.SetResult();
            await exportTask;
            Assert.True(await flushTask);
            Assert.False(settingsVm.HasPendingChanges);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public void DiagnosticReport_CopyAndAllowlist_ExcludesSensitiveValuesAndHandlesContention()
    {
        var h = CreateHarness();
        try
        {
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "SECRET_SYNTHETIC_NOTE_TEXT";
            h.Clipboard.EnableCommand.Execute(null);
            h.ClipboardSvc.SimulateCapture("SECRET_SYNTHETIC_CLIPBOARD_TEXT");

            // Disabled / enabled / paused copy succeeds without leaking sensitive values
            var report = h.DataSvc.GenerateDiagnosticReport();
            Assert.DoesNotContain("SECRET_SYNTHETIC_NOTE_TEXT", report, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_SYNTHETIC_CLIPBOARD_TEXT", report, StringComparison.Ordinal);
            Assert.DoesNotContain(h.RootDir, report, StringComparison.OrdinalIgnoreCase);

            h.PrivacyVm.GenerateDiagnosticReport();
            h.PrivacyVm.CopyDiagnosticReport();
            Assert.Equal("Copied diagnostic report to clipboard.", h.PrivacyVm.DiagnosticCopyStatus);
            Assert.Equal(report.Length > 0, !string.IsNullOrEmpty(h.ClipboardSvc.LastWrittenText));

            // Paused monitoring still allows copying
            h.Clipboard.TogglePauseCommand.Execute(null);
            h.PrivacyVm.CopyDiagnosticReport();
            Assert.Equal("Copied diagnostic report to clipboard.", h.PrivacyVm.DiagnosticCopyStatus);
        }
        finally
        {
            h.PrivacyVm.Dispose();
            h.Notes.Dispose();
            h.Timer.Dispose();
            Directory.Delete(h.RootDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsWindow_PrivacyConfirmation_FocusesCancelAndDismissesOnEscape()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var h = CreateHarness();
            try
            {
                h.SettingsService.LoadAsync().GetAwaiter().GetResult();
                using var settingsVm = new SettingsViewModel(
                    h.SettingsService,
                    clipboardViewModel: h.Clipboard,
                    startupService: h.StartupSvc,
                    shortcutRegistrationService: h.ShortcutSvc,
                    dataManagementService: h.DataSvc);

                var win = new Moxi.App.Views.SettingsWindow(settingsVm, _ => { })
                {
                    Width = 780,
                    Height = 560,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = 0,
                    ShowInTaskbar = false,
                };
                try
                {
                    win.Show();
                    settingsVm.SelectedSection = SettingsSectionId.Privacy;
                    win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                    settingsVm.Privacy!.RequestDeleteNotesConfirmationCommand.Execute(null);
                    win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                    Assert.True(settingsVm.Privacy.HasPendingConfirmation);

                    var cancelBtn = win.FindName("PrivacyConfirmationCancelButton") as System.Windows.Controls.Button;
                    Assert.NotNull(cancelBtn);
                    Assert.True(cancelBtn!.IsKeyboardFocused || cancelBtn.IsFocused);

                    // Simulate Escape key on window (PreviewKeyDown)
                    var source = System.Windows.PresentationSource.FromVisual(win);
                    Assert.NotNull(source);
                    var escArgs = new System.Windows.Input.KeyEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice,
                        source!,
                        0,
                        System.Windows.Input.Key.Escape)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent,
                    };
                    win.RaiseEvent(escArgs);
                    win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Input);

                    Assert.False(settingsVm.Privacy.HasPendingConfirmation);
                }
                finally
                {
                    win.ForceCloseWithoutPrompt();
                    win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
            finally
            {
                h.PrivacyVm.Dispose();
                h.Notes.Dispose();
                h.Timer.Dispose();
                Directory.Delete(h.RootDir, recursive: true);
            }
        });
    }

    private sealed class SlowFileDialogService(string targetPath, Task writeGate) : IDataFileDialogService
    {
        public Task<string?> PromptSaveFileAsync(string defaultFileName, string filter, string title) =>
            Task.FromResult<string?>(targetPath);

        public async Task WriteUtf8AtomicAsync(string destinationPath, string content, CancellationToken cancellationToken = default)
        {
            await writeGate.ConfigureAwait(false);
        }
    }
}
