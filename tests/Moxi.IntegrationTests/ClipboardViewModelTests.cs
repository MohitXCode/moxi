using Moxi.App.ViewModels;
using Moxi.Core.Clipboard;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class ClipboardViewModelTests
{
    private sealed class FakeClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;

        public bool IsMonitoring { get; private set; }

        public bool IsPaused { get; private set; }

        public string? LastCopiedText { get; private set; }

        public bool ShouldSucceedCopy { get; set; } = true;

        public void StartMonitoring() => IsMonitoring = true;

        public void StopMonitoring()
        {
            IsMonitoring = false;
            IsPaused = false;
        }

        public void SetPaused(bool paused) => IsPaused = paused;

        public bool TrySetText(string text)
        {
            if (!ShouldSucceedCopy)
            {
                return false;
            }

            LastCopiedText = text;
            return true;
        }

        public void Emit(string text, bool excluded = false, bool canInclude = true) =>
            TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, excluded, canInclude));

        public void Dispose() => StopMonitoring();
    }

    [Fact]
    public void DisabledByDefault_IgnoresEventsUntilConsentGranted()
    {
        var fake = new FakeClipboardService();
        using var vm = new ClipboardViewModel(fake);

        Assert.False(vm.IsEnabled);
        Assert.True(vm.NeedsConsent);
        Assert.False(fake.IsMonitoring);

        fake.Emit("before consent");
        Assert.Empty(vm.Entries);

        vm.EnableCommand.Execute(null);
        Assert.True(vm.IsEnabled);
        Assert.False(vm.NeedsConsent);
        Assert.True(fake.IsMonitoring);

        fake.Emit("after consent");
        Assert.Single(vm.Entries);
        Assert.Equal("after consent", vm.Entries[0].RawText);
    }

    [Fact]
    public void PauseAndResume_GateCaptureCorrectly()
    {
        var fake = new FakeClipboardService();
        using var vm = new ClipboardViewModel(fake);
        vm.EnableCommand.Execute(null);

        vm.TogglePauseCommand.Execute(null);
        Assert.True(vm.IsPaused);
        Assert.True(fake.IsPaused);

        fake.Emit("while paused");
        Assert.Empty(vm.Entries);

        vm.TogglePauseCommand.Execute(null);
        fake.Emit("after resume");
        Assert.Single(vm.Entries);
    }

    [Fact]
    public void CopyPinDeleteClearAndDisable_WorkEndToEnd()
    {
        var fake = new FakeClipboardService();
        using var vm = new ClipboardViewModel(fake);
        vm.EnableCommand.Execute(null);

        fake.Emit("first item");
        fake.Emit("second item");
        Assert.Equal(2, vm.Entries.Count);

        vm.CopyEntryCommand.Execute(vm.Entries[0]);
        Assert.Equal("second item", fake.LastCopiedText);
        Assert.Equal("Copied", vm.FeedbackText);

        vm.TogglePinCommand.Execute(vm.Entries[1]);
        Assert.True(vm.Entries[0].IsPinned);

        vm.DeleteEntryCommand.Execute(vm.Entries[1]);
        Assert.Single(vm.Entries);

        vm.RequestClearCommand.Execute(null);
        Assert.True(vm.IsConfirmingClear);
        vm.CancelClearCommand.Execute(null);
        Assert.False(vm.IsConfirmingClear);
        Assert.Single(vm.Entries);

        vm.DisableAndEraseCommand.Execute(null);
        Assert.False(vm.IsEnabled);
        Assert.False(fake.IsMonitoring);
        Assert.Empty(vm.Entries);
    }

    [Fact]
    public void SearchAndArrowSelection_FilterAndNavigate()
    {
        var fake = new FakeClipboardService();
        using var vm = new ClipboardViewModel(fake);
        vm.EnableCommand.Execute(null);

        fake.Emit("alpha copy");
        fake.Emit("beta copy");
        vm.MoveSelection(1);
        Assert.Equal("alpha copy", vm.SelectedEntry?.RawText);

        vm.SearchQuery = "no-match-xyz";
        Assert.False(vm.HasEntries);
        Assert.True(vm.IsEmptyAfterSearch);
    }

    [Fact]
    public void Dispose_UnsubscribesFromServiceEvents()
    {
        var fake = new FakeClipboardService();
        var vm = new ClipboardViewModel(fake);
        vm.EnableCommand.Execute(null);

        vm.Dispose();
        fake.Emit("after dispose");
        Assert.Empty(vm.Entries);
    }
}
