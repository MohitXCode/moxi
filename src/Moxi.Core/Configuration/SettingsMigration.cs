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
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Settings JSON root must be an object.");
        }

        var schemaVersion = 0;
        if (TryGetPropertyCaseInsensitive(document.RootElement, "schemaVersion", out var versionElement)
            && versionElement.ValueKind == JsonValueKind.Number
            && versionElement.TryGetInt32(out var parsedVersion))
        {
            schemaVersion = parsedVersion;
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
