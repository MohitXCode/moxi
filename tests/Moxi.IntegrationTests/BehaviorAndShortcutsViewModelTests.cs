using System.IO;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Platform;
using Moxi.Core.Shortcuts;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class BehaviorAndShortcutsViewModelTests
{
    [Fact]
    public async Task BehaviorViewModel_StartupFailure_DoesNotClaimEnabled()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var startup = new FakeStartupService { NextSetResult = new(false, StartupRegistrationState.Unavailable, "Blocked by policy.") };
        var window = new FakeWindowService();
        using var vm = new BehaviorSettingsViewModel(service, startup, window, a => a());

        vm.LaunchAtStartup = true;

        Assert.False(vm.LaunchAtStartup);
        Assert.True(vm.HasStartupError);
        Assert.Contains("Blocked by policy", vm.StartupStatusMessage);
        Assert.False(service.Current.LaunchAtStartup);
    }

    [Fact]
    public async Task BehaviorViewModel_MissingPreferredMonitor_ShowsFallbackAndPreservesChoice()
    {
        var initial = new MoxiSettings
        {
            MonitorMode = DisplaySelectionPolicy.ModeSpecific,
            PreferredMonitorDeviceName = @"\\.\DISPLAY99",
        };
        var store = new FakeSettingsStore(initial);
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new BehaviorSettingsViewModel(service, new FakeStartupService(), new FakeWindowService(), a => a());

        Assert.True(vm.IsSpecificMonitorSelected);
        Assert.True(vm.IsPreferredMonitorMissing);
        Assert.Equal(@"\\.\DISPLAY99", vm.PreferredMonitorDeviceName);
    }

    [Fact]
    public async Task BehaviorViewModel_ResetPosition_DoesNotModifyUnrelatedSettings()
    {
        var initial = new MoxiSettings
        {
            Theme = "Dark",
            HoverDelayMs = 250,
            Behavior = new BehaviorSettings
            {
                HorizontalPosition = HorizontalNotchPosition.Right,
                HorizontalOffsetDip = 120,
                HideInFullscreen = true,
            },
        };
        var store = new FakeSettingsStore(initial);
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new BehaviorSettingsViewModel(service, new FakeStartupService(), new FakeWindowService(), a => a());

        vm.ResetPositionCommand.Execute(null);
        Assert.True(await vm.FlushPendingAsync());

        Assert.Equal(HorizontalNotchPosition.Center, service.Current.Behavior.HorizontalPosition);
        Assert.Equal(0, service.Current.Behavior.HorizontalOffsetDip);
        Assert.True(service.Current.Behavior.HideInFullscreen);
        Assert.Equal("Dark", service.Current.Theme);
        Assert.Equal(250, service.Current.HoverDelayMs);
    }

    [Fact]
    public async Task ShortcutsViewModel_ConflictPreservesPreviousBinding()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var reg = new FakeShortcutService { RejectNext = true };
        using var vm = new ShortcutsSettingsViewModel(service, reg, a => a());

        var candidate = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        var ok = await vm.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, candidate);

        Assert.False(ok);
        Assert.Equal(ShortcutGesture.DefaultToggleExpand, service.Current.Shortcuts.GetBinding(ShortcutAction.ToggleExpand).Gesture);
        Assert.True(vm.Items[0].HasError);
    }

    [Fact]
    public async Task ShortcutsViewModel_PersistenceFailure_RollsBackRegistration()
    {
        var store = new FakeSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var reg = new FakeShortcutService();
        using var vm = new ShortcutsSettingsViewModel(service, reg, a => a());

        var candidate = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        var ok = await vm.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, candidate);

        Assert.False(ok);
        // Rolled back to default binding.
        Assert.Equal(ShortcutGesture.DefaultToggleExpand, reg.LastApplied?.Gesture);
    }

    private sealed class FakeSettingsStore(MoxiSettings initial) : ISettingsStore
    {
        private MoxiSettings _settings = initial;
        public bool FailSaves { get; set; }

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_settings);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailSaves)
            {
                throw new IOException("Simulated failure");
            }

            _settings = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStartupService : IStartupService
    {
        public StartupRegistrationResult NextSetResult { get; set; } = new(true, StartupRegistrationState.Enabled, "Enabled.");
        public StartupRegistrationResult GetState() => new(true, StartupRegistrationState.Disabled, "Off.");
        public StartupRegistrationResult SetEnabled(bool enabled) => enabled ? NextSetResult : new(true, StartupRegistrationState.Disabled, "Off.");
    }

    private sealed class FakeWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => [new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0)];
        public bool ShouldReduceMotion() => false;
    }

    private sealed class FakeShortcutService : IShortcutRegistrationService
    {
        public event EventHandler<ShortcutAction>? ShortcutPressed { add { } remove { } }
        public bool RejectNext { get; set; }
        public ShortcutBinding? LastApplied { get; private set; }
        public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses { get; } = new Dictionary<ShortcutAction, ShortcutRegistrationStatus>();

        public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding)
        {
            if (RejectNext)
            {
                return new ShortcutRegistrationStatus(binding.Action, false, "Already in use.");
            }

            LastApplied = binding;
            return new ShortcutRegistrationStatus(binding.Action, binding.IsAssigned, null);
        }

        public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings) =>
            settings.Bindings.Select(ApplyBinding).ToArray();

        public string GetDisplayGesture(ShortcutAction action) => LastApplied?.Gesture?.DisplayText ?? string.Empty;
        public void Dispose() { }
    }
}
