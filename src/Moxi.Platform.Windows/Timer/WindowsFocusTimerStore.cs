using System.IO;
using System.Text.Json;
using Moxi.Core.Timer;

namespace Moxi.Platform.Windows.Timer;

/// <summary>
/// Atomic versioned JSON store for Focus Timer options, stats, and recovery state.
/// Keeps timer state separate from settings and notes, and preserves corrupted files via backup.
/// </summary>
public sealed class WindowsFocusTimerStore : IFocusTimerStore, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private readonly SemaphoreSlim _ioGate = new(1, 1);

    public WindowsFocusTimerStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public async Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return new FocusTimerLoadResult(null);
            }

            string json;
            try
            {
                json = await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new FocusTimerLoadResult(null, WasCorrupted: true, ErrorMessage: "Unable to read timer storage.");
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                var backup = TryBackupCorruptedFile();
                return new FocusTimerLoadResult(null, WasCorrupted: true, BackupPath: backup, ErrorMessage: "Timer storage was empty. Backup kept.");
            }

            try
            {
                var snapshot = JsonSerializer.Deserialize<FocusTimerSnapshot>(json, JsonOptions);
                if (snapshot is null || snapshot.Version != FocusTimerSnapshot.CurrentVersion)
                {
                    var backup = TryBackupCorruptedFile();
                    return new FocusTimerLoadResult(null, WasCorrupted: true, BackupPath: backup, ErrorMessage: "Unrecognized timer format. Backup kept.");
                }

                return new FocusTimerLoadResult(snapshot);
            }
            catch (JsonException)
            {
                var backup = TryBackupCorruptedFile();
                return new FocusTimerLoadResult(null, WasCorrupted: true, BackupPath: backup, ErrorMessage: "Timer storage is corrupted. Backup kept.");
            }
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
            tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";

            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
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
                    // Best-effort temp cleanup.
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

    public void Dispose() => _ioGate.Dispose();
}
