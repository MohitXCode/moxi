namespace Moxi.Core.Clipboard;

/// <summary>
/// Bounded capacity limits for the in-memory clipboard history.
/// </summary>
public sealed record ClipboardOptions
{
    public const int DefaultMaxEntries = 25;
    public const int DefaultMaxEntryCharacters = 16_384;
    public const int DefaultMaxTotalCharacters = 200_000;

    public int MaxEntries { get; init; } = DefaultMaxEntries;

    public int MaxEntryCharacters { get; init; } = DefaultMaxEntryCharacters;

    public int MaxTotalCharacters { get; init; } = DefaultMaxTotalCharacters;
}
