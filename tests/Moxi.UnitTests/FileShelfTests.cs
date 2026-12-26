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

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(false, true, false, false)] // Move-only or Link-only source rejected
    [InlineData(false, false, true, false)] // Unsupported drop data rejected
    [InlineData(true, true, true, false)]   // Self-drag rejected
    public void FileDragPolicy_IsEligibleDrop_EnforcesCopyAndFormat(
        bool isSelfDrag,
        bool hasFileDropData,
        bool allowsCopy,
        bool expected)
    {
        Assert.Equal(expected, FileDragPolicy.IsEligibleDrop(isSelfDrag, hasFileDropData, allowsCopy));
    }

    [Fact]
    public void FileDragPolicy_HasPotentiallyEligiblePath_RejectsEmptyDuplicateUncAndFull()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Docs\a.pdf" };

        Assert.False(FileDragPolicy.HasPotentiallyEligiblePath(null, 0, 12, existing));
        Assert.False(FileDragPolicy.HasPotentiallyEligiblePath([], 0, 12, existing));
        Assert.False(FileDragPolicy.HasPotentiallyEligiblePath([@"C:\Docs\a.pdf"], 1, 12, existing));
        Assert.False(FileDragPolicy.HasPotentiallyEligiblePath([@"\\server\share\x.pdf"], 1, 12, existing));
        Assert.False(FileDragPolicy.HasPotentiallyEligiblePath([@"C:\Docs\b.pdf"], 12, 12, existing));
        Assert.True(FileDragPolicy.HasPotentiallyEligiblePath([@"C:\Docs\a.pdf", @"C:\Docs\b.pdf"], 1, 12, existing));
    }

    private enum FakeTab { Home, Media, Clipboard, Shelf }

    [Fact]
    public void FileDragSession_RestoresPreviousTabAndCollapseStateOnCancel()
    {
        var session = new FileDragSession<FakeTab>();

        // 1. Collapsed enter -> leave: restore tab and collapse.
        Assert.True(session.Begin(FakeTab.Home, isCurrentlyExpandedOrExpanding: false));
        Assert.False(session.Begin(FakeTab.Shelf, isCurrentlyExpandedOrExpanding: true));
        var r1 = session.Cancel(isPinned: false);
        Assert.Equal((true, FakeTab.Home, true), r1);

        // 2. Expanded Media enter -> leave: restore Media, stay expanded.
        Assert.True(session.Begin(FakeTab.Media, isCurrentlyExpandedOrExpanding: true));
        var r2 = session.Cancel(isPinned: false);
        Assert.Equal((true, FakeTab.Media, false), r2);

        // 3. Expanded Clipboard enter -> leave: restore Clipboard, stay expanded.
        Assert.True(session.Begin(FakeTab.Clipboard, isCurrentlyExpandedOrExpanding: true));
        var r3 = session.Cancel(isPinned: false);
        Assert.Equal((true, FakeTab.Clipboard, false), r3);

        // 4. Pinned notch enter -> leave: restore previous tab, never collapse.
        Assert.True(session.Begin(FakeTab.Media, isCurrentlyExpandedOrExpanding: false));
        var r4 = session.Cancel(isPinned: true);
        Assert.Equal((true, FakeTab.Media, false), r4);

        // 5. Completed drop clears session without restoring previous tab.
        Assert.True(session.Begin(FakeTab.Clipboard, isCurrentlyExpandedOrExpanding: true));
        session.CompleteDrop();
        Assert.False(session.IsActive);
        Assert.Equal((false, default(FakeTab), false), session.Cancel(isPinned: false));
    }

    [Fact]
    public async Task AddRangeAsync_PreservesDeterministicOrder_AndRespectsBoundedConcurrencyAndCapacity()
    {
        var shelf = new FileShelf(new ShelfOptions { MaxItems = 3 });
        var active = 0;
        var maxObserved = 0;
        var service = new SlowFakeShellFileService(path =>
        {
            var cur = Interlocked.Increment(ref active);
            int prev;
            do
            {
                prev = Volatile.Read(ref maxObserved);
            }
            while (cur > prev && Interlocked.CompareExchange(ref maxObserved, cur, prev) != prev);

            Thread.Sleep(path.EndsWith("1.txt", StringComparison.Ordinal) ? 40 : 5);
            Interlocked.Decrement(ref active);
            return new ShellPathMetadata(path, Path.GetFileName(path), ".txt", false, 100, ShelfItemStatus.Available);
        });

        var result = await shelf.AddRangeAsync(
            [@"C:\Docs\1.txt", @"C:\Docs\2.txt", @"C:\Docs\3.txt", @"C:\Docs\4.txt"],
            service,
            FixedTime,
            maxConcurrency: 2);

        Assert.Equal(3, result.AddedCount);
        Assert.Equal(1, result.CapacitySkippedCount);
        Assert.True(maxObserved <= 2);
        Assert.Equal(["1.txt", "2.txt", "3.txt"], shelf.GetAll().Select(i => i.FileName));
    }

    [Fact]
    public async Task RefreshStatusesAsync_DoesNotRestoreRemovedItems()
    {
        var shelf = new FileShelf();
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);

        var seedService = new FakeShellFileService();
        shelf.AddRange([@"C:\Docs\ephemeral.txt"], seedService, FixedTime);
        var id = shelf.GetAll()[0].Id;

        var slowService = new SlowFakeShellFileService(path =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(2));
            return new ShellPathMetadata(path, "ephemeral.txt", ".txt", false, 512, ShelfItemStatus.Available);
        });

        var refreshTask = shelf.RefreshStatusesAsync(slowService);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        Assert.True(shelf.Remove(id));
        release.Set();

        await refreshTask;
        Assert.Equal(0, shelf.Count);
    }

    [Fact]
    public async Task AddRangeAsync_HonorsCancellationToken()
    {
        var shelf = new FileShelf();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            shelf.AddRangeAsync([@"C:\Docs\a.txt"], new FakeShellFileService(), FixedTime, cancellationToken: cts.Token));
        Assert.Equal(0, shelf.Count);
    }

    [Fact]
    public async Task AddRangeAsync_DiscardsStaleResultsWhenClearedInFlight_AndAllowsSubsequentAdds()
    {
        var shelf = new FileShelf();
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);

        var slowService = new SlowFakeShellFileService(path =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(2));
            return new ShellPathMetadata(path, Path.GetFileName(path), ".pdf", false, 1024, ShelfItemStatus.Available);
        });

        var addTask = shelf.AddRangeAsync([@"C:\Docs\stale.pdf"], slowService, FixedTime);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));

        shelf.Clear();
        release.Set();

        var staleResult = await addTask;
        Assert.True(staleResult.WasInvalidated);
        Assert.Equal(0, staleResult.AddedCount);
        Assert.Equal(0, shelf.Count);

        // New additions after clearing must work normally.
        var afterClear = await shelf.AddRangeAsync([@"C:\Docs\fresh.pdf"], new FakeShellFileService(), FixedTime);
        Assert.False(afterClear.WasInvalidated);
        Assert.Equal(1, afterClear.AddedCount);
        Assert.Equal("fresh.pdf", shelf.GetAll()[0].FileName);
    }

    [Fact]
    public async Task AddRangeAsync_StressRepeatedAddsRemovesAndClears_RemainsConsistent()
    {
        var shelf = new FileShelf(new ShelfOptions { MaxItems = 12 });
        var service = new FakeShellFileService();

        for (var round = 0; round < 50; round++)
        {
            var batch = Enumerable.Range(0, 15).Select(i => $@"C:\Docs\r{round}_f{i}.txt").ToArray();
            var result = await shelf.AddRangeAsync(batch, service, FixedTime);
            Assert.Equal(12, shelf.Count);
            Assert.Equal(3, result.CapacitySkippedCount);

            var firstId = shelf.GetAll()[0].Id;
            Assert.True(shelf.Remove(firstId));
            Assert.Equal(11, shelf.Count);

            shelf.Clear();
            Assert.Equal(0, shelf.Count);
        }
    }

    [Fact]
    public void ShelfFilePresentation_ClassifiesRepresentativeTypes_AndPreservesExtensionsOnTruncation()
    {
        Assert.Equal((ShelfFileCategory.Pdf, "PDF", "PDF document"), ShelfFilePresentation.Classify(".pdf", false));
        Assert.Equal((ShelfFileCategory.Image, "IMG", "PNG image"), ShelfFilePresentation.Classify(".png", false));
        Assert.Equal((ShelfFileCategory.Archive, "ZIP", "ZIP archive"), ShelfFilePresentation.Classify(".zip", false));
        Assert.Equal((ShelfFileCategory.Archive, "ARC", "7Z archive"), ShelfFilePresentation.Classify(".7z", false));
        Assert.Equal((ShelfFileCategory.Document, "DOC", "Document"), ShelfFilePresentation.Classify(".docx", false));
        Assert.Equal((ShelfFileCategory.Spreadsheet, "XLS", "Spreadsheet"), ShelfFilePresentation.Classify(".xlsx", false));
        Assert.Equal((ShelfFileCategory.Presentation, "PPT", "Presentation"), ShelfFilePresentation.Classify(".pptx", false));
        Assert.Equal((ShelfFileCategory.Text, "TXT", "Text document"), ShelfFilePresentation.Classify(".txt", false));
        Assert.Equal((ShelfFileCategory.Code, "CODE", "CS source"), ShelfFilePresentation.Classify(".cs", false));
        Assert.Equal((ShelfFileCategory.Audio, "AUD", "Audio file"), ShelfFilePresentation.Classify(".mp3", false));
        Assert.Equal((ShelfFileCategory.Video, "VID", "Video file"), ShelfFilePresentation.Classify(".mp4", false));
        Assert.Equal((ShelfFileCategory.Folder, "DIR", "Folder"), ShelfFilePresentation.Classify("", true));
        Assert.Equal((ShelfFileCategory.Unknown, "FILE", "File"), ShelfFilePresentation.Classify("", false));

        var (stem, ext) = ShelfFilePresentation.SplitDisplayName("archive.v2.final.pdf", ".pdf", false);
        Assert.Equal("archive.v2.final", stem);
        Assert.Equal(".pdf", ext);

        // Unicode/emoji grapheme-safe truncation preserves extension and never splits surrogate pairs.
        var unicodeName = "日本語_📄_résumé_architecture_review_final.pdf";
        var truncated = ShelfFilePresentation.TruncatePreservingExtension(unicodeName, ".pdf", false, 18);
        Assert.EndsWith("….pdf", truncated, StringComparison.Ordinal);
        Assert.StartsWith("日本語_📄_", truncated, StringComparison.Ordinal);

        Assert.Equal("Work", ShelfFilePresentation.GetParentFolderLabel(@"C:\Users\Synthetic\Work\notes.txt"));
        Assert.Equal(string.Empty, ShelfFilePresentation.GetParentFolderLabel("notes.txt"));
    }

    [Fact]
    public void FileDragPolicy_ClassifyDropPreview_HandlesAllDropStatesWithoutDiskIo()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Docs\existing.pdf" };

        Assert.Equal((false, "Shelf full (12/12)"), FileDragPolicy.ClassifyDropPreview([@"C:\Docs\a.pdf"], 12, 12, existing));
        Assert.Equal((true, "Drop to add"), FileDragPolicy.ClassifyDropPreview(null, 0, 12, existing));
        Assert.Equal((true, "Add 1 file"), FileDragPolicy.ClassifyDropPreview([@"C:\Docs\a.pdf"], 0, 12, existing));
        Assert.Equal((true, "Add 2 files"), FileDragPolicy.ClassifyDropPreview([@"C:\Docs\a.pdf", @"C:\Docs\b.png", @"C:\Docs\c.zip"], 10, 12, existing));
        Assert.Equal((false, "Already on shelf"), FileDragPolicy.ClassifyDropPreview([@"C:\Docs\existing.pdf"], 1, 12, existing));
        Assert.Equal((false, "Unsupported location"), FileDragPolicy.ClassifyDropPreview([@"\\server\share\x.pdf"], 1, 12, existing));
    }

    private sealed class SlowFakeShellFileService(Func<string, ShellPathMetadata?> inspect) : IShellFileService
    {
        public ShellPathMetadata? InspectPath(string path) => inspect(path);

        public bool RevealInExplorer(string fullPath) => true;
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
