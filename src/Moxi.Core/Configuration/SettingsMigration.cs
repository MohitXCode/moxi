using System.Text.Json;

namespace Moxi.Core.Configuration;

/// <summary>
/// Thrown when a persisted settings file declares a schema version newer than this application supports.
/// Prevents silently overwriting newer user preferences with older defaults.
/// </summary>
public sealed class UnsupportedSettingsSchemaException(int foundVersion, int supportedVersion)
    : InvalidOperationException($"Settings schema version {foundVersion} is newer than supported version {supportedVersion}.")
{
    public int FoundVersion { get; } = foundVersion;

    public int SupportedVersion { get; } = supportedVersion;
}

/// <summary>
/// Thrown when attempting to persist settings while the store is in read-only recovery mode
/// (for example, unsupported future schema or failed corrupt-file backup).
/// </summary>
public sealed class SettingsReadOnlyException(string message) : InvalidOperationException(message);

/// <summary>
/// Describes the outcome of loading local settings storage.
/// </summary>
public enum SettingsLoadStatus
{
    Loaded,
    CreatedDefault,
    RecoveredFromCorruption,
    ReadOnlyUnsupportedSchema,
    ReadOnlyBackupFailed,
    ReadOnlyAccessError,
}

/// <summary>
/// Captures the non-sensitive load state of the settings store for UI feedback and write protection.
/// </summary>
public sealed record SettingsLoadState(SettingsLoadStatus Status, string? Message = null)
{
    public static readonly SettingsLoadState DefaultLoaded = new(SettingsLoadStatus.Loaded);

    public bool IsReadOnly => Status is SettingsLoadStatus.ReadOnlyUnsupportedSchema
        or SettingsLoadStatus.ReadOnlyBackupFailed
        or SettingsLoadStatus.ReadOnlyAccessError;
}

/// <summary>
/// Parses, migrates, and validates raw JSON settings payloads across schema versions.
/// </summary>
public static class SettingsMigration
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static MoxiSettings DeserializeAndMigrate(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new JsonException("Settings JSON content is empty or whitespace.");
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Settings JSON root must be an object.");
        }

        var schemaVersion = 0;
        if (TryGetPropertyCaseInsensitive(document.RootElement, "schemaVersion", out var versionElement))
        {
            if (versionElement.ValueKind == JsonValueKind.Number && versionElement.TryGetInt32(out var parsedVersion))
            {
                schemaVersion = parsedVersion;
            }
            else if (versionElement.ValueKind != JsonValueKind.Null)
            {
                throw new JsonException("Settings schemaVersion must be a valid integer.");
            }
        }

        if (schemaVersion > MoxiSettings.CurrentSchemaVersion)
        {
            throw new UnsupportedSettingsSchemaException(schemaVersion, MoxiSettings.CurrentSchemaVersion);
        }

        var raw = JsonSerializer.Deserialize<MoxiSettings>(json, SerializerOptions) ?? new MoxiSettings();

        // Legacy v0 files (no schemaVersion) migrate transparently to CurrentSchemaVersion while keeping all properties.
        return SettingsValidator.Normalize(raw with { SchemaVersion = MoxiSettings.CurrentSchemaVersion });
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
