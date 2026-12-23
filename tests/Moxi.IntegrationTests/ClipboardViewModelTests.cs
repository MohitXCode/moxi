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

        public bool ShouldSucceedStart { get; set; } = true;

        public bool ShouldSucceedCopy { get; set; } = true;

        public int SuppressionClearedCount { get; private set; }

        public int PendingCapturesCancelledCount { get; private set; }

        public bool StartMonitoring()
        {
            if (!ShouldSucceedStart)
            {
                IsMonitoring = false;
                return false;
            }

            IsMonitoring = true;
            return true;
        }

        public void StopMonitoring()
        {
            IsMonitoring = false;
            IsPaused = false;
        }

        public void SetPaused(bool paused) => IsPaused = paused;

        public void CancelPendingCaptures() => PendingCapturesCancelledCount++;

        public void ClearSuppressionState() => SuppressionClearedCount++;

        public bool TrySetText(string text)
        {
            if (!ShouldSucceedCopy)
            {
                return false;
            }

            LastCopiedText = text;
            return true;
        }

        public void Emit(string text, bool excluded = false, bool canInclude = true)
        {
            TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, excluded, canInclude));
            if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d && !d.CheckAccess())
            {
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        }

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

    [Fact]
    public void FailedRegistration_NeverEnablesMonitoringAndAllowsRetry()
    {
        var fake = new FakeClipboardService { ShouldSucceedStart = false };
        using var vm = new ClipboardViewModel(fake);

        vm.EnableCommand.Execute(null);

        Assert.False(vm.IsEnabled);
        Assert.True(vm.NeedsConsent);
        Assert.True(vm.HasRegistrationError);
        Assert.NotEqual("Monitoring enabled", vm.FeedbackText);

        fake.ShouldSucceedStart = true;
        vm.EnableCommand.Execute(null);

        Assert.True(vm.IsEnabled);
        Assert.False(vm.HasRegistrationError);
        Assert.Equal("Monitoring enabled", vm.FeedbackText);
    }

    [Fact]
    public void ConfirmDisable_StopsMonitoringClearsPinnedSearchSelectionAndSuppression()
    {
        var fake = new FakeClipboardService();
        using var vm = new ClipboardViewModel(fake);
        vm.EnableCommand.Execute(null);

        fake.Emit("pinned item");
        vm.TogglePinCommand.Execute(vm.Entries[0]);
        vm.SearchQuery = "pinned";

        vm.RequestDisableCommand.Execute(null);
        Assert.True(vm.IsConfirmingDisable);

        vm.CancelDisableCommand.Execute(null);
        Assert.False(vm.IsConfirmingDisable);
        Assert.True(vm.IsEnabled);
        Assert.Single(vm.Entries);

        vm.RequestDisableCommand.Execute(null);
        vm.ConfirmDisableCommand.Execute(null);

        Assert.False(vm.IsEnabled);
        Assert.False(fake.IsMonitoring);
        Assert.False(vm.IsConfirmingDisable);
        Assert.Equal(string.Empty, vm.SearchQuery);
        Assert.Null(vm.SelectedEntry);
        Assert.Empty(vm.Entries);
        Assert.True(fake.SuppressionClearedCount >= 1);
    }

    [Fact]
    public void ConfirmClear_CancelsPendingCapturesClearsSuppressionAndPreservesMonitoring()
    {
        var fake = new FakeClipboardService();
        using var vm = new ClipboardViewModel(fake);
        vm.EnableCommand.Execute(null);

        fake.Emit("pinned item");
        vm.TogglePinCommand.Execute(vm.Entries[0]);
        vm.SearchQuery = "pinned";

        vm.RequestClearCommand.Execute(null);
        vm.ConfirmClearCommand.Execute(null);

        Assert.Equal(1, fake.PendingCapturesCancelledCount);
        Assert.Equal(1, fake.SuppressionClearedCount);
        Assert.Empty(vm.Entries);
        Assert.Equal(string.Empty, vm.SearchQuery);
        Assert.Null(vm.SelectedEntry);
        Assert.True(vm.IsEnabled);
        Assert.True(fake.IsMonitoring);

        // New eligible clipboard event afterward is still captured.
        fake.Emit("fresh copy");
        Assert.Single(vm.Entries);
        Assert.Equal("fresh copy", vm.Entries[0].RawText);
    }

    [Fact]
    public void WindowsClipboardService_UnregisterFailure_DisablesLogicallyAndPreventsDuplicateAdd()
    {
        var addCalls = 0;
        var removeCalls = 0;
        var service = new Moxi.Platform.Windows.Clipboard.WindowsClipboardService(
            addListener: _ =>
            {
                addCalls++;
                return true;
            },
            removeListener: _ =>
            {
                removeCalls++;
                return false;
            });

        service.AttachHandleForTesting(new IntPtr(0x1234));
        Assert.True(service.StartMonitoring());
        Assert.True(service.IsMonitoring);
        Assert.Equal(1, addCalls);

        // Remove returns false: logical monitoring stops immediately, listener remains tracked.
        service.StopMonitoring();
        Assert.False(service.IsMonitoring);
        Assert.Equal(1, removeCalls);

        // Re-enabling must NOT call AddClipboardFormatListener a second time.
        Assert.True(service.StartMonitoring());
        Assert.True(service.IsMonitoring);
        Assert.Equal(1, addCalls);

        // Dispose is safe and idempotent.
        service.Dispose();
        service.Dispose();
        Assert.False(service.IsMonitoring);
    }

    [Fact]
    public void RefreshList_ReconcilesExistingEntryItemsInPlace_WithoutReplacingUnchangedRows()
    {
        var service = new FakeClipboardService();
        using var vm = new ClipboardViewModel(service, new ClipboardHistory());
        vm.EnableCommand.Execute(null);

        service.Emit("first-entry");
        var firstItem = Assert.Single(vm.Entries);

        service.Emit("second-entry");
        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("second-entry", vm.Entries[0].RawText);
        Assert.Same(firstItem, vm.Entries[1]);

        vm.TogglePinCommand.Execute(firstItem);
        Assert.True(firstItem.IsPinned);
        Assert.Same(firstItem, vm.Entries[0]);

        vm.ConfirmClearCommand.Execute(null);
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedEntry);
    }

    [Fact]
    public void SearchFilter_ReleasesObsoleteRows_AndUpdatesSelectionOffRemovedEntry()
    {
        var service = new FakeClipboardService();
        using var vm = new ClipboardViewModel(service, new ClipboardHistory());
        vm.EnableCommand.Execute(null);

        service.Emit("alpha-item");
        service.Emit("beta-item");
        var beta = vm.Entries[0];
        vm.SelectedEntry = beta;

        vm.SearchQuery = "alpha";
        var remaining = Assert.Single(vm.Entries);
        Assert.Equal("alpha-item", remaining.RawText);
        Assert.Same(remaining, vm.SelectedEntry);

        vm.SearchQuery = "no-match";
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedEntry);
        Assert.True(vm.IsEmptyAfterSearch);
    }
}
