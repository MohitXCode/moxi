using System.IO;
using Moxi.App.ViewModels;
using Moxi.Core.Shelf;
using Xunit;

namespace Moxi.IntegrationTests;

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

        vm.AddPaths([@"C:\Preview\one.pdf"]);
        Assert.False(vm.IsEmpty);
        Assert.True(vm.HasItems);
        Assert.Equal("1/2", vm.CapacityText);
        Assert.Equal("1 item", vm.FooterCountText);
        Assert.Equal("Added 1 item", vm.FeedbackText);

        vm.AddPaths([@"C:\Preview\one.pdf"]);
        Assert.Equal("Already on shelf", vm.FeedbackText);

        vm.AddPaths([@"C:\Preview\two.pdf", @"C:\Preview\three.pdf"]);
        Assert.Equal("2/2", vm.CapacityText);
        Assert.Equal("2 items", vm.FooterCountText);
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

        public List<string> RevealedPaths { get; } = [];

        public ShellPathMetadata? InspectPath(string path)
        {
            var name = Path.GetFileName(path.TrimEnd('\\'));
            var isDir = path.EndsWith('\\');
            var status = UnavailablePaths.Contains(path) ? ShelfItemStatus.Unavailable : ShelfItemStatus.Available;
            return new ShellPathMetadata(
                path,
                name,
                isDir ? string.Empty : Path.GetExtension(name),
                isDir,
                isDir || status != ShelfItemStatus.Available ? null : 1024,
                status);
        }

        public bool RevealInExplorer(string fullPath)
        {
            RevealedPaths.Add(fullPath);
            return true;
        }
    }
}
