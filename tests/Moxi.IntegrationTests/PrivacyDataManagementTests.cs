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
        public bool FailSetEnabled { get; set; }

        public StartupRegistrationResult GetState() =>
            new(true, Enabled ? StartupRegistrationState.Enabled : StartupRegistrationState.Disabled, "OK");

        public StartupRegistrationResult SetEnabled(bool enabled)
        {
            if (FailSetEnabled)
            {
                return new StartupRegistrationResult(false, StartupRegistrationState.Unavailable, "Simulated registry failure");
            }

            Enabled = enabled;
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

        var privacyVm = new PrivacySettingsViewModel(dataSvc, clipboardVm);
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

            // Markdown export
            var mdPath = Path.Combine(h.RootDir, "export.md");
            h.DialogSvc.NextPath = mdPath;
            var mdResult = await h.DataSvc.ExportNotesAsync(asJson: false);
            Assert.True(mdResult.Succeeded);
            var mdText = await File.ReadAllTextAsync(mdPath);
            Assert.Contains("Exported UTF-8 Note ✓", mdText, StringComparison.Ordinal);

            // JSON export
            var jsonPath = Path.Combine(h.RootDir, "export.json");
            h.DialogSvc.NextPath = jsonPath;
            var jsonResult = await h.DataSvc.ExportNotesAsync(asJson: true);
            Assert.True(jsonResult.Succeeded);
            var jsonText = await File.ReadAllTextAsync(jsonPath);
            Assert.Contains("Exported UTF-8 Note", jsonText, StringComparison.Ordinal);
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
}
