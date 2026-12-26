using System.Diagnostics;
using System.IO;
using Moxi.Core.Shelf;

namespace Moxi.Platform.Windows.Shelf;

/// <summary>
/// Safe local filesystem metadata inspector that never reads file contents,
/// never contacts network/UNC paths, and never hydrates cloud-only placeholders.
/// </summary>
public sealed class WindowsShellFileService : IShellFileService
{
    private const FileAttributes CloudRecallAttributes =
        (FileAttributes)0x00040000 | // FILE_ATTRIBUTE_RECALL_ON_OPEN
        (FileAttributes)0x00400000 | // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
        FileAttributes.Offline;

    public ShellPathMetadata? InspectPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || FileShelf.IsUncOrDevicePath(path))
        {
            return null;
        }

        string normalized;
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                return null;
            }

            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var driveStatus = ClassifyDrive(normalized);
        if (driveStatus != DriveClassification.Local)
        {
            return new ShellPathMetadata(
                normalized,
                GetDisplayName(normalized),
                Path.GetExtension(normalized),
                IsDirectory: false,
                SizeBytes: null,
                Status: driveStatus == DriveClassification.Network
                    ? ShelfItemStatus.UnsupportedLocation
                    : ShelfItemStatus.Unavailable,
                UnavailableReason: driveStatus == DriveClassification.Network
                    ? ShelfUnavailableReason.UnsupportedLocation
                    : ShelfUnavailableReason.Missing);
        }

        try
        {
            if (!File.Exists(normalized) && !Directory.Exists(normalized))
            {
                return new ShellPathMetadata(
                    normalized,
                    GetDisplayName(normalized),
                    Path.GetExtension(normalized),
                    IsDirectory: false,
                    SizeBytes: null,
                    Status: ShelfItemStatus.Unavailable,
                    UnavailableReason: ShelfUnavailableReason.Missing);
            }

            var attrs = File.GetAttributes(normalized);
            var isDirectory = (attrs & FileAttributes.Directory) != 0;
            var fileName = GetDisplayName(normalized);
            var extension = isDirectory ? string.Empty : Path.GetExtension(normalized);

            // Avoid querying size or triggering hydration on cloud-only/offline placeholders.
            long? sizeBytes = null;
            if (!isDirectory && (attrs & CloudRecallAttributes) == 0)
            {
                sizeBytes = new FileInfo(normalized).Length;
            }

            return new ShellPathMetadata(
                normalized,
                fileName,
                extension,
                isDirectory,
                sizeBytes,
                ShelfItemStatus.Available);
        }
        catch (UnauthorizedAccessException)
        {
            return new ShellPathMetadata(
                normalized,
                GetDisplayName(normalized),
                Path.GetExtension(normalized),
                IsDirectory: false,
                SizeBytes: null,
                Status: ShelfItemStatus.Unavailable,
                UnavailableReason: ShelfUnavailableReason.AccessDenied);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            return new ShellPathMetadata(
                normalized,
                GetDisplayName(normalized),
                Path.GetExtension(normalized),
                IsDirectory: false,
                SizeBytes: null,
                Status: ShelfItemStatus.Unavailable,
                UnavailableReason: ShelfUnavailableReason.Missing);
        }
    }

    public bool RevealInExplorer(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || FileShelf.IsUncOrDevicePath(fullPath))
        {
            return false;
        }

        try
        {
            var normalized = Path.GetFullPath(fullPath);
            if (FileShelf.IsUncOrDevicePath(normalized) || ClassifyDrive(normalized) != DriveClassification.Local)
            {
                return false;
            }

            if (!File.Exists(normalized) && !Directory.Exists(normalized))
            {
                return false;
            }

            var startInfo = new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = true,
                Arguments = $"/select,\"{normalized}\"",
            };
            Process.Start(startInfo);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private enum DriveClassification
    {
        Local,
        Network,
        Unknown,
    }

    /// <summary>
    /// Conservatively classifies the drive root before any file existence or attribute checks.
    /// Returns <see cref="DriveClassification.Unknown"/> on disconnected/unready drives or errors
    /// so we avoid touching them unexpectedly.
    /// </summary>
    private static DriveClassification ClassifyDrive(string fullPath)
    {
        try
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
            {
                return DriveClassification.Unknown;
            }

            var drive = new DriveInfo(root);
            return drive.DriveType switch
            {
                DriveType.Network => DriveClassification.Network,
                DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram => drive.IsReady
                    ? DriveClassification.Local
                    : DriveClassification.Unknown,
                _ => DriveClassification.Unknown,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return DriveClassification.Unknown;
        }
    }

    private static string GetDisplayName(string fullPath)
    {
        var trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? fullPath : name;
    }
}
