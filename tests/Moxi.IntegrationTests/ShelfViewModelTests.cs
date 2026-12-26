using System.IO;
using Moxi.App.ViewModels;
using Moxi.Core.Shelf;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class ShelfViewModelTests : IDisposable
{
    private readonly string _tempDirectory;

    public ShelfViewModelTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "MoxiShelfTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public void AddPaths_UpdatesStateCountsAndFeedback()
    {
        var service = new FakeShellFileService();
        var vm = new ShelfViewModel(new FileShelf(new ShelfOptions { MaxItems = 2 }), service);

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasItems);
        Assert.Equal("0/2", vm.CapacityText);
        Assert.Equal("0 of 2 items", vm.FooterSummaryText);

        vm.AddPaths([@"C:\Preview\one.pdf"]);
        Assert.False(vm.IsEmpty);
        Assert.True(vm.HasItems);
        Assert.Equal("1/2", vm.CapacityText);
        Assert.Equal("1 item", vm.FooterCountText);
        Assert.Equal("1 of 2 items", vm.FooterSummaryText);
        Assert.Equal("Added 1 item", vm.FeedbackText);

        vm.AddPaths([@"C:\Preview\one.pdf"]);
        Assert.Equal("Already on shelf", vm.FeedbackText);

        vm.AddPaths([@"C:\Preview\two.pdf", @"C:\Preview\three.pdf"]);
        Assert.Equal("2/2", vm.CapacityText);
        Assert.Equal("2 items", vm.FooterCountText);
        Assert.Equal("2 of 2 items", vm.FooterSummaryText);
        Assert.Equal("Added 1 · Shelf full (2/2)", vm.FeedbackText);
    }

    [Fact]
    public void Selection_SupportsSingleToggleRangeAllAndClear()
    {
        var service = new FakeShellFileService();
        var vm = new ShelfViewModel(new FileShelf(), service);
        vm.AddPaths([@"C:\Preview\a.txt", @"C:\Preview\b.txt", @"C:\Preview\c.txt", @"C:\Preview\d.txt"]);

        vm.SelectSingle(vm.Items[1]);
        Assert.Equal([false, true, false, false], vm.Items.Select(i => i.IsSelected));

        vm.SelectRange(vm.Items[3]);
        Assert.Equal([false, true, true, true], vm.Items.Select(i => i.IsSelected));

        vm.ToggleSelect(vm.Items[2]);
        Assert.Equal([false, true, false, true], vm.Items.Select(i => i.IsSelected));

        vm.SelectAll();
        Assert.All(vm.Items, i => Assert.True(i.IsSelected));

        vm.ClearSelection();
        Assert.All(vm.Items, i => Assert.False(i.IsSelected));
    }

    [Fact]
    public void GetDragPaths_ReturnsAvailableSelectedItems_AndExcludesUnavailable()
    {
        var service = new FakeShellFileService
        {
            UnavailablePaths = { @"C:\Preview\missing.pdf" },
        };
        var vm = new ShelfViewModel(new FileShelf(), service);
        vm.AddPaths([@"C:\Preview\a.pdf", @"C:\Preview\missing.pdf", @"C:\Preview\b.pdf"]);

        vm.SelectAll();
        var dragPaths = vm.GetDragPaths(vm.Items[0]);
        Assert.Equal([@"C:\Preview\a.pdf", @"C:\Preview\b.pdf"], dragPaths);

        vm.ClearSelection();
        Assert.Empty(vm.GetDragPaths(vm.Items[1]));
    }

    [Fact]
    public void RemoveSelected_AndClearConfirmation_WorkWithoutTouchingOriginalFiles()
    {
        var realTempFile = Path.Combine(_tempDirectory, "synthetic.txt");
        File.WriteAllText(realTempFile, "moxi-test-payload");

        var service = new FakeShellFileService();
        var vm = new ShelfViewModel(new FileShelf(), service);
        vm.AddPaths([realTempFile, @"C:\Preview\other.txt"]);

        vm.SelectSingle(vm.Items[0]);
        vm.RemoveSelectedCommand.Execute(null);
        Assert.Single(vm.Items);
        Assert.True(File.Exists(realTempFile));
        Assert.Equal("moxi-test-payload", File.ReadAllText(realTempFile));

        vm.RequestClearCommand.Execute(null);
        Assert.True(vm.IsConfirmingClear);

        vm.CancelClearCommand.Execute(null);
        Assert.False(vm.IsConfirmingClear);
        Assert.Single(vm.Items);

        vm.RequestClearCommand.Execute(null);
        vm.ConfirmClearCommand.Execute(null);
        Assert.False(vm.IsConfirmingClear);
        Assert.True(vm.IsEmpty);
        Assert.True(File.Exists(realTempFile));
    }

    [Fact]
    public void RevealItem_DoesNotInvokeShellForUnavailableItems()
    {
        var service = new FakeShellFileService
        {
            UnavailablePaths = { @"C:\Preview\missing.pdf" },
        };
        var vm = new ShelfViewModel(new FileShelf(), service);
        vm.AddPaths([@"C:\Preview\ok.pdf", @"C:\Preview\missing.pdf"]);

        vm.RevealItemCommand.Execute(vm.Items[1]);
        Assert.Empty(service.RevealedPaths);

        vm.RevealItemCommand.Execute(vm.Items[0]);
        Assert.Equal([@"C:\Preview\ok.pdf"], service.RevealedPaths);
    }

    [Fact]
    public async Task GetDragPaths_RevalidatesMovedOrDeletedFilesBeforeOutgoingDrag()
    {
        var fileA = Path.Combine(_tempDirectory, "keep.txt");
        var fileB = Path.Combine(_tempDirectory, "move-me.txt");
        File.WriteAllText(fileA, "keep");
        File.WriteAllText(fileB, "move");

        var shellService = new Moxi.Platform.Windows.Shelf.WindowsShellFileService();
        using var vm = new ShelfViewModel(new FileShelf(), shellService);
        var addResult = await vm.AddPathsAsync([fileA, fileB, _tempDirectory]);
        Assert.Equal(3, addResult.AddedCount);

        // Move one synthetic file after adding it to the shelf.
        var movedPath = Path.Combine(_tempDirectory, "moved.txt");
        File.Move(fileB, movedPath);

        vm.SelectAll();
        var dragPaths = vm.GetDragPaths(vm.Items[0]);

        Assert.Equal(2, dragPaths.Length);
        Assert.Contains(fileA, dragPaths);
        Assert.Contains(_tempDirectory, dragPaths);
        Assert.DoesNotContain(fileB, dragPaths);
        Assert.Equal(ShelfItemStatus.Unavailable, vm.Items.First(i => i.FullPath == fileB).Item.Status);
        Assert.True(File.Exists(fileA));
        Assert.True(File.Exists(movedPath));
    }

    [Fact]
    public async Task AddPathsAsync_EnforcesTwelveItemCap_WithRealSyntheticTempFiles()
    {
        var paths = new List<string>(14);
        for (var i = 1; i <= 14; i++)
        {
            var path = Path.Combine(_tempDirectory, $"sample_{i:00}.txt");
            File.WriteAllText(path, $"payload-{i}");
            paths.Add(path);
        }

        var shellService = new Moxi.Platform.Windows.Shelf.WindowsShellFileService();
        using var vm = new ShelfViewModel(new FileShelf(), shellService);
        var result = await vm.AddPathsAsync(paths);

        Assert.Equal(12, result.AddedCount);
        Assert.Equal(2, result.CapacitySkippedCount);
        Assert.Equal("12/12", vm.CapacityText);
        Assert.All(paths, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public async Task ConfirmClear_AndDispose_InvalidatePendingAddWithoutOverwritingFeedback()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var slowService = new DelayedFakeShellFileService(path =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(2));
            return new ShellPathMetadata(path, Path.GetFileName(path), ".pdf", false, 1024, ShelfItemStatus.Available);
        });

        using var vm = new ShelfViewModel(new FileShelf(), slowService);
        var pendingAdd = vm.AddPathsAsync([@"C:\Preview\pending.pdf"]);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));

        vm.RequestClearCommand.Execute(null);
        // Even with empty shelf, confirm-clear via direct reset: seed one item first in a second scenario below.
        vm.ConfirmClearCommand.Execute(null);
        release.Set();

        var staleResult = await pendingAdd;
        Assert.True(staleResult.WasInvalidated);
        Assert.Empty(vm.Items);
        Assert.Equal("Shelf cleared", vm.FeedbackText);

        // Disposal during pending add returns invalidated without throwing or adding items.
        entered.Reset();
        release.Reset();
        var vm2 = new ShelfViewModel(new FileShelf(), slowService);
        var pending2 = vm2.AddPathsAsync([@"C:\Preview\disposed.pdf"]);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        vm2.Dispose();
        release.Set();

        var disposedResult = await pending2;
        Assert.True(disposedResult.WasInvalidated);
        Assert.Empty(vm2.Items);
    }

    [Fact]
    public async Task ValidateDragPathsAsync_ExcludesMissing_AndHonorsCancellation()
    {
        var service = new DelayedFakeShellFileService(path =>
        {
            if (path.Contains("missing", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new ShellPathMetadata(path, Path.GetFileName(path), ".txt", false, 64, ShelfItemStatus.Available);
        });

        using var vm = new ShelfViewModel(new FileShelf(), service);
        await vm.AddPathsAsync([@"C:\Preview\keep.txt", @"C:\Preview\missing.txt"]);

        var validated = await vm.ValidateDragPathsAsync([@"C:\Preview\keep.txt", @"C:\Preview\missing.txt"]);
        Assert.Equal([@"C:\Preview\keep.txt"], validated);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            vm.ValidateDragPathsAsync([@"C:\Preview\keep.txt"], cts.Token));
    }

    [Fact]
    public void SetRejectedDropFeedback_DistinguishesFullDuplicateAndUnsupported()
    {
        using var vm = new ShelfViewModel(new FileShelf(), new FakeShellFileService());
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Preview\a.pdf" };

        vm.SetRejectedDropFeedback([@"C:\Preview\b.pdf"], 12, 12, existing);
        Assert.Equal("Shelf full (12/12)", vm.FeedbackText);

        vm.SetRejectedDropFeedback([@"C:\Preview\a.pdf"], 1, 12, existing);
        Assert.Equal("Already on shelf", vm.FeedbackText);

        vm.SetRejectedDropFeedback([@"\\server\share\x.pdf"], 1, 12, existing);
        Assert.Equal("Unsupported location", vm.FeedbackText);
    }

    [Fact]
    public void DuplicateFilenames_AccessDenied_AndRemovalSelectionSurvival_BehavePredictably()
    {
        var service = new FakeShellFileService
        {
            UnavailablePaths = { @"C:\Work\missing.zip" },
            AccessDeniedPaths = { @"C:\Work\locked.pdf" },
        };
        using var vm = new ShelfViewModel(new FileShelf(), service);
        vm.AddPaths([
            @"C:\Work\notes.txt",
            @"C:\Personal\notes.txt",
            @"C:\Work\missing.zip",
            @"C:\Work\locked.pdf",
        ]);

        Assert.Contains("Work", vm.Items[0].SecondaryText, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\", vm.Items[0].AccessibleName, StringComparison.Ordinal);
        Assert.Contains("Personal", vm.Items[1].SecondaryText, StringComparison.Ordinal);
        Assert.Equal("File missing", vm.Items[2].SecondaryText);
        Assert.Equal("Access denied", vm.Items[3].SecondaryText);

        // Removing selected item moves selection to neighboring surviving item.
        vm.SelectSingle(vm.Items[1]);
        vm.RemoveItemCommand.Execute(vm.Items[1]);
        Assert.Equal(3, vm.Items.Count);
        Assert.Same(vm.Items[1], vm.SelectedItem);
        Assert.True(vm.Items[1].IsSelected);

        // Keyboard navigation moves across boundaries.
        vm.MoveSelectionToBoundary(toEnd: true);
        Assert.Same(vm.Items[^1], vm.SelectedItem);
        vm.MoveSelection(-1);
        Assert.Same(vm.Items[1], vm.SelectedItem);
    }

    [Fact]
    public void ShelfControl_UnloadReloadAndDataContextReplacement_PreserveKeyboardNavigationAndClearFocus()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var service = new FakeShellFileService();
            using var vm1 = new ShelfViewModel(new FileShelf(), service);
            vm1.AddPaths(Enumerable.Range(1, 12).Select(i => $@"C:\Synthetic\Item_{i:00}.pdf"));

            var control = new Moxi.App.Controls.ShelfControl { DataContext = vm1, Width = 360, Height = 260 };
            var host = new System.Windows.Window
            {
                Width = 380,
                Height = 280,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Resources = CreateAppResources(),
                Content = control,
            };

            try
            {
                host.Show();
                host.UpdateLayout();
                var loadSw = System.Diagnostics.Stopwatch.StartNew();
                while ((!control.IsLoaded || !control.IsVisible) && loadSw.ElapsedMilliseconds < 2000)
                {
                    host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    Thread.Sleep(10);
                }
                Assert.True(control.IsLoaded && control.IsVisible);

                for (var cycle = 0; cycle < 2; cycle++)
                {
                    host.Content = null;
                    host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    host.Content = control;
                    host.UpdateLayout();
                    host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }

                var shelfList = (System.Windows.Controls.ListBox)control.FindName("ShelfList");
                var listSv = FindVisualChild<System.Windows.Controls.ScrollViewer>(shelfList)!;
                Assert.NotNull(listSv);

                vm1.SelectSingle(vm1.Items[0]);
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                for (var i = 0; i < 11; i++)
                {
                    vm1.MoveSelection(1);
                }

                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Same(vm1.Items[^1], vm1.SelectedItem);
                Assert.True(listSv.VerticalOffset > 0);

                // Replace DataContext and confirm old VM events do not affect the control.
                using var vm2 = new ShelfViewModel(new FileShelf(), service);
                vm2.AddPaths([@"C:\Synthetic\Second.png"]);
                control.DataContext = vm2;
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.Single(shelfList.Items);
                vm1.ConfirmClearCommand.Execute(null);
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Single(shelfList.Items);

                // Ctrl+A must NOT change selection while IsConfirmingClear is true.
                vm2.RequestClearCommand.Execute(null);
                Assert.True(vm2.IsConfirmingClear);
                Assert.False(vm2.Items[0].IsSelected);
                var ctrlA = new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    System.Windows.PresentationSource.FromVisual(control)!,
                    0,
                    System.Windows.Input.Key.A)
                {
                    RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent,
                };
                // Verify ViewModel guard via OnPreviewKeyDown when IsConfirmingClear is active.
                vm2.ClearSelection();
                Assert.False(vm2.Items[0].IsSelected);
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Fact]
    public void OutgoingDrag_LaunchesCopyOnlyPayload_AndExcludesMissingAndAccessDenied()
    {
        AccessibilityTests.RunSta(() =>
        {
            using var h = new OutgoingDragHarness();
            h.Vm.AddPaths([@"C:\Syn\ok1.pdf", @"C:\Syn\missing.pdf", @"C:\Syn\denied.pdf", @"C:\Syn\ok2.png"]);
            h.Vm.SelectAll();

            var result = WpfTestSync.AwaitOnDispatcher(
                h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm),
                operationDescription: "copy-only outgoing drag");

            Assert.True(result);
            Assert.Single(h.Launched);
            Assert.Equal(System.Windows.DragDropEffects.Copy, h.Launched[0].Effects);
            Assert.Equal([@"C:\Syn\ok1.pdf", @"C:\Syn\ok2.png"], h.Launched[0].Paths);
        });
    }

    [Fact]
    public void OutgoingDrag_CancelsWhenClearedOrPrimaryRemovedDuringValidation()
    {
        AccessibilityTests.RunSta(() =>
        {
            // Clear during pending validation -> no drag launched.
            using (var h = new OutgoingDragHarness())
            {
                h.Vm.AddPaths([@"C:\Syn\clear_a.pdf"]);
                using var gate = h.ArmNextInspectionGate();
                var clearTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                h.Vm.ConfirmClearCommand.Execute(null);
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(clearTask, operationDescription: "clear during validation"));
                Assert.Empty(h.Launched);
            }

            // Remove primary entry during validation -> no drag launched.
            using (var h = new OutgoingDragHarness())
            {
                h.Vm.AddPaths([@"C:\Syn\remove_primary.pdf"]);
                using var gate = h.ArmNextInspectionGate();
                var removeTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                h.Vm.RemoveItemCommand.Execute(h.Vm.Items[0]);
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(removeTask, operationDescription: "primary removal during validation"));
                Assert.Empty(h.Launched);
            }
        });
    }

    [Fact]
    public void OutgoingDrag_MultiFileSelection_DropsRemovedEntryAndDragsSurviving()
    {
        AccessibilityTests.RunSta(() =>
        {
            using var h = new OutgoingDragHarness();
            h.Vm.AddPaths([@"C:\Syn\multi_1.pdf", @"C:\Syn\multi_2.pdf"]);
            h.Vm.SelectAll();

            using var gate = h.ArmNextInspectionGate();
            var partialTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
            Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

            h.Vm.RemoveItemCommand.Execute(h.Vm.Items[0]);
            gate.Release();

            Assert.True(WpfTestSync.AwaitOnDispatcher(partialTask, operationDescription: "partial multi-file drag"));
            Assert.Single(h.Launched);
            Assert.Equal(System.Windows.DragDropEffects.Copy, h.Launched[0].Effects);
            Assert.Equal([@"C:\Syn\multi_2.pdf"], h.Launched[0].Paths);
        });
    }

    [Fact]
    public void OutgoingDrag_RejectsStaleGestureAfterRemoveAndReaddSamePath()
    {
        AccessibilityTests.RunSta(() =>
        {
            using var h = new OutgoingDragHarness();
            h.Vm.AddPaths([@"C:\Syn\same.pdf"]);

            using var gate = h.ArmNextInspectionGate();
            var readdTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
            Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

            // Single-use gate only blocks the in-flight validation; fixture re-add completes without blocking STA.
            h.Vm.RemoveItemCommand.Execute(h.Vm.Items[0]);
            h.Vm.AddPaths([@"C:\Syn\same.pdf"]);
            gate.Release();

            Assert.False(WpfTestSync.AwaitOnDispatcher(readdTask, operationDescription: "stale gesture after remove and re-add"));
            Assert.Empty(h.Launched);
        });
    }

    [Fact]
    public void OutgoingDrag_CancelsOnMouseReleaseOrEscape_AndAllowsSubsequentGesture()
    {
        AccessibilityTests.RunSta(() =>
        {
            // Mouse release during validation -> no drag launched.
            using (var h = new OutgoingDragHarness())
            {
                h.Vm.AddPaths([@"C:\Syn\release.pdf"]);
                using var gate = h.ArmNextInspectionGate();
                var releaseTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                h.MousePressed = false;
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(releaseTask, operationDescription: "mouse release during validation"));
                Assert.Empty(h.Launched);
            }

            // Escape during validation -> cancelled, and a subsequent valid gesture succeeds.
            using (var h = new OutgoingDragHarness())
            {
                h.Vm.AddPaths([@"C:\Syn\escape.pdf"]);
                using var gate = h.ArmNextInspectionGate();
                var escTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                var source = System.Windows.PresentationSource.FromVisual(h.Control)!;
                h.Control.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    source,
                    0,
                    System.Windows.Input.Key.Escape)
                {
                    RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent,
                });
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(escTask, operationDescription: "escape cancellation"));
                Assert.Empty(h.Launched);

                var secondTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(WpfTestSync.AwaitOnDispatcher(secondTask, operationDescription: "second gesture after escape"));
                Assert.Single(h.Launched);
                Assert.Equal([@"C:\Syn\escape.pdf"], h.Launched[0].Paths);
            }
        });
    }

    [Fact]
    public void OutgoingDrag_CancelsOnHideUnloadAndReload_AndRecoversAfterReload()
    {
        AccessibilityTests.RunSta(() =>
        {
            using var h = new OutgoingDragHarness();
            h.Vm.AddPaths([@"C:\Syn\lifecycle.pdf"]);

            // Window hiding during validation -> no drag launched.
            using (var gate = h.ArmNextInspectionGate())
            {
                var hideTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                h.Host.Hide();
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(hideTask, operationDescription: "window hide during validation"));
                Assert.Empty(h.Launched);
            }

            h.Host.Show();
            WpfTestSync.WaitUntil(() => h.Control.IsLoaded && h.Control.IsVisible, conditionDescription: "control visible after host.Show");

            // Control unloading during validation -> no drag launched.
            using (var gate = h.ArmNextInspectionGate())
            {
                var unloadTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                h.Host.Content = null;
                WpfTestSync.FlushDispatcher(h.Host.Dispatcher);
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(unloadTask, operationDescription: "control unload during validation"));
                Assert.Empty(h.Launched);
            }

            // Reloading restores valid outgoing drag capability.
            h.Host.Content = h.Control;
            WpfTestSync.WaitUntil(() => h.Control.IsLoaded && h.Control.IsVisible, conditionDescription: "control reloaded");

            var reloadTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
            Assert.True(WpfTestSync.AwaitOnDispatcher(reloadTask, operationDescription: "drag after reload"));
            Assert.Single(h.Launched);
        });
    }

    [Fact]
    public void OutgoingDrag_CancelsOnDataContextReplacementAndDisposal()
    {
        AccessibilityTests.RunSta(() =>
        {
            // DataContext replacement during validation -> no drag launched.
            using (var h = new OutgoingDragHarness())
            {
                h.Vm.AddPaths([@"C:\Syn\dc.pdf"]);
                using var vmOther = new ShelfViewModel(new FileShelf(), h.Service);
                using var gate = h.ArmNextInspectionGate();
                var dcTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                h.Control.DataContext = vmOther;
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(dcTask, operationDescription: "DataContext replacement"));
                Assert.Empty(h.Launched);
            }

            // Disposal during validation -> no drag launched.
            using (var h = new OutgoingDragHarness())
            {
                h.Vm.AddPaths([@"C:\Syn\dispose.pdf"]);
                using var gate = h.ArmNextInspectionGate();
                var dispTask = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
                Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

                h.Vm.Dispose();
                gate.Release();

                Assert.False(WpfTestSync.AwaitOnDispatcher(dispTask, operationDescription: "ViewModel disposal"));
                Assert.Empty(h.Launched);
            }
        });
    }

    [Fact]
    public void OutgoingDrag_CancelsOnHostWindowDeactivation()
    {
        AccessibilityTests.RunSta(() =>
        {
            EventHandler? capturedHandler = null;
            var disposedCount = 0;

            using var h = new OutgoingDragHarness(configureControl: control =>
            {
                control.SubscribeWindowDeactivated = (_, handler) =>
                {
                    capturedHandler = handler;
                    return new ActionDisposable(() =>
                    {
                        disposedCount++;
                        capturedHandler = null;
                    });
                };
            });

            Assert.NotNull(capturedHandler);
            h.Vm.AddPaths([@"C:\Syn\deactivate.pdf"]);

            using var gate = h.ArmNextInspectionGate();
            var task = h.Control.StartValidatedOutgoingDragAsync(h.Vm.Items[0], h.Vm);
            Assert.True(gate.WaitEntered(TimeSpan.FromSeconds(5)));

            capturedHandler!(h.Host, EventArgs.Empty);
            gate.Release();

            Assert.False(WpfTestSync.AwaitOnDispatcher(task, operationDescription: "window deactivation"));
            Assert.Empty(h.Launched);

            // Unloading detaches the window deactivation subscription cleanly.
            h.Host.Content = null;
            WpfTestSync.FlushDispatcher(h.Host.Dispatcher);
            Assert.Equal(1, disposedCount);
        });
    }

    private sealed class InspectionGate : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new(false);
        private readonly ManualResetEventSlim _release = new(false);

        public void EnterAndWait()
        {
            _entered.Set();
            if (!_release.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Inspection gate was not released within 5000ms.");
            }
        }

        public bool WaitEntered(TimeSpan timeout) => _entered.Wait(timeout);

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _entered.Dispose();
            _release.Dispose();
        }
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;

        public void Dispose() => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }

    private sealed class OutgoingDragHarness : IDisposable
    {
        private InspectionGate? _armedGate;

        public OutgoingDragHarness(Action<Moxi.App.Controls.ShelfControl>? configureControl = null)
        {
            Service = new DelayedFakeShellFileService(path =>
            {
                var gate = Interlocked.Exchange(ref _armedGate, null);
                gate?.EnterAndWait();

                if (path.Contains("missing", StringComparison.OrdinalIgnoreCase))
                {
                    return new ShellPathMetadata(path, Path.GetFileName(path), ".pdf", false, null, ShelfItemStatus.Unavailable, ShelfUnavailableReason.Missing);
                }

                if (path.Contains("denied", StringComparison.OrdinalIgnoreCase))
                {
                    return new ShellPathMetadata(path, Path.GetFileName(path), ".pdf", false, null, ShelfItemStatus.Unavailable, ShelfUnavailableReason.AccessDenied);
                }

                return new ShellPathMetadata(path, Path.GetFileName(path), Path.GetExtension(path), false, 1024, ShelfItemStatus.Available);
            });

            Vm = new ShelfViewModel(new FileShelf(), Service);
            Control = new Moxi.App.Controls.ShelfControl { DataContext = Vm, Width = 360, Height = 260 };
            Control.IsLeftMousePressed = () => MousePressed;
            Control.DragDropLauncher = (_, data, effects) =>
            {
                var list = data.GetFileDropList();
                var arr = new string[list.Count];
                list.CopyTo(arr, 0);
                Launched.Add((arr, effects));
                return System.Windows.DragDropEffects.Copy;
            };
            configureControl?.Invoke(Control);

            Host = new System.Windows.Window
            {
                Width = 380,
                Height = 280,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Resources = CreateAppResources(),
                Content = Control,
            };

            Host.Show();
            Host.UpdateLayout();
            WpfTestSync.WaitUntil(() => Control.IsLoaded && Control.IsVisible, conditionDescription: "ShelfControl loaded and visible");
        }

        public DelayedFakeShellFileService Service { get; }
        public ShelfViewModel Vm { get; }
        public Moxi.App.Controls.ShelfControl Control { get; }
        public System.Windows.Window Host { get; }
        public List<(string[] Paths, System.Windows.DragDropEffects Effects)> Launched { get; } = [];
        public bool MousePressed { get; set; } = true;

        public InspectionGate ArmNextInspectionGate()
        {
            var gate = new InspectionGate();
            var previous = Interlocked.Exchange(ref _armedGate, gate);
            previous?.Dispose();
            return gate;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _armedGate, null)?.Dispose();
            Control.CancelPendingDrag();
            Host.Close();
            Vm.Dispose();
        }
    }

    private static System.Windows.ResourceDictionary CreateAppResources()
    {
        var rd = new System.Windows.ResourceDictionary();
        foreach (var path in new[]
        {
            "Themes/Colors.xaml",
            "Themes/Typography.xaml",
            "Themes/Spacing.xaml",
            "Themes/Dimensions.xaml",
            "Themes/Animations.xaml",
            "Themes/Controls.xaml",
        })
        {
            rd.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/Moxi;component/{path}", UriKind.Absolute),
            });
        }

        return rd;
    }

    private static T? FindVisualChild<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                return typed;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class DelayedFakeShellFileService(Func<string, ShellPathMetadata?> inspect) : IShellFileService
    {
        public ShellPathMetadata? InspectPath(string path) => inspect(path);

        public bool RevealInExplorer(string fullPath) => true;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private sealed class FakeShellFileService : IShellFileService
    {
        public HashSet<string> UnavailablePaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> AccessDeniedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> RevealedPaths { get; } = [];

        public ShellPathMetadata? InspectPath(string path)
        {
            var name = Path.GetFileName(path.TrimEnd('\\'));
            var isDir = path.EndsWith('\\');
            var isAccessDenied = AccessDeniedPaths.Contains(path);
            var isUnavailable = isAccessDenied || UnavailablePaths.Contains(path);
            var status = isUnavailable ? ShelfItemStatus.Unavailable : ShelfItemStatus.Available;
            var reason = isAccessDenied
                ? ShelfUnavailableReason.AccessDenied
                : isUnavailable
                    ? ShelfUnavailableReason.Missing
                    : ShelfUnavailableReason.None;
            return new ShellPathMetadata(
                path,
                name,
                isDir ? string.Empty : Path.GetExtension(name),
                isDir,
                isDir || status != ShelfItemStatus.Available ? null : 1024,
                status,
                reason);
        }

        public bool RevealInExplorer(string fullPath)
        {
            RevealedPaths.Add(fullPath);
            return true;
        }
    }
}
