using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class AccessibilityTests
{
    [Fact]
    public void ThemeService_ApplyHighContrastBrushes_MapsNotchAndSettingsToSystemColors()
    {
        var dict = new ResourceDictionary();
        ThemeService.ApplyHighContrastBrushes(dict);

        Assert.Equal(SystemColors.WindowColor, ((SolidColorBrush)dict["MoxiBackgroundBrush"]).Color);
        Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)dict["MoxiPrimaryTextBrush"]).Color);
        Assert.Equal(SystemColors.HighlightColor, ((SolidColorBrush)dict["MoxiAccentBrush"]).Color);
        Assert.Equal(SystemColors.WindowColor, ((SolidColorBrush)dict["SettingsWindowBgBrush"]).Color);
        Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)dict["SettingsPrimaryTextBrush"]).Color);
        Assert.Equal(SystemColors.HighlightColor, ((SolidColorBrush)dict["SettingsAccentBrush"]).Color);
        Assert.Equal(SystemColors.GrayTextColor, ((SolidColorBrush)dict["SettingsMutedTextBrush"]).Color);
    }

    [Fact]
    public void ClipboardViewModel_SelectedEntry_PreservesSelectionStability_AndUpdatesIsSelectedFlag()
    {
        var svc = new FakeClipboardService();
        using var vm = new ClipboardViewModel(svc, new ClipboardHistory());
        vm.EnableCommand.Execute(null);
        svc.Emit("one");
        svc.Emit("two");

        // Selection remains on "one" (now at index 1) when "two" is inserted at index 0.
        Assert.False(vm.Entries[0].IsSelected);
        Assert.True(vm.Entries[1].IsSelected);

        vm.MoveSelection(-1);
        Assert.True(vm.Entries[0].IsSelected);
        Assert.False(vm.Entries[1].IsSelected);

        vm.DisableAndEraseCommand.Execute(null);
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedEntry);
    }

    [Fact]
    public async Task CalendarViewModel_KeyboardNavigation_UpdatesAccessibleNamesAcrossCultures()
    {
        var store = new InMemorySettingsStore();
        using var settings = new MoxiSettingsService(store);
        await settings.LoadAsync();
        var frCulture = new CultureInfo("fr-FR");
        var vm = new CalendarViewModel(settings, culture: frCulture);

        var initialDate = vm.SelectedDate;
        vm.MoveSelectionDays(1);
        Assert.Equal(initialDate.AddDays(1), vm.SelectedDate);

        var selectedCell = vm.Weeks
            .SelectMany(w => w.Days)
            .First(c => c.IsSelected);
        Assert.Equal(vm.SelectedDate.ToString("D", frCulture), selectedCell.AccessibleName);
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;
        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public bool StartMonitoring() { IsMonitoring = true; return true; }
        public void StopMonitoring() { IsMonitoring = false; IsPaused = false; }
        public void SetPaused(bool paused) => IsPaused = paused;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public bool TrySetText(string text) => true;
        public void Emit(string text) => TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, false, true));
        public void Dispose() { }
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private MoxiSettings _current = new();
        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_current);
        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            _current = settings;
            return Task.CompletedTask;
        }
    }
}
