using System.IO;
using System.Text.Json;
using Moxi.Core.Notes;

namespace Moxi.Platform.Windows.Notes;

/// <summary>
/// Atomic, DPAPI-protected local file store for Quick Notes.
/// Keeps notes separate from general settings and never logs note contents.
/// Never silently overwrites corrupted or undecryptable storage with an empty collection.
/// </summary>
public sealed class WindowsNoteStore : INoteStore, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly string _filePath;
    private readonly INoteProtector _protector;
    private readonly SemaphoreSlim _ioGate = new(1, 1);

    public WindowsNoteStore(string filePath, INoteProtector? protector = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _protector = protector ?? new DpapiNoteProtector();
    }

    public string FilePath => _filePath;

    public async Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return new NoteLoadResult([]);
            }

            byte[] ciphertext;
            try
            {
                ciphertext = await File.ReadAllBytesAsync(_filePath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new NoteLoadResult([], WasCorrupted: true, ErrorMessage: "Unable to read local notes storage.");
            }

            if (ciphertext.Length == 0)
            {
                var backup = TryBackupCorruptedFile();
                return new NoteLoadResult([], WasCorrupted: true, BackupPath: backup, ErrorMessage: "Notes file was empty or corrupted. A backup was kept.");
            }

            byte[] plaintext;
            try
            {
                plaintext = _protector.Unprotect(ciphertext);
            }
            catch (InvalidOperationException)
            {
                var backup = TryBackupCorruptedFile();
                return new NoteLoadResult([], WasCorrupted: true, BackupPath: backup, ErrorMessage: "Could not decrypt notes storage. Original file preserved.");
            }

            try
            {
                var snapshot = JsonSerializer.Deserialize<NoteStorageSnapshot>(plaintext, JsonOptions);
                if (snapshot is null || snapshot.Version != NoteStorageSnapshot.CurrentVersion || snapshot.Notes is null)
                {
                    var backup = TryBackupCorruptedFile();
                    return new NoteLoadResult([], WasCorrupted: true, BackupPath: backup, ErrorMessage: "Unrecognized notes format. Original file preserved.");
                }

                return new NoteLoadResult(snapshot.Notes);
            }
            catch (JsonException)
            {
                var backup = TryBackupCorruptedFile();
                return new NoteLoadResult([], WasCorrupted: true, BackupPath: backup, ErrorMessage: "Notes storage is corrupted. A backup was kept.");
            }
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notes);

        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var snapshot = new NoteStorageSnapshot
            {
                Version = NoteStorageSnapshot.CurrentVersion,
                Notes = [.. notes],
            };

            var plaintext = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
            // Never fall back to plaintext if protection fails.
            var ciphertext = _protector.Protect(plaintext);

            tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(ciphertext, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, _filePath, overwrite: true);
            tempPath = null;
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup of temp file.
                }
            }

            _ioGate.Release();
        }
    }

    private string? TryBackupCorruptedFile()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            var backupPath = $"{_filePath}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(_filePath, backupPath, overwrite: false);
            return backupPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _ioGate.Dispose();
    }
}
