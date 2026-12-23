using System.Globalization;
using System.Text;
using System.Text.Json;
using Moxi.Core.Notes;

namespace Moxi.Core.Privacy;

public enum DataCategoryId
{
    Preferences,
    Notes,
    Timer,
    Clipboard,
    Shelf,
}

public enum DataStorageKind
{
    PersistentFile,
    MemoryOnly,
}

/// <summary>
/// Non-sensitive summary of an application-owned data category.
/// Never contains note contents, clipboard entries, media metadata, or personal file paths.
/// </summary>
public sealed record DataCategoryInfo(
    DataCategoryId Id,
    string Name,
    string Description,
    DataStorageKind StorageKind,
    string LocationHint,
    long? ApproximateSizeBytes,
    int? ItemCount,
    string StatusText)
{
    public string StorageLabel => StorageKind == DataStorageKind.MemoryOnly ? "Memory-only" : "Local file";

    public string SizeDisplay => ApproximateSizeBytes switch
    {
        null when StorageKind == DataStorageKind.MemoryOnly => "In memory",
        null => "Unavailable",
        0 => "0 B",
        < 1024 => $"{ApproximateSizeBytes.Value} B",
        < 1024 * 1024 => $"{ApproximateSizeBytes.Value / 1024.0:0.0} KB",
        _ => $"{ApproximateSizeBytes.Value / (1024.0 * 1024.0):0.00} MB",
    };
}

/// <summary>
/// Outcome of a data removal, export, or preferences reset operation.
/// </summary>
public sealed record DataManagementResult(
    bool Succeeded,
    bool PartialFailure,
    string Message,
    IReadOnlyList<string>? FailedItems = null,
    bool IsCancelled = false)
{
    public static DataManagementResult Ok(string message) => new(true, false, message);

    public static DataManagementResult Cancelled(string message) => new(false, false, message, IsCancelled: true);

    public static DataManagementResult Fail(string message, bool partial = false, IReadOnlyList<string>? failedItems = null) =>
        new(false, partial, message, failedItems);
}

/// <summary>
/// Allowlisted, strictly non-sensitive fields permitted inside a user-generated Moxi diagnostic report.
/// Contains zero usernames, machine names, absolute paths, clipboard text, note contents,
/// file shelf paths, media metadata, or raw stack traces.
/// </summary>
public sealed record DiagnosticReportInput(
    string AppVersion,
    string BuildConfiguration,
    string WindowsVersion,
    string OsArchitecture,
    string ProcessArchitecture,
    string DotNetVersion,
    string ThemeMode,
    string MonitorMode,
    string ClipboardMonitoringStatus,
    string StartupState,
    bool FullscreenDetectionEnabled,
    string SettingsStoreStatus,
    string NotesStoreStatus,
    string TimerStoreStatus,
    int AssignedShortcutCount,
    int UnavailableShortcutCount,
    double WorkingSetMb,
    double PrivateMemoryMb,
    int HandleCount,
    int ThreadCount,
    DateTimeOffset GeneratedAtUtc);

/// <summary>
/// Builds a transparent, strictly allowlisted plain-text diagnostic report.
/// </summary>
public static class DiagnosticReportBuilder
{
    public static string Build(DiagnosticReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var sb = new StringBuilder(512);
        sb.AppendLine("Moxi Diagnostic Report (Privacy-Safe Allowlist)");
        sb.AppendLine("================================================");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Generated (UTC):         {input.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Application Version:     {SanitizeToken(input.AppVersion)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Build Configuration:     {SanitizeToken(input.BuildConfiguration)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Windows Version:         {SanitizeToken(input.WindowsVersion)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS Architecture:         {SanitizeToken(input.OsArchitecture)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Process Architecture:    {SanitizeToken(input.ProcessArchitecture)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $".NET Runtime:            {SanitizeToken(input.DotNetVersion)}");
        sb.AppendLine();
        sb.AppendLine("Configuration & Capabilities");
        sb.AppendLine("----------------------------");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Theme Mode:              {SanitizeToken(input.ThemeMode)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Monitor Mode:            {SanitizeToken(input.MonitorMode)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Clipboard Monitoring:    {SanitizeToken(input.ClipboardMonitoringStatus)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Startup Registration:    {SanitizeToken(input.StartupState)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Fullscreen Suppression:  {(input.FullscreenDetectionEnabled ? "Enabled" : "Disabled")}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Shortcuts Assigned:      {input.AssignedShortcutCount} (Unavailable: {input.UnavailableShortcutCount})");
        sb.AppendLine();
        sb.AppendLine("Local Storage Health");
        sb.AppendLine("--------------------");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Settings Store:          {SanitizeToken(input.SettingsStoreStatus)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Quick Notes Store:       {SanitizeToken(input.NotesStoreStatus)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Focus Timer Store:       {SanitizeToken(input.TimerStoreStatus)}");
        sb.AppendLine();
        sb.AppendLine("Process Resources");
        sb.AppendLine("-----------------");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Working Set:             {input.WorkingSetMb:0.0} MB");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Private Memory:          {input.PrivateMemoryMb:0.0} MB");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Handle Count:            {input.HandleCount}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Thread Count:            {input.ThreadCount}");
        sb.AppendLine();
        sb.AppendLine("Excluded: usernames, machine names, absolute paths, clipboard entries, notes, shelf paths, media metadata, credentials.");
        return sb.ToString();
    }

    private static string SanitizeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Unknown";
        }

        // Strip newlines/control chars and reject path-like separators so dynamic providers cannot leak paths.
        var span = value.Trim();
        var sb = new StringBuilder(Math.Min(span.Length, 64));
        foreach (var ch in span)
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            if (ch is '\\' or '/' or ':')
            {
                return "[Redacted]";
            }

            sb.Append(ch);
            if (sb.Length >= 64)
            {
                break;
            }
        }

        return sb.Length == 0 ? "Unknown" : sb.ToString();
    }
}

/// <summary>
/// Exports Quick Notes to UTF-8 Markdown or JSON without modifying the original store.
/// </summary>
public static class NotesExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string ToMarkdown(IReadOnlyList<Note> notes, DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(notes);

        var sb = new StringBuilder();
        sb.AppendLine("# Moxi Quick Notes Export");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Exported (UTC): {exportedAtUtc:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Total notes: {notes.Count}");
        sb.AppendLine();

        for (var i = 0; i < notes.Count; i++)
        {
            var note = notes[i];
            sb.AppendLine("---");
            sb.AppendLine();
            var pinnedBadge = note.IsPinned ? " [Pinned]" : string.Empty;
            sb.AppendLine(CultureInfo.InvariantCulture, $"## {note.Title}{pinnedBadge}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"_Updated (UTC): {note.UpdatedAtUtc:yyyy-MM-dd HH:mm:ss}Z_");
            sb.AppendLine();
            sb.AppendLine(note.Content);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string ToJson(IReadOnlyList<Note> notes, DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(notes);

        var payload = new
        {
            exportedAtUtc,
            count = notes.Count,
            notes,
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }
}

/// <summary>
/// Safe, allowlisted, reparse-point-aware file cleanup for Moxi-owned local storage artifacts.
/// Never recursively deletes directories, never follows junctions/symlinks, and never deletes
/// arbitrary paths outside the expected parent directory.
/// </summary>
public static class SafeFileCleanup
{
    public static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return false;
            }

            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Conservative: treat unreadable attributes as unsafe to traverse/delete.
            return true;
        }
    }

    public static bool HasReparsePointInHierarchy(string path, string? stopAtAncestor = null)
    {
        try
        {
            var current = Path.GetFullPath(path);
            var stopFull = string.IsNullOrWhiteSpace(stopAtAncestor)
                ? null
                : Path.GetFullPath(stopAtAncestor).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            while (!string.IsNullOrEmpty(current))
            {
                if (IsReparsePoint(current))
                {
                    return true;
                }

                var normalizedCurrent = current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (stopFull is not null && string.Equals(normalizedCurrent, stopFull, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = parent;
            }

            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }

    public static (bool AllSucceeded, bool PrimaryDeletedOrAbsent, List<string> FailedNames) DeleteOwnedStoreFiles(
        string primaryFilePath,
        string baseFileName,
        string? expectedStorageRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseFileName);

        var failed = new List<string>();
        if (!TryResolveOwnedDirectory(primaryFilePath, baseFileName, expectedStorageRoot, out var fullPrimary, out var directory))
        {
            failed.Add(baseFileName);
            return (false, false, failed);
        }

        if (!Directory.Exists(directory))
        {
            return (true, true, failed);
        }

        if (HasReparsePointInHierarchy(directory, expectedStorageRoot))
        {
            failed.Add(baseFileName);
            return (false, false, failed);
        }

        var expectedDir = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        List<string> ownedFiles;
        try
        {
            ownedFiles = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .Where(f =>
                {
                    try
                    {
                        var full = Path.GetFullPath(f);
                        return full.StartsWith(expectedDir, StringComparison.OrdinalIgnoreCase)
                            && IsOwnedArtifactName(Path.GetFileName(full), baseFileName);
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        return false;
                    }
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failed.Add(baseFileName);
            return (false, false, failed);
        }

        // Delete the primary store file first; if it fails, abort before touching any backup files.
        var primaryExists = File.Exists(fullPrimary);
        if (primaryExists)
        {
            if (IsReparsePoint(fullPrimary))
            {
                failed.Add(baseFileName);
                return (false, false, failed);
            }

            try
            {
                File.Delete(fullPrimary);
            }
            catch (FileNotFoundException)
            {
                // Disappeared concurrently; primary is absent.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(baseFileName);
                return (false, false, failed);
            }
        }

        foreach (var file in ownedFiles)
        {
            string fullFile;
            try
            {
                fullFile = Path.GetFullPath(file);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (string.Equals(fullFile, fullPrimary, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Path.GetFileName(fullFile);
            if (IsReparsePoint(fullFile))
            {
                failed.Add(name);
                continue;
            }

            try
            {
                File.Delete(fullFile);
            }
            catch (FileNotFoundException)
            {
                // File disappeared between enumeration and deletion.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(name);
            }
        }

        return (failed.Count == 0, true, failed);
    }

    public static long? TryMeasureOwnedStoreBytes(
        string primaryFilePath,
        string baseFileName,
        string? expectedStorageRoot = null)
    {
        try
        {
            if (!TryResolveOwnedDirectory(primaryFilePath, baseFileName, expectedStorageRoot, out _, out var directory))
            {
                return null;
            }

            if (!Directory.Exists(directory))
            {
                return 0;
            }

            if (HasReparsePointInHierarchy(directory, expectedStorageRoot))
            {
                return null;
            }

            var expectedDir = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var full = Path.GetFullPath(file);
                if (!full.StartsWith(expectedDir, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Path.GetFileName(full);
                if (!IsOwnedArtifactName(name, baseFileName) || IsReparsePoint(full))
                {
                    continue;
                }

                try
                {
                    total += new FileInfo(full).Length;
                }
                catch (FileNotFoundException)
                {
                    // Concurrent deletion of temp file; skip without failing measurement.
                }
            }

            return total;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool TryResolveOwnedDirectory(
        string primaryFilePath,
        string baseFileName,
        string? expectedStorageRoot,
        out string fullPrimary,
        out string directory)
    {
        fullPrimary = string.Empty;
        directory = string.Empty;

        try
        {
            if (!Path.IsPathRooted(primaryFilePath))
            {
                return false;
            }

            fullPrimary = Path.GetFullPath(primaryFilePath);
            if (!string.Equals(Path.GetFileName(fullPrimary), baseFileName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var dir = Path.GetDirectoryName(fullPrimary);
            if (string.IsNullOrEmpty(dir))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(expectedStorageRoot))
            {
                var rootFull = Path.GetFullPath(expectedStorageRoot)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var dirNorm = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var insideRoot = string.Equals(dirNorm, rootFull, StringComparison.OrdinalIgnoreCase)
                    || dirNorm.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                if (!insideRoot)
                {
                    return false;
                }
            }

            directory = dir;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Strictly matches only Moxi-owned store artifact names:
    /// 1) Exact primary name (e.g. notes.dat)
    /// 2) GUID temp file: &lt;base&gt;.&lt;32-hex&gt;.tmp
    /// 3) Store backup: &lt;base&gt;.corrupt-&lt;14-digits&gt;.bak
    /// 4) Settings backup: &lt;base&gt;.&lt;14..20-digits&gt;-&lt;32-hex&gt;.corrupt.bak
    /// </summary>
    public static bool IsOwnedArtifactName(string fileName, string baseFileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(baseFileName))
        {
            return false;
        }

        if (string.Equals(fileName, baseFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!fileName.StartsWith(baseFileName + ".", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = fileName.AsSpan(baseFileName.Length + 1);

        // <32-hex>.tmp
        if (suffix.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            var token = suffix[..^4];
            return IsHexToken(token, 32);
        }

        // corrupt-<14-digits>.bak
        if (suffix.StartsWith("corrupt-", StringComparison.OrdinalIgnoreCase)
            && suffix.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
        {
            var digits = suffix.Slice(8, suffix.Length - 12);
            return IsDigitToken(digits, 14, 20);
        }

        // <14..20-digits>-<32-hex>.corrupt.bak
        if (suffix.EndsWith(".corrupt.bak", StringComparison.OrdinalIgnoreCase))
        {
            var core = suffix[..^12];
            var dash = core.IndexOf('-');
            if (dash <= 0)
            {
                return false;
            }

            var digits = core[..dash];
            var guid = core[(dash + 1)..];
            return IsDigitToken(digits, 14, 20) && IsHexToken(guid, 32);
        }

        return false;
    }

    private static bool IsHexToken(ReadOnlySpan<char> span, int exactLength)
    {
        if (span.Length != exactLength)
        {
            return false;
        }

        foreach (var ch in span)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDigitToken(ReadOnlySpan<char> span, int minLength, int maxLength)
    {
        if (span.Length < minLength || span.Length > maxLength)
        {
            return false;
        }

        foreach (var ch in span)
        {
            if (ch < '0' || ch > '9')
            {
                return false;
            }
        }

        return true;
    }
}
