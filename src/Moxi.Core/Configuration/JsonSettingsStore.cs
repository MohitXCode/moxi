using System.Text.Json;

namespace Moxi.Core.Configuration;

/// <summary>
/// File-backed JSON implementation of <see cref="ISettingsStore"/>.
/// Writes atomically via a temporary file, migrates legacy schemas, refuses to overwrite
/// unsupported future versions, and backs up corrupted files before recovering.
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

    public async Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return new MoxiSettings();
        }

        var json = await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
        try
        {
            return SettingsMigration.DeserializeAndMigrate(json);
        }
        catch (JsonException)
        {
            BackupCorruptFile();
            return new MoxiSettings();
        }
    }

    public async Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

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
                File.Delete(tempPath);
            }
        }
    }

    private void BackupCorruptFile()
    {
        try
        {
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var backupPath = $"{_filePath}.{stamp}.corrupt.bak";
            File.Copy(_filePath, backupPath, overwrite: false);
        }
        catch (IOException)
        {
            // Best-effort backup; caller still recovers to defaults.
        }
    }
}
