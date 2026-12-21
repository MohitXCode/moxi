using Moxi.Core.Shelf;
using Xunit;

namespace Moxi.UnitTests;

public sealed class FileShelfTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AddRange_AddsFilesAndFolders_AndPreventsDuplicates()
    {
        var shelf = new FileShelf();
        var service = new FakeShellFileService();

        var first = shelf.AddRange(
        [
            @"C:\Docs\brief.pdf",
            @"C:\Docs\assets\",
            @"c:\docs\BRIEF.PDF",
        ], service, FixedTime);

        Assert.Equal(2, first.AddedCount);
        Assert.Equal(1, first.DuplicateCount);
        Assert.Equal(0, first.RejectedCount);
        Assert.Equal(0, first.CapacitySkippedCount);
        Assert.Equal(2, shelf.Count);

        var items = shelf.GetAll();
        Assert.Equal("brief.pdf", items[0].FileName);
        Assert.False(items[0].IsDirectory);
        Assert.Equal("assets", items[1].FileName);
        Assert.True(items[1].IsDirectory);
        Assert.Equal("Folder", items[1].FormattedSize);
    }

    [Fact]
    public void AddRange_RejectsUncDeviceAndUnsupportedPaths()
    {
        var shelf = new FileShelf();
        var service = new FakeShellFileService
        {
            UnsupportedPaths = { @"Z:\network-share\secret.txt" },
        };

        var result = shelf.AddRange(
        [
            "",
            "   ",
            @"\\server\share\file.txt",
            @"\\?\C:\Windows\System32",
            @"//server/share/file.txt",
            @"Z:\network-share\secret.txt",
            @"C:\Docs\valid.txt",
        ], service, FixedTime);

        Assert.Equal(1, result.AddedCount);
        Assert.Equal(6, result.RejectedCount);
        Assert.Equal(0, result.DuplicateCount);
        Assert.Equal(1, shelf.Count);
        Assert.Equal(@"C:\Docs\valid.txt", shelf.GetAll()[0].FullPath);
    }

    [Fact]
    public void AddRange_EnforcesMaxCapacityWithPartialAcceptance()
    {
        var shelf = new FileShelf(new ShelfOptions { MaxItems = 3 });
        var service = new FakeShellFileService();

        var result = shelf.AddRange(
        [
            @"C:\Docs\1.txt",
            @"C:\Docs\2.txt",
            @"C:\Docs\3.txt",
            @"C:\Docs\4.txt",
            @"C:\Docs\5.txt",
        ], service, FixedTime);

        Assert.Equal(3, result.AddedCount);
        Assert.Equal(2, result.CapacitySkippedCount);
        Assert.Equal(3, shelf.Count);
    }

    [Fact]
    public void Remove_RemoveMany_AndClear_OnlyRemoveReferences()
    {
        var shelf = new FileShelf();
        var service = new FakeShellFileService();
        shelf.AddRange([@"C:\Docs\a.txt", @"C:\Docs\b.txt", @"C:\Docs\c.txt"], service, FixedTime);

        var items = shelf.GetAll();
        Assert.True(shelf.Remove(items[0].Id));
        Assert.False(shelf.Remove(Guid.NewGuid()));
        Assert.Equal(2, shelf.Count);

        var removed = shelf.RemoveMany([items[1].Id, Guid.NewGuid()]);
        Assert.Equal(1, removed);
        Assert.Equal(1, shelf.Count);

        shelf.Clear();
        Assert.Equal(0, shelf.Count);
    }

    [Fact]
    public void RefreshStatuses_MarksMissingFilesUnavailableWithoutRemoving()
    {
        var shelf = new FileShelf();
        var service = new FakeShellFileService();
        shelf.AddRange([@"C:\Docs\moved.pdf"], service, FixedTime);
        Assert.Equal(ShelfItemStatus.Available, shelf.GetAll()[0].Status);

        service.UnavailablePaths.Add(@"C:\Docs\moved.pdf");
        shelf.RefreshStatuses(service);

        var updated = shelf.GetAll()[0];
        Assert.Equal(ShelfItemStatus.Unavailable, updated.Status);
        Assert.False(updated.IsAvailable);
        Assert.Null(updated.SizeBytes);
    }

    [Theory]
    [InlineData(@"\\server\share\file.txt", true)]
    [InlineData(@"\\.\COM1", true)]
    [InlineData(@"\\?\C:\temp\a.txt", true)]
    [InlineData(@"//server/share/a.txt", true)]
    [InlineData(@"  \\server\share\a.txt", true)]
    [InlineData(@"C:\Users\Public\file.txt", false)]
    public void IsUncOrDevicePath_IdentifiesDisallowedPrefixes(string path, bool expected)
    {
        Assert.Equal(expected, FileShelf.IsUncOrDevicePath(path));
    }

    [Theory]
    [InlineData(-1, "")]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(150 * 1024, "150 KB")]
    [InlineData(2 * 1024 * 1024, "2.0 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3.0 GB")]
    public void ShelfSizeFormatter_FormatsBinarySizes(long bytes, string expected)
    {
        Assert.Equal(expected, ShelfSizeFormatter.Format(bytes));
    }

    private sealed class FakeShellFileService : IShellFileService
    {
        public HashSet<string> UnsupportedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> UnavailablePaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ShellPathMetadata? InspectPath(string path)
        {
            if (UnsupportedPaths.Contains(path))
            {
                return new ShellPathMetadata(path, Path.GetFileName(path), Path.GetExtension(path), false, null, ShelfItemStatus.UnsupportedLocation);
            }

            if (UnavailablePaths.Contains(path))
            {
                return null;
            }

            var isDir = path.EndsWith('\\');
            var name = Path.GetFileName(path.TrimEnd('\\'));
            return new ShellPathMetadata(
                path,
                name,
                isDir ? string.Empty : Path.GetExtension(name),
                isDir,
                isDir ? null : 2048,
                ShelfItemStatus.Available);
        }

        public bool RevealInExplorer(string fullPath) => true;
    }
}
