using System.Globalization;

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
/// Specific reason a shelf item is unavailable or rejected, without exposing raw OS details.
/// </summary>
public enum ShelfUnavailableReason
{
    None,
    Missing,
    AccessDenied,
    UnsupportedLocation,
}

/// <summary>
/// High-level visual category derived strictly from extension or directory flag (never reads file contents).
/// </summary>
public enum ShelfFileCategory
{
    Folder,
    Pdf,
    Image,
    Archive,
    Document,
    Spreadsheet,
    Presentation,
    Text,
    Code,
    Audio,
    Video,
    Unknown,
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
    DateTimeOffset AddedAtUtc,
    ShelfUnavailableReason UnavailableReason = ShelfUnavailableReason.None)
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

/// <summary>
/// Pure, zero-I/O file-type classification, extension-preserving truncation,
/// and minimal parent-folder disambiguation for the File Shelf.
/// </summary>
public static class ShelfFilePresentation
{
    public static (ShelfFileCategory Category, string BadgeText, string TypeLabel) Classify(string? extension, bool isDirectory)
    {
        if (isDirectory)
        {
            return (ShelfFileCategory.Folder, "DIR", "Folder");
        }

        if (string.IsNullOrWhiteSpace(extension))
        {
            return (ShelfFileCategory.Unknown, "FILE", "File");
        }

        var ext = extension.Trim().ToLowerInvariant();
        if (!ext.StartsWith('.'))
        {
            ext = "." + ext;
        }

        var upper = ext.TrimStart('.').ToUpperInvariant();

        return ext switch
        {
            ".pdf" => (ShelfFileCategory.Pdf, "PDF", "PDF document"),
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" or ".svg" or ".ico" or ".tif" or ".tiff" or ".heic" or ".avif"
                => (ShelfFileCategory.Image, "IMG", $"{upper} image"),
            ".zip" => (ShelfFileCategory.Archive, "ZIP", "ZIP archive"),
            ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz"
                => (ShelfFileCategory.Archive, "ARC", $"{upper} archive"),
            ".doc" or ".docx" or ".odt" or ".rtf" or ".pages"
                => (ShelfFileCategory.Document, "DOC", "Document"),
            ".xls" or ".xlsx" or ".ods" or ".csv" or ".tsv"
                => (ShelfFileCategory.Spreadsheet, "XLS", ext is ".csv" or ".tsv" ? $"{upper} table" : "Spreadsheet"),
            ".ppt" or ".pptx" or ".odp" or ".key"
                => (ShelfFileCategory.Presentation, "PPT", "Presentation"),
            ".md" or ".markdown" => (ShelfFileCategory.Text, "TXT", "Markdown document"),
            ".txt" or ".log" or ".ini" or ".cfg" or ".conf"
                => (ShelfFileCategory.Text, "TXT", "Text document"),
            ".cs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".py" or ".go" or ".rs" or ".cpp" or ".c" or ".h" or ".hpp" or ".java" or ".kt" or ".swift" or ".xaml" or ".xml" or ".json" or ".yaml" or ".yml" or ".html" or ".css" or ".scss" or ".sql" or ".ps1" or ".sh" or ".bat"
                => (ShelfFileCategory.Code, "CODE", $"{upper} source"),
            ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" or ".opus" or ".wma"
                => (ShelfFileCategory.Audio, "AUD", "Audio file"),
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" or ".m4v"
                => (ShelfFileCategory.Video, "VID", "Video file"),
            _ => (ShelfFileCategory.Unknown, "FILE", $"{upper} file"),
        };
    }

    /// <summary>
    /// Splits a display name into stem and extension suffix so UI truncation preserves the extension.
    /// Dotfiles without another period (e.g. ".gitignore") keep the whole name as stem.
    /// </summary>
    public static (string Stem, string ExtensionSuffix) SplitDisplayName(string fileName, string? extension, bool isDirectory)
    {
        if (string.IsNullOrEmpty(fileName) || isDirectory || string.IsNullOrEmpty(extension))
        {
            return (fileName ?? string.Empty, string.Empty);
        }

        if (fileName.Length > extension.Length && fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            var stem = fileName[..^extension.Length];
            var ext = fileName[^extension.Length..];
            return (stem, ext);
        }

        return (fileName, string.Empty);
    }

    /// <summary>
    /// Truncates a filename on Unicode grapheme boundaries while preserving the file extension.
    /// </summary>
    public static string TruncatePreservingExtension(string fileName, string? extension, bool isDirectory, int maxGraphemes)
    {
        if (string.IsNullOrEmpty(fileName) || maxGraphemes < 4)
        {
            return fileName ?? string.Empty;
        }

        var (stem, ext) = SplitDisplayName(fileName, extension, isDirectory);
        var totalGraphemes = CountGraphemes(fileName);
        if (totalGraphemes <= maxGraphemes)
        {
            return fileName;
        }

        if (string.IsNullOrEmpty(ext))
        {
            return TakeGraphemes(fileName, maxGraphemes - 1) + "…";
        }

        var extGraphemes = CountGraphemes(ext);
        var stemBudget = maxGraphemes - extGraphemes - 1;
        if (stemBudget < 2)
        {
            return TakeGraphemes(fileName, maxGraphemes - 1) + "…";
        }

        return TakeGraphemes(stem, stemBudget) + "…" + ext;
    }

    /// <summary>
    /// Extracts only the immediate parent directory name for duplicate-filename disambiguation,
    /// avoiding exposing full absolute paths.
    /// </summary>
    public static string GetParentFolderLabel(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return string.Empty;
        }

        var trimmed = fullPath.TrimEnd('\\', '/');
        var lastSep = trimmed.LastIndexOfAny(['\\', '/']);
        if (lastSep <= 0)
        {
            return string.Empty;
        }

        var parentPart = trimmed[..lastSep].TrimEnd('\\', '/');
        var parentSep = parentPart.LastIndexOfAny(['\\', '/']);
        var name = parentSep >= 0 ? parentPart[(parentSep + 1)..] : parentPart;
        return name.EndsWith(':') ? name : name;
    }

    private static int CountGraphemes(string text)
    {
        var count = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            count++;
        }

        return count;
    }

    private static string TakeGraphemes(string text, int count)
    {
        if (count <= 0 || string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var enumerator = StringInfo.GetTextElementEnumerator(text);
        var taken = 0;
        var endIndex = 0;
        while (taken < count && enumerator.MoveNext())
        {
            endIndex = enumerator.ElementIndex + enumerator.GetTextElement().Length;
            taken++;
        }

        return text[..endIndex];
    }
}
