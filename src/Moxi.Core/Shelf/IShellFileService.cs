namespace Moxi.Core.Shelf;

/// <summary>
/// Lightweight metadata result obtained without reading file contents or accessing network locations.
/// </summary>
public sealed record ShellPathMetadata(
    string NormalizedPath,
    string FileName,
    string Extension,
    bool IsDirectory,
    long? SizeBytes,
    ShelfItemStatus Status,
    ShelfUnavailableReason UnavailableReason = ShelfUnavailableReason.None);

/// <summary>
/// Platform-agnostic shell metadata and Explorer reveal abstraction.
/// </summary>
public interface IShellFileService
{
    /// <summary>
    /// Validates and inspects basic metadata for a local filesystem path without reading contents.
    /// Rejects UNC / network paths without contacting the remote host.
    /// </summary>
    ShellPathMetadata? InspectPath(string path);

    /// <summary>
    /// Opens the containing folder in Windows Explorer with the item selected when available.
    /// </summary>
    bool RevealInExplorer(string fullPath);
}
