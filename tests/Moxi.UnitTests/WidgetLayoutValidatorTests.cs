using Moxi.Core.Configuration;
using Moxi.Core.Widgets;
using Xunit;

namespace Moxi.UnitTests;

public sealed class WidgetLayoutValidatorTests
{
    [Fact]
    public void Normalize_NullOrEmpty_ReturnsDefaultLayoutWithHomeFirst()
    {
        var result = WidgetLayoutValidator.Normalize(null);

        Assert.Equal(WidgetLayoutSettings.DefaultEntries.Count, result.Entries.Count);
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, result.Entries[0].WidgetId);
        Assert.Equal(WidgetPlacement.Primary, result.Entries[0].Placement);
        Assert.Equal(4, WidgetLayoutValidator.GetGroup(result, WidgetPlacement.Primary).Count);
        Assert.Equal(4, WidgetLayoutValidator.GetGroup(result, WidgetPlacement.More).Count);
        Assert.Empty(WidgetLayoutValidator.GetGroup(result, WidgetPlacement.Hidden));
        Assert.Equal(WidgetLayoutSettings.AutomaticDefaultWidget, result.DefaultWidgetId);
        Assert.True(result.AutoShowActiveMedia);
    }

    [Fact]
    public void Normalize_DeduplicatesDropsUnknownRestoresHomeAndDemotesExcessPrimary()
    {
        var messy = new WidgetLayoutSettings
        {
            Entries =
            [
                new("moxi.unknown", WidgetPlacement.Primary, 0),
                new(WidgetLayoutSettings.MediaWidgetId, WidgetPlacement.Primary, 1),
                new(WidgetLayoutSettings.MediaWidgetId, WidgetPlacement.Hidden, 2),
                new(WidgetLayoutSettings.NotesWidgetId, WidgetPlacement.Primary, 3),
                new(WidgetLayoutSettings.TimerWidgetId, WidgetPlacement.Primary, 4),
                new(WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Primary, 5),
                new(WidgetLayoutSettings.ShelfWidgetId, WidgetPlacement.Primary, 6),
                // Missing Home, Clipboard, Monitor
            ],
            DefaultWidgetId = WidgetLayoutSettings.ClipboardWidgetId, // Sensitive - must not auto-open
        };

        var result = WidgetLayoutValidator.Normalize(messy);

        Assert.Equal(WidgetLayoutSettings.DefaultEntries.Count, result.Entries.Count);
        Assert.DoesNotContain(result.Entries, e => e.WidgetId == "moxi.unknown");
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, result.Entries[0].WidgetId);
        Assert.Equal(WidgetPlacement.Primary, result.Entries[0].Placement);
        Assert.Equal(WidgetLayoutSettings.MaxPrimaryWidgets, WidgetLayoutValidator.GetGroup(result, WidgetPlacement.Primary).Count);
        Assert.Equal(WidgetPlacement.Primary, WidgetLayoutValidator.GetPlacement(result, WidgetLayoutSettings.MediaWidgetId));
        Assert.Equal(WidgetPlacement.More, WidgetLayoutValidator.GetPlacement(result, WidgetLayoutSettings.CalendarWidgetId));
        Assert.Equal(WidgetLayoutSettings.AutomaticDefaultWidget, result.DefaultWidgetId);

        // Idempotent
        Assert.Equal(result, WidgetLayoutValidator.Normalize(result));
    }

    [Fact]
    public void Normalize_CannotHideHome()
    {
        var layout = new WidgetLayoutSettings
        {
            Entries =
            [
                new(WidgetLayoutSettings.HomeWidgetId, WidgetPlacement.Hidden, 0),
            ],
        };

        var result = WidgetLayoutValidator.Normalize(layout);
        Assert.Equal(WidgetPlacement.Primary, WidgetLayoutValidator.GetPlacement(result, WidgetLayoutSettings.HomeWidgetId));
    }

    [Fact]
    public void TryMoveToPlacement_EnforcesMaxPrimaryAndNeverEvicts()
    {
        var layout = new WidgetLayoutSettings();

        var (outcome, unchanged) = WidgetNavigationPolicy.TryMoveToPlacement(
            layout, WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Primary);

        Assert.Equal(WidgetNavigationPolicy.MoveOutcome.PrimaryFull, outcome);
        Assert.Equal(WidgetLayoutSettings.MaxPrimaryWidgets, WidgetLayoutValidator.GetGroup(unchanged, WidgetPlacement.Primary).Count);

        var (hideOutcome, afterHide) = WidgetNavigationPolicy.TryMoveToPlacement(
            layout, WidgetLayoutSettings.TimerWidgetId, WidgetPlacement.Hidden);
        Assert.Equal(WidgetNavigationPolicy.MoveOutcome.Applied, hideOutcome);

        var (promoteOutcome, afterPromote) = WidgetNavigationPolicy.TryMoveToPlacement(
            afterHide, WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Primary);
        Assert.Equal(WidgetNavigationPolicy.MoveOutcome.Applied, promoteOutcome);
        Assert.Equal(WidgetPlacement.Primary, WidgetLayoutValidator.GetPlacement(afterPromote, WidgetLayoutSettings.CalendarWidgetId));
    }

    [Fact]
    public void CanAutoSwitchToMedia_RespectsPreferenceVisibilityAndFocus()
    {
        var layout = new WidgetLayoutSettings();
        Assert.True(WidgetNavigationPolicy.CanAutoSwitchToMedia(layout, true, WidgetLayoutSettings.HomeWidgetId, false, false));
        Assert.False(WidgetNavigationPolicy.CanAutoSwitchToMedia(layout, true, WidgetLayoutSettings.NotesWidgetId, false, false));
        Assert.False(WidgetNavigationPolicy.CanAutoSwitchToMedia(layout, true, WidgetLayoutSettings.HomeWidgetId, true, false));
        Assert.False(WidgetNavigationPolicy.CanAutoSwitchToMedia(layout, true, WidgetLayoutSettings.HomeWidgetId, false, true));
        Assert.False(WidgetNavigationPolicy.CanAutoSwitchToMedia(layout with { AutoShowActiveMedia = false }, true, WidgetLayoutSettings.HomeWidgetId, false, false));

        var (_, hiddenMedia) = WidgetNavigationPolicy.TryMoveToPlacement(layout, WidgetLayoutSettings.MediaWidgetId, WidgetPlacement.Hidden);
        Assert.False(WidgetNavigationPolicy.CanAutoSwitchToMedia(hiddenMedia, true, WidgetLayoutSettings.HomeWidgetId, false, false));
    }

    [Fact]
    public void ResolveDefaultAndFallback_NeverOpenSensitiveOrHiddenWidgets()
    {
        var layout = new WidgetLayoutSettings { DefaultWidgetId = WidgetLayoutSettings.CalendarWidgetId };
        Assert.Equal(WidgetLayoutSettings.CalendarWidgetId, WidgetNavigationPolicy.ResolveDefaultWidgetId(layout, hasActiveMedia: true));

        var (_, hiddenCalendar) = WidgetNavigationPolicy.TryMoveToPlacement(layout, WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Hidden);
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, WidgetNavigationPolicy.ResolveFallbackWhenHidden(hiddenCalendar, WidgetLayoutSettings.CalendarWidgetId));
        Assert.Equal(WidgetLayoutSettings.MediaWidgetId, WidgetNavigationPolicy.ResolveDefaultWidgetId(hiddenCalendar, hasActiveMedia: true));

        var sensitive = new WidgetLayoutSettings { DefaultWidgetId = WidgetLayoutSettings.ClipboardWidgetId };
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, WidgetNavigationPolicy.ResolveDefaultWidgetId(sensitive, hasActiveMedia: false));
    }

    [Fact]
    public void SettingsValidator_MigratesV2SettingsToV3WithDefaultWidgets()
    {
        var v2 = new MoxiSettings
        {
            SchemaVersion = 2,
            Theme = "Dark",
            HoverDelayMs = 200,
        };

        var migrated = SettingsValidator.Normalize(v2);

        Assert.Equal(MoxiSettings.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.Equal("Dark", migrated.Theme);
        Assert.Equal(200, migrated.HoverDelayMs);
        Assert.Equal(8, migrated.Widgets.Entries.Count);
    }
}
