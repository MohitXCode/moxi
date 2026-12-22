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

        // Strip newlines/control chars so single-line allowlisted fields cannot inject extra lines.
        var span = value.Trim();
        var sb = new StringBuilder(span.Length);
        foreach (var ch in span)
        {
            if (!char.IsControl(ch))
            {
                sb.Append(ch);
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

    public static (bool AllSucceeded, List<string> FailedNames) DeleteOwnedStoreFiles(
        string primaryFilePath,
        string baseFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseFileName);

        var failed = new List<string>();
        string fullPrimary;
        string? directory;
        try
        {
            fullPrimary = Path.GetFullPath(primaryFilePath);
            directory = Path.GetDirectoryName(fullPrimary);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            failed.Add(baseFileName);
            return (false, failed);
        }

        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return (true, failed);
        }

        if (IsReparsePoint(directory))
        {
            failed.Add(baseFileName);
            return (false, failed);
        }

        var expectedDir = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failed.Add(baseFileName);
            return (false, failed);
        }

        foreach (var file in candidates)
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

            if (!fullFile.StartsWith(expectedDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Path.GetFileName(fullFile);
            if (!IsOwnedArtifactName(name, baseFileName))
            {
                continue;
            }

            if (IsReparsePoint(fullFile))
            {
                failed.Add(name);
                continue;
            }

            try
            {
                File.Delete(fullFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(name);
            }
        }

        return (failed.Count == 0, failed);
    }

    public static long? TryMeasureOwnedStoreBytes(string primaryFilePath, string baseFileName)
    {
        try
        {
            var fullPrimary = Path.GetFullPath(primaryFilePath);
            var directory = Path.GetDirectoryName(fullPrimary);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory) || IsReparsePoint(directory))
            {
                return 0;
            }

            long total = 0;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (!IsOwnedArtifactName(name, baseFileName) || IsReparsePoint(file))
                {
                    continue;
                }

                total += new FileInfo(file).Length;
            }

            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public static bool IsOwnedArtifactName(string fileName, string baseFileName) =>
        string.Equals(fileName, baseFileName, StringComparison.OrdinalIgnoreCase)
        || (fileName.StartsWith(baseFileName + ".", StringComparison.OrdinalIgnoreCase)
            && (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".corrupt.bak", StringComparison.OrdinalIgnoreCase)));
}
