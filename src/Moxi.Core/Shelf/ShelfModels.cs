namespace Moxi.Core.Shelf;

/// <summary>
/// Availability status of a referenced file or folder on the File Shelf.
/// </summary>
public enum ShelfItemStatus
{
    Available,
    Unavailable,
    UnsupportedLocation,
}

/// <summary>
/// Bounded capacity options for the in-memory File Shelf.
/// </summary>
public sealed record ShelfOptions
{
    public const int DefaultMaxItems = 12;

    public int MaxItems { get; init; } = DefaultMaxItems;
}

/// <summary>
/// Immutable path reference held temporarily in memory by the File Shelf.
/// Never stores file contents.
/// </summary>
public sealed record ShelfItem(
    Guid Id,
    string FullPath,
    string FileName,
    string Extension,
    bool IsDirectory,
    long? SizeBytes,
    ShelfItemStatus Status,
    DateTimeOffset AddedAtUtc)
{
    public bool IsAvailable => Status == ShelfItemStatus.Available;

    public string FormattedSize => IsDirectory
        ? "Folder"
        : SizeBytes is long bytes && bytes >= 0
            ? ShelfSizeFormatter.Format(bytes)
            : string.Empty;
}

/// <summary>
/// Summary of a batch add operation into the File Shelf.
/// </summary>
public sealed record ShelfAddResult(
    int AddedCount,
    int DuplicateCount,
    int RejectedCount,
    int CapacitySkippedCount,
    bool WasInvalidated = false);

/// <summary>
/// Human-readable binary byte size formatter.
/// </summary>
public static class ShelfSizeFormatter
{
    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            return string.Empty;
        }

        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024.0)
        {
            return kb >= 100 ? $"{kb:F0} KB" : $"{kb:F1} KB";
        }

        double mb = kb / 1024.0;
        if (mb < 1024.0)
        {
            return mb >= 100 ? $"{mb:F0} MB" : $"{mb:F1} MB";
        }

        double gb = mb / 1024.0;
        return gb >= 100 ? $"{gb:F0} GB" : $"{gb:F1} GB";
    }
}
