using Moxi.Core.Clipboard;
using Xunit;

namespace Moxi.UnitTests;

public sealed class ClipboardHistoryTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Add_IgnoresExcludedDisallowedBlankAndOversizedEntries()
    {
        var history = new ClipboardHistory(new ClipboardOptions { MaxEntryCharacters = 10 });

        Assert.Null(history.Add("   \t\n ", BaseTime));
        Assert.Null(history.Add("secret", BaseTime, isExcludedBySource: true));
        Assert.Null(history.Add("secret", BaseTime, canIncludeInHistory: false));
        Assert.Null(history.Add("12345678901", BaseTime));
        Assert.Equal(0, history.Count);
    }

    [Fact]
    public void Add_PromotesDuplicateAndPreservesPinnedState()
    {
        var history = new ClipboardHistory();
        var first = history.Add("alpha", BaseTime)!;
        history.TogglePin(first.Id);
        history.Add("beta", BaseTime.AddMinutes(1));

        var promoted = history.Add("alpha", BaseTime.AddMinutes(2))!;

        Assert.Equal(2, history.Count);
        Assert.True(promoted.IsPinned);
        Assert.Equal("alpha", history.GetAll()[0].Text);
    }

    [Fact]
    public void TrimToLimits_EvictsOldestUnpinnedAndRespectsEntryCap()
    {
        var history = new ClipboardHistory(new ClipboardOptions { MaxEntries = 3 });
        var pinned = history.Add("pinned", BaseTime)!;
        history.TogglePin(pinned.Id);
        history.Add("second", BaseTime.AddSeconds(1));
        history.Add("third", BaseTime.AddSeconds(2));
        history.Add("fourth", BaseTime.AddSeconds(3));

        var all = history.GetAll();
        Assert.Equal(3, all.Count);
        Assert.Contains(all, e => e.Text == "pinned" && e.IsPinned);
        Assert.DoesNotContain(all, e => e.Text == "second");
    }

    [Fact]
    public void TrimToLimits_RespectsTotalCharacterBudget()
    {
        var history = new ClipboardHistory(new ClipboardOptions { MaxEntries = 10, MaxEntryCharacters = 10, MaxTotalCharacters = 12 });
        history.Add("aaaaaa", BaseTime);
        history.Add("bbbbbb", BaseTime.AddSeconds(1));
        history.Add("cccccc", BaseTime.AddSeconds(2));

        Assert.True(history.TotalCharacters <= 12);
        Assert.Equal(2, history.Count);
        Assert.DoesNotContain(history.GetAll(), e => e.Text == "aaaaaa");
    }

    [Fact]
    public void Search_FiltersCaseInsensitivelyAndFloatsPinnedFirst()
    {
        var history = new ClipboardHistory();
        var older = history.Add("dotnet build", BaseTime)!;
        history.TogglePin(older.Id);
        history.Add("DOTNET test", BaseTime.AddMinutes(5));
        history.Add("unrelated note", BaseTime.AddMinutes(6));

        var results = history.Search("dotnet");
        Assert.Equal(2, results.Count);
        Assert.Equal("dotnet build", results[0].Text);
        Assert.Equal("DOTNET test", results[1].Text);
    }

    [Fact]
    public void RemoveAndClear_BehaveCorrectly()
    {
        var history = new ClipboardHistory();
        var p = history.Add("keep", BaseTime)!;
        history.TogglePin(p.Id);
        var u = history.Add("drop", BaseTime.AddSeconds(1))!;

        Assert.True(history.Remove(u.Id));
        Assert.False(history.Remove(Guid.NewGuid()));
        history.Add("temp", BaseTime.AddSeconds(2));

        history.Clear(includePinned: false);
        Assert.Equal(1, history.Count);
        Assert.Equal("keep", history.GetAll()[0].Text);

        history.Clear(includePinned: true);
        Assert.Equal(0, history.Count);
    }

    [Fact]
    public void PreviewText_CollapsesMultilineWhitespaceWithoutMutatingRawText()
    {
        const string raw = "line1\r\n   line2\t\tline3";
        var entry = new ClipboardEntry(Guid.NewGuid(), raw, BaseTime);

        Assert.Equal("line1 line2 line3", entry.PreviewText);
        Assert.Equal(raw, entry.Text);
    }

    [Fact]
    public void EvaluateCanIncludeInHistory_HandlesAllMarkerCasesConservatively()
    {
        // Missing marker -> allow
        Assert.True(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: false, markerData: null));

        // Explicitly permitted (DWORD != 0) -> allow
        using var allowStream = new MemoryStream(BitConverter.GetBytes(1));
        Assert.True(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: true, markerData: allowStream));

        // Explicitly excluded (DWORD == 0) -> reject
        using var denyStream = new MemoryStream(BitConverter.GetBytes(0));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: true, markerData: denyStream));

        // Malformed (<4 bytes) -> reject
        using var shortStream = new MemoryStream([0x01, 0x00]);
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: true, markerData: shortStream));

        // Null marker data when marker is present -> reject
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: true, markerData: null));

        // Unsupported representation (non-Stream) -> reject
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: true, markerData: "1"));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: true, markerData: 1));

        // Unreadable (disposed) stream -> reject
        var disposedStream = new MemoryStream(BitConverter.GetBytes(1));
        disposedStream.Dispose();
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(markerPresent: true, markerData: disposedStream));
    }

    private sealed class ThrowingMarkerStream(Exception exception, bool canRead = true, bool canSeek = true) : Stream
    {
        public override bool CanRead => canRead;

        public override bool CanSeek => canSeek;

        public override bool CanWrite => false;

        public override long Length => throw exception;

        public override long Position
        {
            get => throw exception;
            set => throw exception;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw exception;

        public override long Seek(long offset, SeekOrigin origin) => throw exception;

        public override void SetLength(long value) => throw exception;

        public override void Write(byte[] buffer, int offset, int count) => throw exception;
    }

    private sealed class ChunkedMarkerStream(byte[] payload) : Stream
    {
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset >= payload.Length || count <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(2, Math.Min(count, payload.Length - _offset));
            Array.Copy(payload, _offset, buffer, offset, toCopy);
            _offset += toCopy;
            return toCopy;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void EvaluateCanIncludeInHistory_RejectsExceptionalStreamsSafely()
    {
        using var ioFail = new ThrowingMarkerStream(new IOException("boom"));
        using var notSupported = new ThrowingMarkerStream(new NotSupportedException("nope"));
        using var invalidOp = new ThrowingMarkerStream(new InvalidOperationException("bad state"));
        using var disposed = new ThrowingMarkerStream(new ObjectDisposedException("stream"));
        using var unreadable = new ThrowingMarkerStream(new IOException("unreadable"), canRead: false);

        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, ioFail));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, notSupported));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, invalidOp));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, disposed));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, unreadable));
    }

    [Fact]
    public void EvaluateCanIncludeInHistory_HandlesNonSeekableChunkedAndTruncatedStreams()
    {
        using var allowChunked = new ChunkedMarkerStream(BitConverter.GetBytes(1));
        using var denyChunked = new ChunkedMarkerStream(BitConverter.GetBytes(0));
        using var truncated = new ChunkedMarkerStream([0x01, 0x00]);

        Assert.True(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, allowChunked));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, denyChunked));
        Assert.False(ClipboardContentPolicy.EvaluateCanIncludeInHistory(true, truncated));
    }

    [Fact]
    public void TrimToLimits_WhenAllEntriesPinned_DoesNotEvictPinnedEntries()
    {
        var history = new ClipboardHistory(new ClipboardOptions { MaxEntries = 2 });
        var first = history.Add("p1", BaseTime)!;
        var second = history.Add("p2", BaseTime.AddSeconds(1))!;
        history.TogglePin(first.Id);
        history.TogglePin(second.Id);

        history.Add("p3", BaseTime.AddSeconds(2));

        Assert.Equal(2, history.Count);
        Assert.All(history.GetAll(), static e => Assert.True(e.IsPinned));
        Assert.DoesNotContain(history.GetAll(), static e => e.Text == "p3");
    }

    [Fact]
    public void DisplayPreview_AndAccessibleSummary_TruncateSafelyWithoutMutatingRawText()
    {
        var longText = new string('a', 200);
        var entry = new ClipboardEntry(Guid.NewGuid(), longText, BaseTime);

        Assert.Equal(longText, entry.Text);
        Assert.True(entry.PreviewText.Length <= 97);
        Assert.True(entry.DisplayPreview.Length <= 161);
        Assert.True(entry.AccessibleSummary.Length <= 49);
        Assert.EndsWith("…", entry.AccessibleSummary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("👍🏽")] // Emoji with skin-tone modifier
    [InlineData("👨‍👩‍👧‍👦")] // ZWJ family sequence
    [InlineData("e\u0301")] // Combining acute accent
    [InlineData("नमस्ते")] // Hindi Devanagari cluster
    [InlineData("مرحبا")] // Arabic
    [InlineData("你好世界")] // Chinese
    public void PreviewTruncation_NeverSplitsSurrogatePairsOrGraphemeClusters(string cluster)
    {
        // Repeat cluster so it exceeds the 48-element AccessibleSummary limit.
        var raw = string.Concat(Enumerable.Repeat(cluster, 60));
        var entry = new ClipboardEntry(Guid.NewGuid(), raw, BaseTime);

        Assert.Equal(raw, entry.Text);
        Assert.EndsWith("…", entry.AccessibleSummary, StringComparison.Ordinal);

        // Every UTF-16 char in the truncated summary must be valid (no unpaired surrogates)
        // and the truncated prefix must match whole grapheme clusters of the original text.
        var withoutEllipsis = entry.AccessibleSummary[..^1];
        Assert.StartsWith(withoutEllipsis, raw, StringComparison.Ordinal);
        Assert.Equal(48, new System.Globalization.StringInfo(withoutEllipsis).LengthInTextElements);
        for (var i = 0; i < withoutEllipsis.Length; i++)
        {
            if (char.IsHighSurrogate(withoutEllipsis[i]))
            {
                Assert.True(i + 1 < withoutEllipsis.Length && char.IsLowSurrogate(withoutEllipsis[i + 1]));
            }
        }
    }

    [Fact]
    public void PreviewTruncation_AppendsEllipsisOnlyWhenMeaningfulContentOmitted()
    {
        var exactWithTrailingSpaces = new string('x', 48) + "   \r\n\t  ";
        var entry = new ClipboardEntry(Guid.NewGuid(), exactWithTrailingSpaces, BaseTime);

        Assert.Equal(new string('x', 48), entry.AccessibleSummary);
        Assert.DoesNotContain("…", entry.AccessibleSummary, StringComparison.Ordinal);
    }
}
