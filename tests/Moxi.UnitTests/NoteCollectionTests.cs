using Moxi.Core.Notes;
using Xunit;

namespace Moxi.UnitTests;

public sealed class NoteCollectionTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TryCreate_TryUpdate_TitleAndPreview_HandleEmptyUnicodeAndMultiline()
    {
        var collection = new NoteBook();
        var (note, createError) = collection.TryCreate(BaseTime);
        Assert.NotNull(note);
        Assert.Null(createError);
        Assert.Equal("Untitled note", note.Title);
        Assert.Equal(string.Empty, note.Preview);

        var (updated, updateError) = collection.TryUpdate(
            note.Id,
            "\n  🚀 Launch checklist  \n\nVerify DPAPI protection & UTF-8 日本語\nExtra line",
            BaseTime.AddMinutes(1));
        Assert.NotNull(updated);
        Assert.Null(updateError);
        Assert.Equal("🚀 Launch checklist", updated.Title);
        Assert.Equal("Verify DPAPI protection & UTF-8 日本語", updated.Preview);
        Assert.True(updated.CharacterCount > 0);
    }

    [Fact]
    public void Limits_RejectOverMaxNotesAndMaxCharactersWithoutSilentTruncation()
    {
        var collection = new NoteBook(new NoteOptions { MaxNotes = 2, MaxCharactersPerNote = 10 });

        var (n1, _) = collection.TryCreate(BaseTime, "12345");
        var (n2, _) = collection.TryCreate(BaseTime, "67890");
        var (n3, errCount) = collection.TryCreate(BaseTime, "extra");

        Assert.NotNull(n1);
        Assert.NotNull(n2);
        Assert.Null(n3);
        Assert.NotNull(errCount);
        Assert.Equal(2, collection.Count);

        var (tooLong, errChars) = collection.TryUpdate(n1.Id, "12345678901", BaseTime.AddSeconds(5));
        Assert.Null(tooLong);
        Assert.NotNull(errChars);
        Assert.Equal("12345", collection.GetById(n1.Id)!.Content);
    }

    [Fact]
    public void Pinning_Sorting_Delete_AndRestore_OrderCorrectly()
    {
        var collection = new NoteBook();
        var (a, _) = collection.TryCreate(BaseTime, "Alpha");
        var (b, _) = collection.TryCreate(BaseTime.AddMinutes(5), "Beta");
        var (c, _) = collection.TryCreate(BaseTime.AddMinutes(10), "Gamma");

        // Most recent first before pinning.
        Assert.Equal([c!.Id, b!.Id, a!.Id], collection.GetAllSorted().Select(n => n.Id));

        // Pin oldest note; it moves to top.
        collection.TogglePin(a.Id, BaseTime.AddMinutes(1));
        Assert.Equal([a.Id, c.Id, b.Id], collection.GetAllSorted().Select(n => n.Id));

        var snapshot = collection.GetById(b.Id)!;
        Assert.True(collection.Delete(b.Id));
        Assert.Equal(2, collection.Count);

        collection.Restore(snapshot);
        Assert.Equal(3, collection.Count);
        Assert.Equal([a.Id, c.Id, b.Id], collection.GetAllSorted().Select(n => n.Id));
    }

    [Fact]
    public void NoteSearchService_FiltersCaseInsensitivelyAcross100Notes()
    {
        var collection = new NoteBook();
        for (var i = 0; i < 100; i++)
        {
            collection.TryCreate(BaseTime.AddSeconds(i), i == 42 ? "Needle in haystack\nSpecial match" : $"Regular note {i}");
        }

        var results = NoteSearchService.Filter(collection.GetAllSorted(), "NEEDLE");
        Assert.Single(results);
        Assert.Equal("Needle in haystack", results[0].Title);
    }

    [Fact]
    public void NoteTimestampFormatter_FormatsRelativeIntervals()
    {
        Assert.Equal("Just now", NoteTimestampFormatter.FormatRelative(BaseTime, BaseTime.AddSeconds(20)));
        Assert.Equal("12m", NoteTimestampFormatter.FormatRelative(BaseTime, BaseTime.AddMinutes(12)));
        Assert.Equal("3h", NoteTimestampFormatter.FormatRelative(BaseTime, BaseTime.AddHours(3)));
        Assert.Equal("2d", NoteTimestampFormatter.FormatRelative(BaseTime, BaseTime.AddDays(2)));
    }
}
