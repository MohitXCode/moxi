using System.Text.Json;
using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.UnitTests;

public sealed class SettingsMigrationTests
{
    [Fact]
    public void DeserializeAndMigrate_LegacyJsonWithoutSchemaVersion_PreservesValuesAndMigrates()
    {
        const string legacyJson = """
            {
              "theme": "Dark",
              "hoverToExpand": false,
              "calendarFirstDayOfWeek": "Monday",
              "calendarShowWeekNumbers": true
            }
            """;

        var migrated = SettingsMigration.DeserializeAndMigrate(legacyJson);

        Assert.Equal(MoxiSettings.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.Equal("Dark", migrated.Theme);
        Assert.False(migrated.HoverToExpand);
        Assert.Equal(MoxiSettings.DefaultHoverDelayMs, migrated.HoverDelayMs);
        Assert.Equal(MoxiSettings.DefaultCollapseDelayMs, migrated.CollapseDelayMs);
        Assert.Equal("Monday", migrated.CalendarFirstDayOfWeek);
        Assert.True(migrated.CalendarShowWeekNumbers);
    }

    [Fact]
    public void DeserializeAndMigrate_ClampsOutOfRangeDelaysAndInvalidEnums()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "theme": "NeonPurple",
              "monitorMode": "Mars",
              "hoverDelayMs": -50,
              "collapseDelayMs": 99999,
              "calendarFirstDayOfWeek": "Wednesday"
            }
            """;

        var settings = SettingsMigration.DeserializeAndMigrate(json);

        Assert.Equal(MoxiSettings.DefaultTheme, settings.Theme);
        Assert.Equal(MoxiSettings.DefaultMonitorMode, settings.MonitorMode);
        Assert.Equal(MoxiSettings.MinHoverDelayMs, settings.HoverDelayMs);
        Assert.Equal(MoxiSettings.MaxCollapseDelayMs, settings.CollapseDelayMs);
        Assert.Equal("System", settings.CalendarFirstDayOfWeek);
    }

    [Fact]
    public void DeserializeAndMigrate_RejectsFutureUnsupportedSchemaVersion()
    {
        const string futureJson = """{ "schemaVersion": 99, "hoverToExpand": false }""";

        var ex = Assert.Throws<UnsupportedSettingsSchemaException>(() => SettingsMigration.DeserializeAndMigrate(futureJson));
        Assert.Equal(99, ex.FoundVersion);
        Assert.Equal(MoxiSettings.CurrentSchemaVersion, ex.SupportedVersion);
    }

    [Fact]
    public void DeserializeAndMigrate_RejectsNonObjectRoot()
    {
        Assert.Throws<JsonException>(() => SettingsMigration.DeserializeAndMigrate("[]"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    [InlineData("""{ "schemaVersion": "invalid" }""")]
    public void DeserializeAndMigrate_RejectsEmptyWhitespaceAndInvalidSchemaVersion(string input)
    {
        Assert.Throws<JsonException>(() => SettingsMigration.DeserializeAndMigrate(input));
    }
}
