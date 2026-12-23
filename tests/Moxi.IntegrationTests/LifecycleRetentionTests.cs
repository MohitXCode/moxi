using System.Runtime.CompilerServices;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Notes;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class LifecycleRetentionTests
{
    [Fact]
    public async Task SettingsViewModel_IsCollectedAfterDispose()
    {
        var store = new InMemorySettingsStore();
        using var settingsService = new MoxiSettingsService(store);
        await settingsService.LoadAsync();

        var weakRef = CreateAndDisposeSettingsVm(settingsService);
        ForceFullGc();

        Assert.False(weakRef.IsAlive);
    }

    [Fact]
    public void ClipboardViewModel_ClearedEntriesAreNotRetained()
    {
        var service = new DummyClipboardService();
        using var vm = new ClipboardViewModel(service, new ClipboardHistory());
        vm.EnableCommand.Execute(null);

        var weakRef = CaptureAndClearClipboardEntry(service, vm);
        ForceFullGc();

        Assert.False(weakRef.IsAlive);
    }

    [Fact]
    public async Task NotesViewModel_DeletedNoteIsNotRetained()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store);
        await vm.InitializeAsync();

        var weakRef = await CreateAndDeleteNoteAsync(vm);
        ForceFullGc();

        Assert.False(weakRef.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndDisposeSettingsVm(MoxiSettingsService settingsService)
    {
        var vm = new SettingsViewModel(settingsService);
        vm.Dispose();
        return new WeakReference(vm);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CaptureAndClearClipboardEntry(DummyClipboardService service, ClipboardViewModel vm)
    {
        service.Simulate("synthetic-canary-entry");
        var item = Assert.Single(vm.Entries);
        var weakRef = new WeakReference(item);
        vm.DisableAndEraseCommand.Execute(null);
        return weakRef;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> CreateAndDeleteNoteAsync(NotesViewModel vm)
    {
        vm.CreateNoteCommand.Execute(null);
        vm.EditorText = "synthetic-canary-note";
        var item = Assert.Single(vm.VisibleNotes);
        var weakRef = new WeakReference(item);
        await vm.DeleteAllNotesAsync();
        return weakRef;
    }

    private static void ForceFullGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private MoxiSettings _current = new();
        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_current);
        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            _current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class DummyClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;
        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public bool StartMonitoring() { IsMonitoring = true; return true; }
        public void StopMonitoring() => IsMonitoring = false;
        public void SetPaused(bool paused) => IsPaused = paused;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public bool TrySetText(string text) => true;
        public void Simulate(string text)
        {
            TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, false, true));
            if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d && !d.CheckAccess())
            {
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        }
        public void Dispose() { }
    }

    private sealed class InMemoryNoteStore : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new NoteLoadResult([], false, null));
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
