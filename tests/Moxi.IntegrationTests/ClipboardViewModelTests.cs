using Moxi.App.ViewModels;
using Moxi.Core.Clipboard;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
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

    [Fact]
    public void DeleteEntry_SelectsNextLogicalNeighbor_AndClearSearchRestoresList()
    {
        var service = new FakeClipboardService();
        using var vm = new ClipboardViewModel(service, new ClipboardHistory());
        vm.EnableCommand.Execute(null);

        service.Emit("entry-1");
        service.Emit("entry-2");
        service.Emit("entry-3");

        // Entries are ordered newest-first: [entry-3, entry-2, entry-1]
        vm.SelectedEntry = vm.Entries[1]; // entry-2
        vm.DeleteEntryCommand.Execute(vm.Entries[1]);

        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("entry-1", vm.SelectedEntry?.RawText);

        vm.SearchQuery = "entry-3";
        Assert.Single(vm.Entries);
        vm.ClearSearchCommand.Execute(null);
        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("entry-3", vm.SelectedEntry?.RawText);
    }

    [Fact]
    public void CopyFailure_SetsErrorFeedback_AndPinnedSectionsLabelMixedHistory()
    {
        var service = new FakeClipboardService { ShouldSucceedCopy = false };
        using var vm = new ClipboardViewModel(service, new ClipboardHistory());
        vm.EnableCommand.Execute(null);

        service.Emit("alpha");
        service.Emit("beta");
        vm.TogglePinCommand.Execute(vm.Entries[1]); // pin alpha

        Assert.Equal("Pinned", vm.Entries[0].SectionHeader);
        Assert.Equal("Recent", vm.Entries[1].SectionHeader);

        vm.CopyEntryCommand.Execute(vm.Entries[0]);
        Assert.True(vm.HasFeedback);
        Assert.True(vm.IsFeedbackError);
        Assert.Equal("Clipboard busy", vm.FeedbackText);

        service.ShouldSucceedCopy = true;
        vm.CopyEntryCommand.Execute(vm.Entries[0]);
        Assert.False(vm.IsFeedbackError);
        Assert.Equal("Copied", vm.FeedbackText);
    }

    [Fact]
    public void ClipboardControl_EscapeHierarchy_AndActionClickSafety()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var service = new FakeClipboardService();
            using var vm = new ClipboardViewModel(service, new ClipboardHistory());
            vm.EnableCommand.Execute(null);
            service.Emit("first");
            service.Emit("second");

            var control = new Moxi.App.Controls.ClipboardControl { DataContext = vm, Width = 360, Height = 260 };
            var host = new System.Windows.Window
            {
                Width = 380,
                Height = 280,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Resources = CreateAppResources(),
                Content = control,
            };

            try
            {
                host.Show();
                host.UpdateLayout();

                vm.SearchQuery = "first";
                vm.RequestClearCommand.Execute(null);
                Assert.True(vm.IsConfirmingClear);

                // First Escape cancels confirmation, keeping search intact.
                control.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters()),
                    0,
                    System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent });
                Assert.False(vm.IsConfirmingClear);
                Assert.Equal("first", vm.SearchQuery);

                // Second Escape clears search.
                control.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters()),
                    0,
                    System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent });
                Assert.Equal(string.Empty, vm.SearchQuery);
                Assert.Equal(2, vm.Entries.Count);
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Fact]
    public void ClipboardControl_KeyboardNavigation25Entries_ScrollsIntoView_AndClearFlushesSearchUndo()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var service = new FakeClipboardService();
            using var vm = new ClipboardViewModel(service, new ClipboardHistory());
            vm.EnableCommand.Execute(null);
            for (var i = 1; i <= 25; i++)
            {
                service.Emit($"Entry #{i:00} — synthetic payload");
            }

            vm.TogglePinCommand.Execute(vm.Entries[24]);

            var control = new Moxi.App.Controls.ClipboardControl { DataContext = vm, Width = 360, Height = 260 };
            var host = new System.Windows.Window
            {
                Width = 380,
                Height = 280,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Resources = CreateAppResources(),
                Content = control,
            };

            try
            {
                host.Show();
                host.UpdateLayout();
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                var entriesList = (System.Windows.Controls.ListBox)control.FindName("EntriesList");
                var listSv = FindVisualChild<System.Windows.Controls.ScrollViewer>(entriesList)!;
                Assert.NotNull(listSv);
                Assert.True(listSv.ScrollableHeight > 0);
                Assert.Equal(0, listSv.VerticalOffset);

                // Repeated Down reaches final entry and scrolls viewport down.
                for (var i = 0; i < 24; i++)
                {
                    vm.MoveSelection(1);
                }

                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(vm.Entries[^1], vm.SelectedEntry);
                Assert.True(listSv.VerticalOffset > 0, $"Expected VerticalOffset > 0, got VerticalOffset={listSv.VerticalOffset}, ScrollableHeight={listSv.ScrollableHeight}, IsLoaded={control.IsLoaded}");

                // Repeated Up returns to first entry and scrolls viewport back to top.
                for (var i = 0; i < 24; i++)
                {
                    vm.MoveSelection(-1);
                }

                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(vm.Entries[0], vm.SelectedEntry);
                Assert.Equal(0, listSv.VerticalOffset);

                // Typing into SearchBox then ConfirmClear must flush UndoStack so Undo cannot recover query.
                var searchBox = (System.Windows.Controls.TextBox)control.FindName("SearchBox");
                searchBox.Focus();
                searchBox.AppendText("sensitive-query");
                vm.SearchQuery = "sensitive-query";
                Assert.True(searchBox.CanUndo);

                vm.RequestClearCommand.Execute(null);
                vm.ConfirmClearCommand.Execute(null);
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.Equal(string.Empty, searchBox.Text);
                Assert.False(searchBox.CanUndo);
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Fact]
    public void ClipboardControl_ReloadWithUnchangedDataContext_AndReplacement_PreserveScrollingAndUndoCleanup()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var service = new FakeClipboardService();
            using var vm1 = new ClipboardViewModel(service, new ClipboardHistory());
            vm1.EnableCommand.Execute(null);
            for (var i = 1; i <= 25; i++)
            {
                service.Emit($"Reload item #{i:00} — synthetic payload");
            }

            var control = new Moxi.App.Controls.ClipboardControl { DataContext = vm1, Width = 360, Height = 260 };
            var host = new System.Windows.Window
            {
                Width = 380,
                Height = 280,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Resources = CreateAppResources(),
                Content = control,
            };

            try
            {
                host.Show();
                host.UpdateLayout();
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                // Unload and reload twice with the exact same DataContext (DataContextChanged does not re-fire).
                for (var cycle = 0; cycle < 2; cycle++)
                {
                    host.Content = null;
                    host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    host.Content = control;
                    host.UpdateLayout();
                    host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }

                // Keyboard scrolling must still work after reload with unchanged DataContext.
                var entriesList = (System.Windows.Controls.ListBox)control.FindName("EntriesList");
                var listSv = FindVisualChild<System.Windows.Controls.ScrollViewer>(entriesList)!;
                Assert.NotNull(listSv);
                vm1.SelectedEntry = vm1.Entries[0];
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(0, listSv.VerticalOffset);

                for (var i = 0; i < 24; i++)
                {
                    vm1.MoveSelection(1);
                }

                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(vm1.Entries[^1], vm1.SelectedEntry);
                Assert.True(listSv.VerticalOffset > 0);

                for (var i = 0; i < 24; i++)
                {
                    vm1.MoveSelection(-1);
                }

                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(vm1.Entries[0], vm1.SelectedEntry);
                Assert.Equal(0, listSv.VerticalOffset);

                // Clear history after reload must flush SearchBox undo stack (Ctrl+Z cannot recover query).
                var searchBox = (System.Windows.Controls.TextBox)control.FindName("SearchBox");
                searchBox.Focus();
                searchBox.AppendText("reload-clear-query");
                vm1.SearchQuery = "reload-clear-query";
                Assert.True(searchBox.CanUndo);

                vm1.RequestClearCommand.Execute(null);
                vm1.ConfirmClearCommand.Execute(null);
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.Equal(string.Empty, searchBox.Text);
                Assert.False(searchBox.CanUndo);
                Assert.False(searchBox.Undo());
                Assert.Equal(string.Empty, searchBox.Text);

                // Disable and erase after reload must also flush SearchBox undo stack.
                searchBox.AppendText("reload-disable-query");
                vm1.SearchQuery = "reload-disable-query";
                Assert.True(searchBox.CanUndo);

                vm1.RequestDisableCommand.Execute(null);
                vm1.ConfirmDisableCommand.Execute(null);
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.Equal(string.Empty, searchBox.Text);
                Assert.False(searchBox.CanUndo);
                Assert.False(searchBox.Undo());
                Assert.Equal(string.Empty, searchBox.Text);

                // Replace DataContext -> old VM is detached, new VM works cleanly.
                using var vm2 = new ClipboardViewModel(service, new ClipboardHistory());
                vm2.EnableCommand.Execute(null);
                service.Emit("vm2-entry");
                control.DataContext = vm2;
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                searchBox.AppendText("vm2-query");
                vm2.SearchQuery = "vm2-query";
                Assert.True(searchBox.CanUndo);

                vm1.ConfirmClearCommand.Execute(null); // old VM event must not affect control
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal("vm2-query", searchBox.Text);

                vm2.ConfirmDisableCommand.Execute(null);
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(string.Empty, searchBox.Text);
                Assert.False(searchBox.CanUndo);
            }
            finally
            {
                host.Close();
            }
        });
    }

    private static T? FindVisualChild<T>(System.Windows.DependencyObject parent) where T : System.Windows.DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static System.Windows.ResourceDictionary CreateAppResources()
    {
        var rd = new System.Windows.ResourceDictionary();
        foreach (var name in new[] { "Colors", "Spacing", "Dimensions", "Typography", "Controls" })
        {
            rd.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/Moxi;component/Themes/{name}.xaml", UriKind.Absolute),
            });
        }

        rd.Add("BooleanToVisibilityConverter", new System.Windows.Controls.BooleanToVisibilityConverter());
        return rd;
    }
}
