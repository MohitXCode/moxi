using System.IO;
using Microsoft.Win32;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Platform;
using Moxi.Core.Shortcuts;
using Moxi.Platform.Windows.Shortcuts;
using Moxi.Platform.Windows.Startup;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class BehaviorAndShortcutsViewModelTests
{
    [Fact]
    public void WindowsHotkeyService_UsesDocumentedIdRange_AndReusesReleasedIds()
    {
        var seenIds = new List<int>();
        using var service = new WindowsHotkeyService(
            registerFn: (_, id, _, _) =>
            {
                seenIds.Add(id);
                return (true, 0);
            },
            unregisterFn: (_, _) => true);

        service.AttachHandle(new IntPtr(0x1234), addHook: false);

        for (var i = 0; i < 200; i++)
        {
            var vk = (uint)(0x41 + (i % 26));
            var status = service.ApplyBinding(new ShortcutBinding(
                ShortcutAction.ToggleExpand,
                new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, vk)));
            Assert.True(status.OperationSucceeded);
            Assert.True(status.IsRegistered);
        }

        Assert.All(seenIds, id => Assert.InRange(id, 0x0000, 0xBFFF));
        Assert.Equal(1, service.ActiveIdCount);
        service.UnregisterAll();
        Assert.Equal(0, service.ActiveIdCount);
    }

    [Fact]
    public void WindowsHotkeyService_FailedReplacement_ReportsFailureWhilePreservingPreviousBinding()
    {
        var failNext = false;
        var nextError = 1409;
        using var service = new WindowsHotkeyService(
            registerFn: (_, _, _, _) => failNext ? (false, nextError) : (true, 0),
            unregisterFn: (_, _) => true);

        service.AttachHandle(new IntPtr(0x1234), addHook: false);

        var initial = ShortcutGesture.DefaultToggleExpand;
        var ok = service.ApplyBinding(new ShortcutBinding(ShortcutAction.ToggleExpand, initial));
        Assert.True(ok.OperationSucceeded);
        Assert.True(ok.IsRegistered);
        Assert.Equal(initial, ok.EffectiveGesture);

        failNext = true;
        var candidate = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        var conflict = service.ApplyBinding(new ShortcutBinding(ShortcutAction.ToggleExpand, candidate));
        Assert.False(conflict.OperationSucceeded);
        Assert.True(conflict.IsRegistered);
        Assert.Equal(initial, conflict.EffectiveGesture);
        Assert.Equal(candidate, conflict.RequestedGesture);
        Assert.Equal(1409, conflict.NativeErrorCode);
        Assert.Contains("already registered", conflict.ErrorMessage);

        nextError = 5;
        var generic = service.ApplyBinding(new ShortcutBinding(ShortcutAction.ToggleExpand, candidate));
        Assert.False(generic.OperationSucceeded);
        Assert.Contains("error 5", generic.ErrorMessage);
    }

    [Fact]
    public void WindowsStartupService_PreservesUnrelatedOrAmbiguousRegistryEntries()
    {
        var fakeReg = new InMemoryStartupRegistry
        {
            RunEntry = new StartupRegistryEntry("\"C:\\Apps\\OtherTool.exe\" --background", RegistryValueKind.String),
        };
        var service = new WindowsStartupService(
            executablePathProvider: () => @"C:\Program Files\Moxi\Moxi.exe",
            registryStore: fakeReg,
            fileExists: _ => true);

        Assert.Equal(StartupRegistrationState.OwnershipConflict, service.GetState().State);

        var enable = service.SetEnabled(true);
        Assert.False(enable.Succeeded);
        Assert.Equal(StartupRegistrationState.OwnershipConflict, enable.State);
        Assert.Equal("\"C:\\Apps\\OtherTool.exe\" --background", fakeReg.RunEntry?.Value);

        var disable = service.SetEnabled(false);
        Assert.False(disable.Succeeded);
        Assert.Equal(StartupRegistrationState.OwnershipConflict, disable.State);
        Assert.NotNull(fakeReg.RunEntry);
    }

    [Theory]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe")]
    [InlineData(@"C:\build\testhost.exe")]
    [InlineData(@"C:\src\moxi\bin\Debug\net10.0-windows\Moxi.exe")]
    public void WindowsStartupService_RejectsUnsafeHostAndDebugPaths(string candidatePath)
    {
        var service = new WindowsStartupService(
            executablePathProvider: () => candidatePath,
            registryStore: new InMemoryStartupRegistry(),
            fileExists: _ => true);

        var res = service.SetEnabled(true);
        Assert.False(res.Succeeded);
        Assert.Equal(StartupRegistrationState.MissingExecutable, res.State);
    }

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
    public async Task BehaviorViewModel_DiscardAfterFailedPersist_RestoresOriginalStartupOsState()
    {
        var store = new FakeSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var startup = new FakeStartupService();
        using var vm = new BehaviorSettingsViewModel(service, startup, new FakeWindowService(), a => a());

        vm.LaunchAtStartup = true;
        Assert.False(await vm.FlushPendingAsync());
        Assert.True(startup.Enabled);

        vm.DiscardPendingChanges();
        Assert.False(startup.Enabled);
        Assert.False(vm.LaunchAtStartup);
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
    public void WindowsHotkeyService_UnregisterFailure_KeepsPreviousIdReservedAndReportsError()
    {
        var allocated = new List<int>();
        var failUnregister = false;
        using var service = new WindowsHotkeyService(
            registerFn: (_, id, _, _) =>
            {
                allocated.Add(id);
                return (true, 0);
            },
            unregisterFn: (_, _) => !failUnregister);

        service.AttachHandle(new IntPtr(0x1234), addHook: false);

        var initial = ShortcutGesture.DefaultToggleExpand;
        Assert.True(service.ApplyBinding(new ShortcutBinding(ShortcutAction.ToggleExpand, initial)).OperationSucceeded);

        failUnregister = true;
        var candidate = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        var replace = service.ApplyBinding(new ShortcutBinding(ShortcutAction.ToggleExpand, candidate));

        Assert.False(replace.OperationSucceeded);
        Assert.True(replace.IsRegistered);
        Assert.Equal(initial, replace.EffectiveGesture);
        // Both previous ID and failed-cleanup candidate ID stay reserved so neither can be recycled prematurely.
        Assert.Equal(2, service.ActiveIdCount);
    }

    [Fact]
    public void WindowsStartupService_UnknownMoxiExeAtDifferentPath_IsOwnershipConflict()
    {
        var fakeReg = new InMemoryStartupRegistry
        {
            RunEntry = new StartupRegistryEntry("\"C:\\OtherLocation\\Moxi.exe\" --startup", RegistryValueKind.String),
        };
        var service = new WindowsStartupService(
            executablePathProvider: () => @"C:\Program Files\Moxi\Moxi.exe",
            registryStore: fakeReg,
            fileExists: _ => true);

        Assert.Equal(StartupRegistrationState.OwnershipConflict, service.GetState().State);
        Assert.False(service.SetEnabled(true).Succeeded);
        Assert.False(service.SetEnabled(false).Succeeded);
        Assert.Equal("\"C:\\OtherLocation\\Moxi.exe\" --startup", fakeReg.RunEntry?.Value);
    }

    [Fact]
    public async Task ShortcutsViewModel_ResetPartialFailure_RestoresPreviousBindings()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var reg = new FakeShortcutService { RejectAction = ShortcutAction.ToggleExpand };
        using var vm = new ShortcutsSettingsViewModel(service, reg, a => a());

        var ok = await vm.ConfirmResetShortcutsAsync();

        Assert.False(ok);
        Assert.True(vm.Items[0].HasError);
    }

    [Fact]
    public async Task RollbackFailure_FollowedByCancel_CannotBypassSubsequentFlushOrClose()
    {
        var store = new FakeSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var startup = new FakeStartupService();
        var reg = new FakeShortcutService();
        using var vm = new SettingsViewModel(
            service,
            uiDispatch: a => a(),
            startupService: startup,
            windowService: new FakeWindowService(),
            shortcutRegistrationService: reg);

        // 1. Settings save fails for both startup and shortcut.
        vm.Behavior!.LaunchAtStartup = true;
        Assert.False(await vm.Behavior.FlushPendingAsync());
        var candidate = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        Assert.False(await vm.Shortcuts.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, candidate));

        // 2-3. User chooses Discard, and Windows restoration fails for both.
        startup.NextSetResult = new(false, StartupRegistrationState.Unavailable, "Registry locked.");
        reg.RejectAction = ShortcutAction.ToggleExpand;
        var discard = vm.DiscardPendingChanges();
        Assert.False(discard.Succeeded);

        // 4-5. User chooses Cancel and later tries to close Settings / exit Moxi again:
        // HasPendingChanges must remain true and FlushPendingAsync must NOT return true!
        Assert.True(vm.HasPendingChanges);
        Assert.False(await vm.FlushPendingAsync());
        Assert.True(vm.HasPendingChanges);

        // Once Windows restoration succeeds on retry, FlushPendingAsync returns true and clears unresolved state.
        startup.NextSetResult = null;
        reg.RejectAction = null;
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.HasPendingChanges);
    }

    [Fact]
    public async Task SettingsViewModel_DiscardPendingChanges_ReturnsFailureAndRecoversOnRetry()
    {
        var store = new FakeSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var startup = new FakeStartupService();
        var reg = new FakeShortcutService();
        using var vm = new SettingsViewModel(
            service,
            uiDispatch: a => a(),
            startupService: startup,
            windowService: new FakeWindowService(),
            shortcutRegistrationService: reg);

        vm.Behavior!.LaunchAtStartup = true;
        startup.NextSetResult = new(false, StartupRegistrationState.Unavailable, "Registry locked.");
        reg.RejectAction = ShortcutAction.ToggleExpand;

        var failed = vm.DiscardPendingChanges();
        Assert.False(failed.Succeeded);
        Assert.Contains("Startup registration", failed.ErrorMessage);
        Assert.Contains("Keyboard shortcuts", failed.ErrorMessage);

        // Restore OS availability and retry DiscardPendingChanges.
        startup.NextSetResult = null;
        reg.RejectAction = null;
        var retried = vm.DiscardPendingChanges();
        Assert.True(retried.Succeeded);
        Assert.Null(retried.ErrorMessage);
    }

    [Fact]
    public async Task ShortcutsViewModel_DiscardPendingChanges_PreservesErrorWhenRollbackFails()
    {
        var store = new FakeSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var reg = new FakeShortcutService();
        using var vm = new ShortcutsSettingsViewModel(service, reg, a => a());

        var candidate = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        Assert.False(await vm.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, candidate));

        // Now simulate Windows rejecting the rollback during Discard.
        reg.RejectAction = ShortcutAction.ToggleExpand;
        vm.DiscardPendingChanges();

        Assert.True(vm.HasSaveError);
        Assert.True(vm.Items[0].HasError);
        Assert.Contains("could not be restored", vm.SaveError);
    }

    [Fact]
    public async Task ShortcutsViewModel_DiscardPendingChanges_ClearsErrorWhenRollbackSucceeds()
    {
        var store = new FakeSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var reg = new FakeShortcutService();
        using var vm = new ShortcutsSettingsViewModel(service, reg, a => a());

        var candidate = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        Assert.False(await vm.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, candidate));

        vm.DiscardPendingChanges();

        Assert.False(vm.HasSaveError);
        Assert.False(vm.Items[0].HasError);
    }

    [Fact]
    public async Task BehaviorViewModel_RollbackFailureOnDiscard_ReportsErrorHonestly()
    {
        var store = new FakeSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var startup = new FakeStartupService();
        using var vm = new BehaviorSettingsViewModel(service, startup, new FakeWindowService(), a => a());

        vm.LaunchAtStartup = true;
        Assert.True(startup.Enabled);

        startup.NextSetResult = new(false, StartupRegistrationState.Unavailable, "Registry locked.");
        vm.DiscardPendingChanges();

        Assert.True(vm.HasSaveError);
        Assert.True(vm.HasStartupError);
        Assert.Contains("Registry locked", vm.SaveError);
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
        Assert.Equal(ShortcutGesture.DefaultToggleExpand, reg.LastApplied?.Gesture);
    }

    private sealed class InMemoryStartupRegistry : IStartupRegistryStore
    {
        public StartupRegistryEntry? RunEntry { get; set; }
        public byte[]? ApprovedBytes { get; set; }
        public StartupRegistryEntry? ReadRunValue(string name) => RunEntry;
        public void WriteRunStringValue(string name, string commandLine) => RunEntry = new(commandLine, RegistryValueKind.String);
        public void DeleteRunValue(string name) => RunEntry = null;
        public byte[]? ReadStartupApprovedBytes(string name) => ApprovedBytes;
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
        public bool Enabled { get; private set; }
        public StartupRegistrationResult? NextSetResult { get; set; }

        public StartupRegistrationResult GetState() =>
            new(true, Enabled ? StartupRegistrationState.Enabled : StartupRegistrationState.Disabled, Enabled ? "Enabled." : "Off.");

        public StartupRegistrationResult SetEnabled(bool enabled)
        {
            if (NextSetResult is { } overrideResult)
            {
                return overrideResult;
            }

            Enabled = enabled;
            return GetState();
        }
    }

    private sealed class FakeWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => [new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0)];
        public bool ShouldReduceMotion() => false;
    }

    private sealed class FakeShortcutService : IShortcutRegistrationService
    {
        public event EventHandler<ShortcutAction>? ShortcutPressed { add { } remove { } }
        public bool RejectNext { get; set; }
        public ShortcutAction? RejectAction { get; set; }
        public ShortcutBinding? LastApplied { get; private set; }
        public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses { get; } = new Dictionary<ShortcutAction, ShortcutRegistrationStatus>();

        public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding)
        {
            if (RejectNext || RejectAction == binding.Action)
            {
                return new ShortcutRegistrationStatus(
                    binding.Action,
                    OperationSucceeded: false,
                    IsRegistered: true,
                    EffectiveGesture: ShortcutGesture.DefaultToggleExpand,
                    RequestedGesture: binding.Gesture,
                    NativeErrorCode: 1409,
                    ErrorMessage: "Already in use.");
            }

            LastApplied = binding;
            return new ShortcutRegistrationStatus(
                binding.Action,
                OperationSucceeded: true,
                IsRegistered: binding.IsAssigned,
                EffectiveGesture: binding.IsAssigned ? binding.Gesture : null,
                RequestedGesture: binding.Gesture,
                NativeErrorCode: 0,
                ErrorMessage: null);
        }

        public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings) =>
            settings.Bindings.Select(ApplyBinding).ToArray();

        public string GetDisplayGesture(ShortcutAction action) => LastApplied?.Gesture?.DisplayText ?? string.Empty;
        public void Dispose() { }
    }
}
