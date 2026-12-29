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

    [Fact]
    public async Task BehaviorViewModel_HorizontalOffsetSlider_DebouncesRapidUpdatesAndPersistsFinalValue()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => a(),
            debounceDelay: TimeSpan.FromMilliseconds(40));

        vm.HorizontalOffsetDip = 20;
        vm.HorizontalOffsetDip = 40;
        vm.HorizontalOffsetDip = 80;
        vm.HorizontalOffsetDip = 120;

        Assert.True(vm.HasPendingChanges);
        Assert.Equal("+120 DIP", vm.HorizontalOffsetDisplay);
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.HasPendingChanges);
        Assert.Equal(120, service.Current.Behavior.HorizontalOffsetDip);
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public async Task BehaviorViewModel_SegmentedPositionSelection_UpdatesPreviewAndAlignment()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new BehaviorSettingsViewModel(service, new FakeStartupService(), new FakeWindowService(), a => a());

        Assert.True(vm.IsCenterPositionSelected);
        Assert.False(vm.CanResetPosition);

        vm.IsLeftPositionSelected = true;
        Assert.Equal(HorizontalNotchPosition.Left, vm.HorizontalPosition);
        Assert.True(vm.CanResetPosition);
        Assert.Equal("Left · 0 DIP", vm.PreviewPositionSummary);
        Assert.Equal(0.0, vm.PreviewOffsetX);

        vm.IsRightPositionSelected = true;
        Assert.Equal(HorizontalNotchPosition.Right, vm.HorizontalPosition);
        Assert.Equal("Right · 0 DIP", vm.PreviewPositionSummary);
        Assert.Equal(BehaviorSettingsViewModel.PreviewTrackWidthDip - BehaviorSettingsViewModel.PreviewNotchWidthDip, vm.PreviewOffsetX);
    }

    [Fact]
    public async Task BehaviorViewModel_MultiMonitorAndReconnection_ReflectsResolvedDisplayInPreview()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            MonitorMode = DisplaySelectionPolicy.ModeSpecific,
            PreferredMonitorDeviceName = @"\\.\DISPLAY2",
        });
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var windowSvc = new MutableWindowService(
        [
            new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0),
        ]);
        using var vm = new BehaviorSettingsViewModel(service, new FakeStartupService(), windowSvc, a => a());

        Assert.False(vm.HasMultipleMonitors);
        Assert.True(vm.IsPreferredMonitorMissing);
        Assert.Contains("Fallback", vm.PreviewDisplaySummary);

        windowSvc.SetDisplays(
        [
            new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0),
            new(@"\\.\DISPLAY2", false, 1280, 720, 1.25, 1.25, -1280, 0),
        ]);
        vm.RefreshMonitors();

        Assert.True(vm.HasMultipleMonitors);
        Assert.False(vm.IsPreferredMonitorMissing);
        Assert.Equal(2, vm.PreviewMonitors.Count);
        Assert.True(vm.PreviewMonitors[1].IsSelected);
        Assert.Contains("Display 2", vm.PreviewDisplaySummary);
    }

    [Fact]
    public async Task ShortcutsViewModel_LiveRecordingModifiers_UpdatesAndClearsOnCancel()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new ShortcutsSettingsViewModel(service, new FakeShortcutService(), a => a());

        vm.BeginRecording(ShortcutAction.TogglePin);
        Assert.True(vm.IsRecording);
        Assert.Equal("Toggle pin", vm.RecordingActionTitle);

        vm.UpdateRecordingModifiers(ShortcutModifiers.Control | ShortcutModifiers.Shift);
        Assert.True(vm.HasRecordingModifiers);
        Assert.Equal("Ctrl + Shift + …", vm.RecordingModifiersText);

        vm.CancelRecording();
        Assert.False(vm.IsRecording);
        Assert.False(vm.HasRecordingModifiers);
        Assert.Equal(string.Empty, vm.RecordingModifiersText);
    }

    [Fact]
    public async Task ShortcutsViewModel_AccessibleStatusAndStateLabels_ReflectBindingState()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new ShortcutsSettingsViewModel(service, new FakeShortcutService(), a => a());

        var toggle = vm.Items.First(i => i.Action == ShortcutAction.ToggleExpand);
        Assert.True(toggle.IsActive);
        Assert.Equal("Active", toggle.StateLabel);
        Assert.Contains("Ctrl+Alt+Space, active", toggle.AccessibleStatus);

        var visibility = vm.Items.First(i => i.Action == ShortcutAction.ToggleVisibility);
        Assert.True(visibility.IsUnassigned);
        Assert.Equal("Not assigned", visibility.StateLabel);
        Assert.Contains("Not assigned", visibility.AccessibleStatus);
    }

    [Fact]
    public async Task ShortcutsViewModel_ConfirmResetShortcuts_PartialFailure_PreservesPreviousBindings()
    {
        var custom = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Shift, 0x4B);
        var initial = new MoxiSettings
        {
            Shortcuts = new ShortcutSettings
            {
                Bindings =
                [
                    new(ShortcutAction.ToggleExpand, custom, IsEnabled: true),
                    new(ShortcutAction.ToggleVisibility, null, IsEnabled: true),
                    new(ShortcutAction.TogglePin, null, IsEnabled: true),
                    new(ShortcutAction.OpenSettings, null, IsEnabled: true),
                ],
            },
        };
        var store = new FakeSettingsStore(initial);
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var reg = new FakeShortcutService();
        _ = reg.ApplyAll(initial.Shortcuts);
        reg.RejectAction = ShortcutAction.ToggleExpand;
        using var vm = new ShortcutsSettingsViewModel(service, reg, a => a());

        var ok = await vm.ConfirmResetShortcutsAsync();

        Assert.False(ok);
        var toggle = vm.Items.First(i => i.Action == ShortcutAction.ToggleExpand);
        Assert.Equal(custom, toggle.Gesture);
        Assert.True(toggle.HasError);
        Assert.Equal(custom, reg.AppliedByAction[ShortcutAction.ToggleExpand].Gesture);
    }

    [Fact]
    public async Task BehaviorViewModel_IncomingUnrelatedSettingsChange_PreservesPendingDebouncedOffset()
    {
        var store = new CountingSettingsStore(new MoxiSettings { Theme = "Dark" });
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => a(),
            debounceDelay: TimeSpan.FromMilliseconds(250));

        vm.HorizontalOffsetDip = 140;
        Assert.True(vm.HasPendingChanges);

        // Simulate unrelated external settings update while debounce is still pending.
        await service.UpdateAsync(s => s with { Theme = "Light", HoverDelayMs = 400 });

        Assert.Equal(140, vm.HorizontalOffsetDip);
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(140, service.Current.Behavior.HorizontalOffsetDip);
        Assert.Equal("Light", service.Current.Theme);
        Assert.Equal(400, service.Current.HoverDelayMs);
    }

    [Fact]
    public async Task BehaviorViewModel_QueuedDispatcherSnapshot_DoesNotOverwriteNewerSliderEdit()
    {
        var store = new CountingSettingsStore(new MoxiSettings { Theme = "Dark" });
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var queuedCallbacks = new Queue<Action>();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => queuedCallbacks.Enqueue(a),
            debounceDelay: TimeSpan.FromMilliseconds(250));

        // Idle external update queues a UI snapshot callback.
        await service.UpdateAsync(s => s with { Theme = "Light" });
        Assert.NotEmpty(queuedCallbacks);

        // Before the dispatcher drains, the user drags the slider.
        vm.HorizontalOffsetDip = -180;

        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }

        Assert.Equal(-180, vm.HorizontalOffsetDip);
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(-180, service.Current.Behavior.HorizontalOffsetDip);
    }

    [Fact]
    public async Task BehaviorViewModel_StaleQueuedSnapshot_AfterPersistAndPendingClear_DoesNotRestoreOldOffset()
    {
        var store = new CountingSettingsStore(new MoxiSettings
        {
            Behavior = new BehaviorSettings { HorizontalOffsetDip = 20 },
        });
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var queuedCallbacks = new Queue<Action>();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => queuedCallbacks.Enqueue(a),
            debounceDelay: TimeSpan.FromMilliseconds(250));

        // 1. External settings update queues a UI callback.
        await service.UpdateAsync(s => s with { Theme = "Light" });
        Assert.Single(queuedCallbacks);

        // 2. User changes the horizontal offset before the queued callback runs.
        vm.HorizontalOffsetDip = -180;

        // 3. Newer offset is successfully persisted and pending flags are cleared.
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.HasPendingChanges);
        Assert.Equal(-180, service.Current.Behavior.HorizontalOffsetDip);

        // 4. Older queued callback executes afterward.
        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }

        // 5. Older snapshot must not restore outdated offset or stale pending state.
        Assert.Equal(-180, vm.HorizontalOffsetDip);
        Assert.False(vm.HasPendingChanges);
        Assert.Equal(-180, service.Current.Behavior.HorizontalOffsetDip);
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(-180, service.Current.Behavior.HorizontalOffsetDip);
    }

    [Fact]
    public async Task ShortcutsViewModel_StaleQueuedSnapshot_AfterPersistAndPendingClear_DoesNotRestoreOldShortcut()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var queuedCallbacks = new Queue<Action>();
        using var vm = new ShortcutsSettingsViewModel(
            service,
            registrationService: null,
            uiDispatch: a => queuedCallbacks.Enqueue(a));

        // 1. External settings update queues a UI callback.
        await service.UpdateAsync(s => s with { Theme = "Light" });
        Assert.Single(queuedCallbacks);
        var staleCallback = queuedCallbacks.Dequeue();

        // 2. User records and persists a new shortcut before the queued callback runs.
        var nextGesture = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4B);
        var applyTask = vm.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, nextGesture);

        // Drain any UI callbacks queued by Apply/Persist so the write finishes.
        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }

        Assert.True(await applyTask);
        Assert.False(vm.HasPendingChanges);
        Assert.Equal(nextGesture, service.Current.Shortcuts.GetBinding(ShortcutAction.ToggleExpand).Gesture);

        // 3. Older queued callback executes afterward.
        staleCallback();

        // 4. Older snapshot must not restore outdated shortcut or stale pending state.
        var item = Assert.Single(vm.Items, i => i.Action == ShortcutAction.ToggleExpand);
        Assert.Equal(nextGesture, item.Gesture);
        Assert.False(vm.HasPendingChanges);
        Assert.Equal(nextGesture, service.Current.Shortcuts.GetBinding(ShortcutAction.ToggleExpand).Gesture);
    }

    [Fact]
    public async Task BehaviorViewModel_MonitorSelectionChange_UpdatesPreviewMonitorsInPlaceWithoutReset()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var window = new MutableWindowService([
            new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0),
            new DisplayInfo(@"\\.\DISPLAY2", false, 2560, 1440, 1.25, 1.25, 1920, 0),
        ]);
        using var vm = new BehaviorSettingsViewModel(service, new FakeStartupService(), window, a => a());

        var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        vm.PreviewMonitors.CollectionChanged += (_, e) => actions.Add(e.Action);

        vm.MonitorMode = DisplaySelectionPolicy.ModeSpecific;
        vm.PreferredMonitorDeviceName = @"\\.\DISPLAY2";

        Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, actions);
        Assert.Equal(2, vm.PreviewMonitors.Count);
        Assert.False(vm.PreviewMonitors[0].IsSelected);
        Assert.True(vm.PreviewMonitors[1].IsSelected);
    }

    [Fact]
    public async Task BehaviorViewModel_ExternalHideInFullscreenAndLocalOffset_BothSurvive()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var queuedCallbacks = new Queue<Action>();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => queuedCallbacks.Enqueue(a),
            debounceDelay: TimeSpan.FromMilliseconds(250));

        // 1. External update changes HideInFullscreen; hold queued UI callback.
        await service.UpdateAsync(s => s with { Behavior = s.Behavior with { HideInFullscreen = true } });
        Assert.Single(queuedCallbacks);
        var staleCallback = queuedCallbacks.Dequeue();

        // 2. User changes HorizontalOffsetDip and flushes.
        vm.HorizontalOffsetDip = -180;
        Assert.True(await vm.FlushPendingAsync());
        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }

        // 3. Execute older queued callback afterward.
        staleCallback();

        // 4. Both HideInFullscreen and HorizontalOffsetDip survive across UI, service, and persisted storage.
        Assert.True(vm.HideInFullscreen);
        Assert.Equal(-180, vm.HorizontalOffsetDip);
        Assert.True(service.Current.Behavior.HideInFullscreen);
        Assert.Equal(-180, service.Current.Behavior.HorizontalOffsetDip);
        var persisted = await store.LoadAsync();
        Assert.True(persisted.Behavior.HideInFullscreen);
        Assert.Equal(-180, persisted.Behavior.HorizontalOffsetDip);
    }

    [Fact]
    public async Task BehaviorViewModel_ExternalMonitorPreferenceAndLocalField_BothSurvive()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var queuedCallbacks = new Queue<Action>();
        var window = new MutableWindowService([
            new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0),
            new DisplayInfo(@"\\.\DISPLAY2", false, 2560, 1440, 1.25, 1.25, 1920, 0),
        ]);
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            window,
            a => queuedCallbacks.Enqueue(a),
            debounceDelay: TimeSpan.FromMilliseconds(250));

        // 1. External update changes monitor preference; delay its UI callback.
        await service.UpdateAsync(s => s with
        {
            MonitorMode = DisplaySelectionPolicy.ModeSpecific,
            PreferredMonitorDeviceName = @"\\.\DISPLAY2",
        });
        Assert.Single(queuedCallbacks);
        var staleCallback = queuedCallbacks.Dequeue();

        // 2. Local edit changes an unrelated Behavior field and persists.
        vm.StartHiddenInTray = true;
        Assert.True(await vm.FlushPendingAsync());

        // 3. Drain queued callbacks including the stale one.
        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }
        staleCallback();

        // 4. Both changes survive across UI, service, and persisted storage.
        Assert.Equal(DisplaySelectionPolicy.ModeSpecific, vm.MonitorMode);
        Assert.Equal(@"\\.\DISPLAY2", vm.PreferredMonitorDeviceName);
        Assert.True(vm.StartHiddenInTray);
        Assert.Equal(DisplaySelectionPolicy.ModeSpecific, service.Current.MonitorMode);
        Assert.Equal(@"\\.\DISPLAY2", service.Current.PreferredMonitorDeviceName);
        Assert.True(service.Current.Behavior.StartHiddenInTray);
        var persisted = await store.LoadAsync();
        Assert.Equal(DisplaySelectionPolicy.ModeSpecific, persisted.MonitorMode);
        Assert.Equal(@"\\.\DISPLAY2", persisted.PreferredMonitorDeviceName);
        Assert.True(persisted.Behavior.StartHiddenInTray);
    }

    [Fact]
    public async Task ShortcutsViewModel_ExternalBindingAndLocalDifferentBinding_BothSurviveAndRegistrationConsistent()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var reg = new FakeShortcutService();
        var queuedCallbacks = new Queue<Action>();
        using var vm = new ShortcutsSettingsViewModel(
            service,
            registrationService: reg,
            uiDispatch: a => queuedCallbacks.Enqueue(a));

        // 1. External update changes TogglePin; delay its UI callback.
        var externalPinGesture = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x50); // Ctrl+Alt+P
        await service.UpdateAsync(s => s with
        {
            Shortcuts = s.Shortcuts.WithBinding(new ShortcutBinding(ShortcutAction.TogglePin, externalPinGesture, IsEnabled: true)),
        });
        Assert.Single(queuedCallbacks);
        var staleCallback = queuedCallbacks.Dequeue();

        // 2. User edits a different shortcut (ToggleExpand) and persists.
        var localExpandGesture = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4B); // Ctrl+Alt+K
        var applyTask = vm.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, localExpandGesture);
        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }
        Assert.True(await applyTask);

        // 3. Drain stale callback afterward.
        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }
        staleCallback();

        // 4. Both independent bindings survive across UI, service, and storage, and registration status is consistent.
        Assert.Equal(externalPinGesture, Assert.Single(vm.Items, i => i.Action == ShortcutAction.TogglePin).Gesture);
        Assert.Equal(localExpandGesture, Assert.Single(vm.Items, i => i.Action == ShortcutAction.ToggleExpand).Gesture);
        Assert.Equal(externalPinGesture, service.Current.Shortcuts.GetBinding(ShortcutAction.TogglePin).Gesture);
        Assert.Equal(localExpandGesture, service.Current.Shortcuts.GetBinding(ShortcutAction.ToggleExpand).Gesture);
        var persisted = await store.LoadAsync();
        Assert.Equal(externalPinGesture, persisted.Shortcuts.GetBinding(ShortcutAction.TogglePin).Gesture);
        Assert.Equal(localExpandGesture, persisted.Shortcuts.GetBinding(ShortcutAction.ToggleExpand).Gesture);
        Assert.False(Assert.Single(vm.Items, i => i.Action == ShortcutAction.ToggleExpand).IsUnavailable);
    }

    [Fact]
    public async Task BehaviorViewModel_SameFieldConflict_PreservesMostRecentUserEdit()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var queuedCallbacks = new Queue<Action>();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => queuedCallbacks.Enqueue(a),
            debounceDelay: TimeSpan.FromMilliseconds(250));

        // 1. External update changes HorizontalOffsetDip; hold its UI callback.
        await service.UpdateAsync(s => s with { Behavior = s.Behavior with { HorizontalOffsetDip = 50 } });
        Assert.Single(queuedCallbacks);
        var staleCallback = queuedCallbacks.Dequeue();

        // 2. Intentional user edit changes the same field locally and flushes.
        vm.HorizontalOffsetDip = -220;
        Assert.True(await vm.FlushPendingAsync());
        while (queuedCallbacks.Count > 0)
        {
            queuedCallbacks.Dequeue()();
        }

        // 3. Stale callback executes afterward.
        staleCallback();

        // 4. Most recent intentional user edit (-220) wins in UI, service, and storage.
        Assert.Equal(-220, vm.HorizontalOffsetDip);
        Assert.Equal(-220, service.Current.Behavior.HorizontalOffsetDip);
        Assert.Equal(-220, (await store.LoadAsync()).Behavior.HorizontalOffsetDip);
    }

    [Fact]
    public async Task BehaviorViewModel_SupersededDebounceAndDispose_DoesNotCommitPrematurelyOrAfterDisposal()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => a(),
            debounceDelay: TimeSpan.FromMilliseconds(35));

        vm.HorizontalOffsetDip = 40;
        await Task.Delay(15);
        vm.HorizontalOffsetDip = 80;
        await Task.Delay(15);
        vm.HorizontalOffsetDip = 120;

        // Wait for final debounce to settle.
        await Task.Delay(120);
        Assert.Equal(120, service.Current.Behavior.HorizontalOffsetDip);
        var savesBeforeDispose = store.SaveCount;

        // Disposal immediately after dragging prevents delayed writes.
        vm.HorizontalOffsetDip = 200;
        vm.Dispose();
        await Task.Delay(100);
        Assert.Equal(savesBeforeDispose, store.SaveCount);
        Assert.Equal(120, service.Current.Behavior.HorizontalOffsetDip);
    }

    [Fact]
    public async Task BehaviorViewModel_ExternalBehaviorChangeWhenIdle_IsPreservedOnSubsequentSliderEdit()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            new FakeWindowService(),
            a => a(),
            debounceDelay: TimeSpan.FromMilliseconds(20));

        await service.UpdateAsync(s => s with
        {
            Behavior = s.Behavior with { HideInFullscreen = true },
        });
        Assert.True(vm.HideInFullscreen);

        vm.HorizontalOffsetDip = 90;
        Assert.True(await vm.FlushPendingAsync());

        Assert.True(service.Current.Behavior.HideInFullscreen);
        Assert.Equal(90, service.Current.Behavior.HorizontalOffsetDip);
    }

    [Fact]
    public async Task BehaviorViewModel_SliderDrag_DoesNotReEnumerateDisplays()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var countingWindow = new CountingWindowService();
        using var vm = new BehaviorSettingsViewModel(
            service,
            new FakeStartupService(),
            countingWindow,
            a => a(),
            debounceDelay: TimeSpan.FromMilliseconds(500));

        var baselineCalls = countingWindow.GetDisplaysCallCount;
        for (var offset = -200; offset <= 200; offset += 20)
        {
            vm.HorizontalOffsetDip = offset;
            _ = vm.PreviewOffsetX;
            _ = vm.PreviewDisplaySummary;
        }

        Assert.Equal(baselineCalls, countingWindow.GetDisplaysCallCount);
        vm.DiscardPendingChanges();
    }

    [Fact]
    public async Task BehaviorViewModel_NarrowDisplayPreview_ReflectsOffsetWithinVisibleWidth()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var narrowWindow = new MutableWindowService([new(@"\\.\DISPLAY1", true, 360, 640, 1.0, 1.0)]);
        using var vm = new BehaviorSettingsViewModel(service, new FakeStartupService(), narrowWindow, a => a());

        vm.HorizontalPosition = HorizontalNotchPosition.Left;
        var leftPreview = vm.PreviewOffsetX;
        vm.HorizontalPosition = HorizontalNotchPosition.Right;
        var rightPreview = vm.PreviewOffsetX;

        Assert.True(rightPreview > leftPreview);
        Assert.True(await vm.FlushPendingAsync());
    }

    [Fact]
    public async Task ShortcutsViewModel_RecordingAndApply_RaisesAccessibleAnnouncements()
    {
        var store = new CountingSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var reg = new FakeShortcutService();
        using var vm = new ShortcutsSettingsViewModel(service, reg, a => a());

        var announcements = new List<string>();
        vm.AnnouncementRaised += (_, msg) => announcements.Add(msg);

        vm.BeginRecording(ShortcutAction.ToggleExpand);
        Assert.Contains(announcements, m => m.Contains("Recording shortcut", StringComparison.OrdinalIgnoreCase));

        vm.CancelRecording();
        Assert.Contains(announcements, m => m.Contains("cancelled", StringComparison.OrdinalIgnoreCase));

        var gesture = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D);
        Assert.True(await vm.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, gesture));
        Assert.Contains(announcements, m => m.Contains("Ctrl+Alt+M", StringComparison.OrdinalIgnoreCase));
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
        public Dictionary<ShortcutAction, ShortcutBinding> AppliedByAction { get; } = [];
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
            AppliedByAction[binding.Action] = binding;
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

    private sealed class CountingSettingsStore(MoxiSettings initial) : ISettingsStore
    {
        private MoxiSettings _settings = initial;
        public int SaveCount { get; private set; }
        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_settings);
        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            _settings = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class MutableWindowService(IReadOnlyList<DisplayInfo> displays) : IPlatformWindowService
    {
        private IReadOnlyList<DisplayInfo> _displays = displays;
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public void SetDisplays(IReadOnlyList<DisplayInfo> displays) => _displays = displays;
        public IReadOnlyList<DisplayInfo> GetDisplays() => _displays;
        public bool ShouldReduceMotion() => false;
    }

    private sealed class CountingWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public int GetDisplaysCallCount { get; private set; }
        public IReadOnlyList<DisplayInfo> GetDisplays()
        {
            GetDisplaysCallCount++;
            return [new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0)];
        }
        public bool ShouldReduceMotion() => false;
    }
}

[Collection(WpfStaTestSuite.Name)]
public sealed class BehaviorAndShortcutsWpfTests
{
    [Fact]
    public void SettingsWindow_ShortcutRecording_HandlesCancellationPageSwitchAndCloseSafely()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    _ = new Moxi.App.App();
                }

                var store = new InMemorySettingsStore(new MoxiSettings());
                using var service = new MoxiSettingsService(store);
                service.LoadAsync().GetAwaiter().GetResult();

                var startup = new StubStartupService();
                var windowSvc = new StubWindowService();
                var shortcutSvc = new StubShortcutService();
                using var vm = new SettingsViewModel(
                    service,
                    debounceDelay: TimeSpan.FromMilliseconds(20),
                    uiDispatch: static a => a(),
                    startupService: startup,
                    windowService: windowSvc,
                    shortcutRegistrationService: shortcutSvc);

                var win = new Moxi.App.Views.SettingsWindow(vm, _ => { }, windowService: windowSvc);
                try
                {
                    win.Width = 780;
                    win.Height = 560;
                    win.Show();
                    vm.SelectedSection = SettingsSectionId.Shortcuts;
                    WpfTestSync.FlushDispatcher(win.Dispatcher);

                    // 1. Start recording and test modifier-only + release + page switch cancellation
                    vm.Shortcuts.BeginRecording(ShortcutAction.ToggleExpand);
                    Assert.True(vm.Shortcuts.IsRecording);
                    vm.Shortcuts.UpdateRecordingModifiers(ShortcutModifiers.Control | ShortcutModifiers.Alt);
                    Assert.Equal("Ctrl + Alt + …", vm.Shortcuts.RecordingModifiersText);
                    vm.Shortcuts.UpdateRecordingModifiers(ShortcutModifiers.None);
                    Assert.Equal(string.Empty, vm.Shortcuts.RecordingModifiersText);

                    // Switching page cancels recording
                    vm.SelectedSection = SettingsSectionId.Behavior;
                    WpfTestSync.FlushDispatcher(win.Dispatcher);
                    Assert.False(vm.Shortcuts.IsRecording);

                    // 2. Dragging offset slider then closing Settings immediately flushes final offset
                    vm.Behavior!.HorizontalOffsetDip = 175;
                    win.Close();
                    WpfTestSync.FlushDispatcher(win.Dispatcher);
                    Assert.Equal(175, service.Current.Behavior.HorizontalOffsetDip);
                }
                finally
                {
                    if (win.IsLoaded)
                    {
                        win.ForceCloseWithoutPrompt();
                    }
                }
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private sealed class InMemorySettingsStore(MoxiSettings initial) : ISettingsStore
    {
        private MoxiSettings _settings = initial;
        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_settings);
        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            _settings = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class StubStartupService : IStartupService
    {
        public StartupRegistrationResult GetState() => new(true, StartupRegistrationState.Disabled, "Off.");
        public StartupRegistrationResult SetEnabled(bool enabled) => GetState();
    }

    private sealed class StubWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => [new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0)];
        public bool ShouldReduceMotion() => false;
    }

    private sealed class StubShortcutService : IShortcutRegistrationService
    {
        public event EventHandler<ShortcutAction>? ShortcutPressed { add { } remove { } }
        public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses { get; } = new Dictionary<ShortcutAction, ShortcutRegistrationStatus>();
        public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding) =>
            new(binding.Action, true, binding.IsAssigned, binding.Gesture, binding.Gesture, 0, null);
        public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings) =>
            settings.Bindings.Select(ApplyBinding).ToArray();
        public string GetDisplayGesture(ShortcutAction action) => string.Empty;
        public void Dispose() { }
    }
}
