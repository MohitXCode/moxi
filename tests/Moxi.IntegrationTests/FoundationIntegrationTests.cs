using System.IO;
using Moxi.Core.Configuration;
using Moxi.Core.Widgets;
using Moxi.Widgets.Calendar;
using Moxi.Widgets.Clipboard;
using Moxi.Widgets.Clock;
using Moxi.Widgets.Media;
using Moxi.Widgets.Monitoring;
using Moxi.Widgets.Notes;
using Moxi.Widgets.Shelf;
using Moxi.Widgets.Timer;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class FoundationIntegrationTests : IDisposable
{
    private readonly string _tempDirectory;

    public FoundationIntegrationTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "MoxiTests", Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public async Task JsonSettingsStore_ReturnsDefaultsWhenFileDoesNotExist()
    {
        var path = Path.Combine(_tempDirectory, "settings.json");
        var store = new JsonSettingsStore(path);

        var settings = await store.LoadAsync();

        Assert.Equal(MoxiSettings.DefaultTheme, settings.Theme);
        Assert.Equal(MoxiSettings.DefaultMonitorMode, settings.MonitorMode);
        Assert.True(settings.RespectReducedMotion);
        Assert.False(settings.CheckForUpdates);
    }

    [Fact]
    public async Task JsonSettingsStore_RoundTripsPersistedSettingsAtomically()
    {
        var path = Path.Combine(_tempDirectory, "nested", "settings.json");
        var store = new JsonSettingsStore(path);
        var expected = new MoxiSettings
        {
            Theme = "Dark",
            MonitorMode = "Active",
            PreferredMonitorDeviceName = @"\\.\DISPLAY2",
            HoverToExpand = false,
            LaunchAtStartup = true,
            RespectReducedMotion = false,
            CheckForUpdates = true,
        };

        await store.SaveAsync(expected);
        var actual = await store.LoadAsync();

        Assert.Equal(expected, actual);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void WidgetRegistry_RegistersBuiltInWidgetsInOrder()
    {
        var registry = new WidgetRegistry(
        [
            new ClockWidgetDescriptor(),
            new MediaWidgetDescriptor(),
            new ClipboardWidgetDescriptor(),
            new ShelfWidgetDescriptor(),
            new NotesWidgetDescriptor(),
            new TimerWidgetDescriptor(),
            new CalendarWidgetDescriptor(),
            new SystemMonitorWidgetDescriptor(),
        ]);

        var all = registry.GetAll();

        Assert.Equal(8, all.Count);
        Assert.Equal(MediaWidgetDescriptor.WidgetId, all[0].Id);
        Assert.Equal(ClockWidgetDescriptor.WidgetId, all[1].Id);
        Assert.Equal(ClipboardWidgetDescriptor.WidgetId, all[2].Id);
        Assert.Equal(ShelfWidgetDescriptor.WidgetId, all[3].Id);
        Assert.Equal(NotesWidgetDescriptor.WidgetId, all[4].Id);
        Assert.Equal(TimerWidgetDescriptor.WidgetId, all[5].Id);
        Assert.Equal(CalendarWidgetDescriptor.WidgetId, all[6].Id);
        Assert.Equal(SystemMonitorWidgetDescriptor.WidgetId, all[7].Id);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
