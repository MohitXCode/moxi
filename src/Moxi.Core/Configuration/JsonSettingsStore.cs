using System.Text.Json;

namespace Moxi.Core.Configuration;

/// <summary>
/// File-backed JSON implementation of <see cref="ISettingsStore"/>.
/// Writes atomically via a temporary file, migrates legacy schemas, refuses to overwrite
/// unsupported future versions, and backs up corrupted files with collision-resistant names.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _filePath;

    public JsonSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public SettingsLoadState LastLoadState { get; private set; } = SettingsLoadState.DefaultLoaded;

    public async Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            LastLoadState = new SettingsLoadState(SettingsLoadStatus.CreatedDefault);
            return new MoxiSettings();
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastLoadState = new SettingsLoadState(
                SettingsLoadStatus.ReadOnlyAccessError,
                "Settings could not be read. Using temporary defaults in read-only mode.");
            return new MoxiSettings();
        }

        try
        {
            var settings = SettingsMigration.DeserializeAndMigrate(json);
            LastLoadState = SettingsLoadState.DefaultLoaded;
            return settings;
        }
        catch (UnsupportedSettingsSchemaException ex)
        {
            LastLoadState = new SettingsLoadState(
                SettingsLoadStatus.ReadOnlyUnsupportedSchema,
                $"Settings were created by a newer version of Moxi (schema v{ex.FoundVersion}). Using temporary defaults without overwriting your file.");
            return new MoxiSettings();
        }
        catch (JsonException)
        {
            if (TryBackupCorruptFile())
            {
                LastLoadState = new SettingsLoadState(
                    SettingsLoadStatus.RecoveredFromCorruption,
                    "Settings were unreadable. A backup copy was preserved and defaults were loaded.");
            }
            else
            {
                LastLoadState = new SettingsLoadState(
                    SettingsLoadStatus.ReadOnlyBackupFailed,
                    "Settings were unreadable and could not be backed up. Saving is paused to protect your file.");
            }

            return new MoxiSettings();
        }
    }

    public async Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (LastLoadState.IsReadOnly)
        {
            throw new SettingsReadOnlyException(LastLoadState.Message ?? "Settings are in read-only recovery mode.");
        }

        var normalized = SettingsValidator.Normalize(settings);
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, normalized, SerializerOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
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
        }
    }

    private bool TryBackupCorruptFile()
    {
        try
        {
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
            var backupPath = $"{_filePath}.{stamp}-{Guid.NewGuid():N}.corrupt.bak";
            File.Copy(_filePath, backupPath, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
