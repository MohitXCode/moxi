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
}
