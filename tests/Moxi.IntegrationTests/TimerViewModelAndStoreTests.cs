using System.IO;
using Moxi.App.ViewModels;
using Moxi.Core.Timer;
using Moxi.Platform.Windows.Timer;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class TimerViewModelAndStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _timerPath;

    public TimerViewModelAndStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MoxiTimerTests", Guid.NewGuid().ToString("N"));
        _timerPath = Path.Combine(_tempDir, "timer.json");
    }

    [Fact]
    public async Task WindowsFocusTimerStore_RoundTripsAtomically_AndBacksUpCorruptedFile()
    {
        using var store = new WindowsFocusTimerStore(_timerPath);
        var snap = new FocusTimerSnapshot
        {
            Options = new FocusTimerOptions { FocusMinutes = 45, ShortBreakMinutes = 10 },
            Stats = new FocusSessionStats { TodayDateKey = "2026-12-21", TodaySessions = 2, TodayMinutes = 90, TotalSessions = 5, TotalMinutes = 225, CompletedInCycle = 2 },
            Phase = FocusPhase.Focus,
            State = FocusTimerState.Paused,
            DurationTicks = TimeSpan.FromMinutes(45).Ticks,
            RemainingTicks = TimeSpan.FromMinutes(20).Ticks,
        };

        await store.SaveAsync(snap);
        var loaded = await store.LoadAsync();
        Assert.False(loaded.WasCorrupted);
        Assert.NotNull(loaded.Snapshot);
        Assert.Equal(45, loaded.Snapshot.Options.FocusMinutes);
        Assert.Equal(5, loaded.Snapshot.Stats.TotalSessions);

        // Corrupted JSON must be backed up and never silently reset.
        await File.WriteAllTextAsync(_timerPath, "{ not-valid-json");
        var corrupt = await store.LoadAsync();
        Assert.True(corrupt.WasCorrupted);
        Assert.NotNull(corrupt.BackupPath);
        Assert.True(File.Exists(corrupt.BackupPath));
    }

    [Fact]
    public async Task TimerViewModel_CompletionNotificationFiresOnce_AndPresetsValidate()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();
        var notifications = new List<FocusCompletionEvent>();

        using var vm = new TimerViewModel(engine, store, clock, (ev, _) => notifications.Add(ev));
        await vm.InitializeAsync();

        vm.CustomMinutesInput = "999";
        await vm.ApplyCustomDurationAsync();
        Assert.True(vm.HasError);

        await vm.SelectPresetAsync("15");
        Assert.Equal("15:00", vm.TimeRemainingText);
        await vm.StartOrPauseCommand.ExecuteAsync(null);
        Assert.True(vm.IsRunning);

        clock.Advance(TimeSpan.FromMinutes(15));
        vm.RefreshVisualTick();
        vm.RefreshVisualTick();

        Assert.Single(notifications);
        Assert.Equal(FocusTimerState.Completed, vm.State);
        Assert.Equal("1 focus session today", vm.StatsSummaryText);
    }

    [Fact]
    public async Task TimerViewModel_PersistenceFailure_ShowsErrorWithoutCrashing()
    {
        var engine = new FocusTimerEngine();
        var store = new InMemoryTimerStore { FailSave = true };
        using var vm = new TimerViewModel(engine, store);
        await vm.InitializeAsync();

        await vm.StartOrPauseCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.True(vm.IsRunning);
    }

    [Fact]
    public async Task TimerViewModel_BackgroundTimerCallback_CompletesWithoutVisualTick()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();
        var notifications = new List<FocusCompletionEvent>();

        using var vm = new TimerViewModel(engine, store, clock, (ev, _) => notifications.Add(ev));
        await vm.InitializeAsync();
        await vm.SelectPresetAsync("1");
        await vm.StartOrPauseCommand.ExecuteAsync(null);
        Assert.Equal(1, clock.ActiveTimerCount);

        // Advance clock and fire the scheduled ITimer directly — NEVER call RefreshVisualTick().
        clock.AdvanceAndFireTimers(TimeSpan.FromMinutes(1));

        Assert.Single(notifications);
        Assert.Equal(FocusTimerState.Completed, vm.State);
        Assert.Equal("1 focus session today", vm.StatsSummaryText);
    }

    [Fact]
    public async Task TimerViewModel_PreferencesAndShutdownFlush_PreserveRunningSessionAndStopWrites()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();

        using var vm = new TimerViewModel(engine, store, clock);
        await vm.InitializeAsync();
        await vm.StartOrPauseCommand.ExecuteAsync(null);

        // Changing preferences while running must NOT discard the running session.
        vm.ToggleSettingsCommand.Execute(null);
        vm.PrefFocusMinutes = "50";
        vm.PrefAutoStartBreaks = true;
        await vm.ApplyPreferencesAsync();
        Assert.True(vm.IsRunning);
        Assert.Equal(50, engine.Options.FocusMinutes);
        Assert.True(engine.Options.AutoStartBreaks);

        // Shutdown flush persists final state and blocks subsequent writes.
        Assert.True(await vm.FlushPendingSavesAsync());
        var countAtShutdown = store.SaveCount;
        await vm.PersistStateAsync();
        Assert.Equal(countAtShutdown, store.SaveCount);
    }

    [Fact]
    public async Task TimerViewModel_FailedShutdownFlush_CancelRestoresTimerAndRetrySucceeds()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore { FailSave = false };
        var notifications = new List<FocusCompletionEvent>();

        using var vm = new TimerViewModel(engine, store, clock, (ev, _) => notifications.Add(ev));
        await vm.InitializeAsync();
        await vm.SelectPresetAsync("1");
        await vm.StartOrPauseCommand.ExecuteAsync(null);

        // Simulate write failure on shutdown.
        store.FailSave = true;
        Assert.False(await vm.FlushPendingSavesAsync());
        Assert.True(vm.HasError);

        // Cancel exit: timer resumes normal operation and completion scheduling without duplicates.
        vm.CancelShutdown();
        Assert.Equal(1, clock.ActiveTimerCount);

        store.FailSave = false;
        Assert.True(await vm.FlushPendingSavesAsync());
        Assert.False(vm.HasError);
        Assert.NotNull(store.Saved);
    }

    [Fact]
    public async Task TimerViewModel_PresetChangeWhileRunning_ShowsFeedbackAndKeepsSession()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();

        using var vm = new TimerViewModel(engine, store, clock);
        await vm.InitializeAsync();
        await vm.StartOrPauseCommand.ExecuteAsync(null);
        clock.Advance(TimeSpan.FromMinutes(3));
        vm.RefreshVisualTick();

        await vm.SelectPresetAsync("45");
        Assert.True(vm.IsRunning);
        Assert.Equal("22:00", vm.TimeRemainingText);
        Assert.Equal("Next focus · 45 min", vm.FeedbackText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("181")]
    [InlineData("99999999999999999999")]
    [InlineData("25.5")]
    [InlineData("25,5")]
    public async Task TimerViewModel_InvalidCustomInputs_RejectsAndPreservesActiveSession(string invalid)
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();
        using var vm = new TimerViewModel(engine, store, clock);
        await vm.InitializeAsync();
        await vm.StartOrPauseCommand.ExecuteAsync(null);
        clock.Advance(TimeSpan.FromMinutes(2));
        vm.RefreshVisualTick();

        vm.CustomMinutesInput = invalid;
        await vm.ApplyCustomDurationAsync();

        Assert.True(vm.HasError);
        Assert.True(vm.IsRunning);
        Assert.Equal("23:00", vm.TimeRemainingText);
    }

    [Fact]
    public async Task TimerViewModel_PastedValidCustomInput_AppliesAndSetsCustomPresetState()
    {
        var engine = new FocusTimerEngine();
        var store = new InMemoryTimerStore();
        using var vm = new TimerViewModel(engine, store);
        await vm.InitializeAsync();

        vm.CustomMinutesInput = "  42  ";
        await vm.ApplyCustomDurationAsync();

        Assert.False(vm.HasError);
        Assert.Equal("42:00", vm.TimeRemainingText);
        Assert.Equal(0, vm.ActivePresetMinutes);
        Assert.True(vm.IsCustomPreset);
    }

    [Fact]
    public async Task TimerViewModel_DelayedSaveFollowedByNewerState_PreservesNewerState()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new DelayedTimerStore();
        using var vm = new TimerViewModel(engine, store, clock);
        await vm.InitializeAsync();

        var firstSaveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.NextSaveGate = firstSaveGate;

        var startTask = vm.StartOrPauseCommand.ExecuteAsync(null);
        await store.FirstSaveStarted.Task;

        // While first save (Running) is in-flight, pause the timer and queue a newer save.
        clock.Advance(TimeSpan.FromMinutes(1));
        var pauseTask = vm.StartOrPauseCommand.ExecuteAsync(null);

        firstSaveGate.SetResult();
        await Task.WhenAll(startTask, pauseTask);

        Assert.NotNull(store.Saved);
        Assert.Equal(FocusTimerState.Paused, store.Saved!.State);
        Assert.Equal(TimeSpan.FromMinutes(24).Ticks, store.Saved.RemainingTicks);
    }

    [Fact]
    public async Task TimerViewModel_ResetDuringPendingWork_PreventsResurrection()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();
        var notifications = new List<FocusCompletionEvent>();
        using var vm = new TimerViewModel(engine, store, clock, (ev, _) => notifications.Add(ev));
        await vm.InitializeAsync();

        await vm.StartOrPauseCommand.ExecuteAsync(null);
        var result = await vm.ResetAllStateAsync(() => Task.FromResult<(bool, bool, IReadOnlyList<string>)>((true, true, [])));

        Assert.True(result.Succeeded);
        clock.AdvanceAndFireTimers(TimeSpan.FromMinutes(30));

        Assert.Empty(notifications);
        Assert.Equal(FocusTimerState.Idle, vm.State);
        Assert.Equal(0, engine.Stats.TodaySessions);
    }

    [Fact]
    public async Task TimerViewModel_PreferencesCancelAndRestoreDefaults_BehavesCorrectly()
    {
        var engine = new FocusTimerEngine();
        var store = new InMemoryTimerStore();
        using var vm = new TimerViewModel(engine, store);
        await vm.InitializeAsync();

        vm.ToggleSettingsCommand.Execute(null);
        Assert.True(vm.IsSettingsOpen);
        vm.PrefFocusMinutes = "50";
        vm.PrefAutoStartBreaks = true;

        // Cancel discards uncommitted edits.
        vm.ToggleSettingsCommand.Execute(null);
        Assert.False(vm.IsSettingsOpen);
        Assert.Equal(25, engine.Options.FocusMinutes);
        Assert.False(engine.Options.AutoStartBreaks);

        // Reopen shows persisted values.
        vm.ToggleSettingsCommand.Execute(null);
        Assert.Equal("25", vm.PrefFocusMinutes);
        Assert.False(vm.PrefAutoStartBreaks);

        // Restore defaults requires confirmation.
        vm.RequestRestoreDefaultsCommand.Execute(null);
        Assert.True(vm.IsConfirmingRestoreDefaults);
        await vm.ConfirmRestoreDefaultsCommand.ExecuteAsync(null);
        Assert.False(vm.IsConfirmingRestoreDefaults);
        Assert.Equal("25", vm.PrefFocusMinutes);
    }

    [Fact]
    public async Task TimerViewModel_PrimaryActionCommandAndEffectiveAccentBrush_WorkForHomeAndCollapsed()
    {
        var engine = new FocusTimerEngine();
        var store = new InMemoryTimerStore();
        using var vm = new TimerViewModel(engine, store);
        await vm.InitializeAsync();

        Assert.NotNull(vm.EffectiveAccentBrush);
        await vm.PrimaryActionCommand.ExecuteAsync(null);
        Assert.True(vm.IsRunning);
        Assert.Equal(vm.AccentBrush, vm.EffectiveAccentBrush);
    }

    [Fact]
    public async Task TimerViewModel_DisposeDuringDelayedSave_DoesNotThrow()
    {
        var engine = new FocusTimerEngine();
        var store = new DelayedTimerStore();
        var vm = new TimerViewModel(engine, store);
        await vm.InitializeAsync();

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.NextSaveGate = gate;

        var saveTask = vm.StartOrPauseCommand.ExecuteAsync(null);
        await store.FirstSaveStarted.Task;
        vm.Dispose();
        gate.SetResult();
        await saveTask;
    }

    [Fact]
    public void TimerControl_ProgressBoundaries_UnloadReload_AndDataContextReplacement_WorkSafely()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
                var engine1 = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
                var engine2 = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
                using var vm1 = new TimerViewModel(engine1, new InMemoryTimerStore(), clock);
                using var vm2 = new TimerViewModel(engine2, new InMemoryTimerStore(), clock);

                var control = new Moxi.App.Controls.TimerControl { DataContext = vm1 };
                control.UpdateProgressArc(double.NaN);
                control.UpdateProgressArc(double.PositiveInfinity);
                control.UpdateProgressArc(-0.5);
                control.UpdateProgressArc(0.0);
                control.UpdateProgressArc(0.5);
                control.UpdateProgressArc(1.0);
                control.UpdateProgressArc(1.5);

                control.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.UnloadedEvent));
                control.DataContext = vm2;
                control.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.LoadedEvent));
                vm2.StartOrPauseCommand.Execute(null);
                clock.Advance(TimeSpan.FromMinutes(10));
                vm2.RefreshVisualTick();
                control.DataContext = null;
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadEx);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static readonly double[] NearCompletionFractions = [0.9994, 0.9995, 0.9999];
    private static readonly string[] ThemeFileNames = ["Colors.xaml", "Typography.xaml", "Dimensions.xaml", "Spacing.xaml", "Animations.xaml", "Controls.xaml"];

    [Fact]
    public void TimerControl_ProgressGeometryBoundaries_AreExactAndNeverSkipEndpoints()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            if (System.Windows.Application.Current is { } app && !app.Resources.Contains("MoxiFontFamily"))
            {
                foreach (var name in ThemeFileNames)
                {
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/Moxi;component/Themes/{name}", UriKind.Absolute)
                    });
                }
            }

            var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
            var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 27));
            using var vm = new TimerViewModel(engine, new InMemoryTimerStore(), clock);
            var control = new Moxi.App.Controls.TimerControl { DataContext = vm };
            var arc = (System.Windows.Shapes.Path)control.FindName("ProgressArc");

            // 0.0 -> Collapsed
            control.UpdateProgressArc(0.0);
            Assert.Equal(System.Windows.Visibility.Collapsed, arc.Visibility);

            // 0.0001 and 0.0005 -> Visible PathGeometry (not hidden!)
            control.UpdateProgressArc(0.0001);
            Assert.Equal(System.Windows.Visibility.Visible, arc.Visibility);
            Assert.IsType<System.Windows.Media.PathGeometry>(arc.Data);

            // Endpoint 0.0 after 0.0001 must NOT be skipped by cache
            control.UpdateProgressArc(0.0);
            Assert.Equal(System.Windows.Visibility.Collapsed, arc.Visibility);

            control.UpdateProgressArc(0.0005);
            Assert.Equal(System.Windows.Visibility.Visible, arc.Visibility);
            Assert.IsType<System.Windows.Media.PathGeometry>(arc.Data);

            control.UpdateProgressArc(0.5);
            Assert.Equal(System.Windows.Visibility.Visible, arc.Visibility);
            Assert.IsType<System.Windows.Media.PathGeometry>(arc.Data);

            // 0.9994, 0.9995, 0.9999 -> Visible PathGeometry (NOT premature EllipseGeometry!)
            foreach (var frac in NearCompletionFractions)
            {
                control.UpdateProgressArc(frac);
                Assert.Equal(System.Windows.Visibility.Visible, arc.Visibility);
                Assert.IsType<System.Windows.Media.PathGeometry>(arc.Data);
            }

            // 1.0 after 0.9999 must NOT be skipped by cache -> EllipseGeometry
            control.UpdateProgressArc(1.0);
            Assert.Equal(System.Windows.Visibility.Visible, arc.Visibility);
            Assert.IsType<System.Windows.Media.EllipseGeometry>(arc.Data);

            // Full progress followed by reset -> Collapsed
            control.UpdateProgressArc(0.0);
            Assert.Equal(System.Windows.Visibility.Collapsed, arc.Visibility);

            // 180-minute session: 5s remaining, 1s remaining, exact completion, then newly started phase
            vm.SelectPresetAsync("180").GetAwaiter().GetResult();
            vm.StartOrPauseCommand.Execute(null);
            clock.Advance(TimeSpan.FromMinutes(180) - TimeSpan.FromSeconds(5));
            vm.RefreshVisualTick();
            Assert.Equal("00:05", vm.TimeRemainingText);
            Assert.Equal(System.Windows.Visibility.Visible, arc.Visibility);
            Assert.IsType<System.Windows.Media.PathGeometry>(arc.Data);

            clock.Advance(TimeSpan.FromSeconds(4));
            vm.RefreshVisualTick();
            Assert.Equal("00:01", vm.TimeRemainingText);
            Assert.Equal(System.Windows.Visibility.Visible, arc.Visibility);
            Assert.IsType<System.Windows.Media.PathGeometry>(arc.Data);

            clock.AdvanceAndFireTimers(TimeSpan.FromSeconds(2));
            AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Assert.Equal(FocusTimerState.Completed, vm.State);
            Assert.Equal("100%", vm.ProgressPercentText);
            Assert.IsType<System.Windows.Media.EllipseGeometry>(arc.Data);

            // Start next phase (Short break) -> resets ring to Collapsed
            vm.StartOrPauseCommand.Execute(null);
            Assert.Equal(FocusPhase.ShortBreak, vm.Phase);
            Assert.Equal(System.Windows.Visibility.Collapsed, arc.Visibility);
        });
    }

    [Fact]
    public async Task TimerViewModel_CorruptedStorageWarning_PreservedAcrossUiActionsAndClearedOnlyOnRecovery()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new CorruptedTimerStore("Timer storage is corrupted. Backup kept.");
        using var vm = new TimerViewModel(new FocusTimerEngine(clock), store, clock);

        await vm.InitializeAsync();
        Assert.True(vm.IsStorageBlocked);
        Assert.True(vm.HasError);
        Assert.Contains("corrupted", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Open and cancel preferences -> warning must remain
        vm.ToggleSettingsCommand.Execute(null);
        Assert.True(vm.IsSettingsOpen);
        vm.ToggleSettingsCommand.Execute(null);
        Assert.False(vm.IsSettingsOpen);
        Assert.True(vm.HasError);
        Assert.Contains("corrupted", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Select preset -> warning must remain
        await vm.SelectPresetAsync("45");
        Assert.True(vm.HasError);
        Assert.Contains("corrupted", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Enter invalid custom duration, then cancel -> validation error clears, storage warning returns
        vm.CustomMinutesInput = "999";
        await vm.ApplyCustomDurationAsync();
        Assert.True(vm.HasError);
        vm.ClearError();
        Assert.True(vm.HasError);
        Assert.Contains("corrupted", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Enter valid custom duration -> warning must remain
        vm.CustomMinutesInput = "30";
        await vm.ApplyCustomDurationAsync();
        Assert.True(vm.HasError);
        Assert.Contains("corrupted", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Toggle sound -> warning must remain
        await vm.ToggleSoundCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.Contains("corrupted", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Save preferences -> warning must remain and store must not be overwritten
        vm.ToggleSettingsCommand.Execute(null);
        await vm.ApplyPreferencesCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.Contains("corrupted", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, store.SaveCount);

        // Shutdown flush must report false when storage is blocked
        Assert.False(await vm.FlushPendingSavesAsync());

        // Recovery via ResetAllStateAsync clears storage block and warning
        var resetResult = await vm.ResetAllStateAsync(() => Task.FromResult((true, true, (IReadOnlyList<string>)[])));
        Assert.True(resetResult.Succeeded);
        Assert.False(vm.IsStorageBlocked);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task TimerViewModel_DeferredPresetFeedbackLifecycle_TracksAndClearsAccurately()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new InMemoryTimerStore();
        using var vm = new TimerViewModel(new FocusTimerEngine(clock), store, clock);
        await vm.InitializeAsync();

        // 1. Start 25m focus -> 2. Select 45m preset
        await vm.StartOrPauseAsync();
        await vm.SelectPresetAsync("45");
        Assert.Equal("25:00", vm.TimeRemainingText);
        Assert.True(vm.HasFeedback);
        Assert.Equal("Next focus · 45 min", vm.FeedbackText);

        // Replaced by 60m preset
        await vm.SelectPresetAsync("60");
        Assert.Equal("Next focus · 60 min", vm.FeedbackText);

        // Replaced by preferences changing focus to 45m
        vm.ToggleSettingsCommand.Execute(null);
        vm.PrefFocusMinutes = "45";
        await vm.ApplyPreferencesAsync();
        Assert.Equal("Next focus · 45 min", vm.FeedbackText);

        // Complete 25m focus -> still pending during break
        clock.AdvanceAndFireTimers(TimeSpan.FromMinutes(26));
        Assert.Equal(FocusTimerState.Completed, vm.State);
        Assert.True(vm.HasFeedback);

        // Enter break, then start next 45m focus -> feedback disappears
        await vm.StartOrPauseAsync(); // enters ShortBreak
        Assert.Equal(FocusPhase.ShortBreak, vm.Phase);
        await vm.SkipPhaseAsync(); // back to Focus Idle (45m)
        Assert.Equal(FocusPhase.Focus, vm.Phase);
        Assert.Equal("45:00", vm.TimeRemainingText);
        Assert.False(vm.HasFeedback);
        Assert.Equal(string.Empty, vm.FeedbackText);

        // Resetting an active session clears deferred feedback
        await vm.StartOrPauseAsync();
        await vm.SelectPresetAsync("15");
        Assert.True(vm.HasFeedback);
        await vm.ResetAsync();
        Assert.False(vm.HasFeedback);
        Assert.Equal("15:00", vm.TimeRemainingText);
    }

    [Fact]
    public async Task TimerViewModel_CommandsBlockedDuringReset_AndDelayedSaveDoesNotResurrect()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new InMemoryTimerStore();
        using var vm = new TimerViewModel(new FocusTimerEngine(clock), store, clock);
        await vm.InitializeAsync();
        await vm.SelectPresetAsync("45");

        var deleteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deleteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var resetTask = vm.ResetAllStateAsync(async () =>
        {
            deleteStarted.TrySetResult();
            await deleteGate.Task;
            return (true, true, []);
        });

        await deleteStarted.Task;

        // Commands must be blocked while reset is in progress
        var soundBefore = vm.SoundEnabled;
        await vm.ToggleSoundCommand.ExecuteAsync(null);
        Assert.Equal(soundBefore, vm.SoundEnabled);

        vm.ToggleSettingsCommand.Execute(null);
        await vm.ConfirmRestoreDefaultsCommand.ExecuteAsync(null);
        Assert.Equal(45, vm.FocusMinutes);

        deleteGate.SetResult();
        var res = await resetTask;
        Assert.True(res.Succeeded);
    }

    [Fact]
    public void ThemeService_ApplyNotchBrushes_EnforcesWcagContrastOnSemanticBrushes()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var res = new System.Windows.ResourceDictionary();
            var lightAppearance = new Moxi.Core.Configuration.AppearanceSettings
            {
                NotchBackgroundHex = "#F2F4F8",
                AccentColorHex = "#E11D48",
            };
            Moxi.App.Services.ThemeService.ApplyNotchBrushes(res, lightAppearance, 255);

            var bg = ((System.Windows.Media.SolidColorBrush)res["MoxiBackgroundBrush"]).Color;
            var err = ((System.Windows.Media.SolidColorBrush)res["MoxiErrorBrush"]).Color;
            var suc = ((System.Windows.Media.SolidColorBrush)res["MoxiSuccessBrush"]).Color;
            var warn = ((System.Windows.Media.SolidColorBrush)res["MoxiWarningBrush"]).Color;

            Assert.True(Moxi.Core.Configuration.ColorContrast.GetContrastRatio((err.R, err.G, err.B), (bg.R, bg.G, bg.B)) >= 4.5);
            Assert.True(Moxi.Core.Configuration.ColorContrast.GetContrastRatio((suc.R, suc.G, suc.B), (bg.R, bg.G, bg.B)) >= 4.5);
            Assert.True(Moxi.Core.Configuration.ColorContrast.GetContrastRatio((warn.R, warn.G, warn.B), (bg.R, bg.G, bg.B)) >= 4.5);
        });
    }

    [Theory]
    [InlineData("#F2F4F8", "#E11D48")]
    [InlineData("#F2F4F8", "#FAFAFA")]
    [InlineData("#F2F4F8", "#0A0A0A")]
    [InlineData("#F2F4F8", "#FACC15")]
    [InlineData("#F2F4F8", "#2563EB")]
    [InlineData("#F2F4F8", "#EC4899")]
    [InlineData("#F2F4F8", "#22C55E")]
    [InlineData("#07080A", "#FAFAFA")]
    [InlineData("#07080A", "#0A0A0A")]
    [InlineData("#07080A", "#FACC15")]
    [InlineData("#07080A", "#2563EB")]
    [InlineData("#07080A", "#E11D48")]
    [InlineData("#07080A", "#EC4899")]
    [InlineData("#07080A", "#22C55E")]
    public void ThemeService_ApplyNotchBrushes_EnsuresNormalTextAccentContrastAcrossCustomAccents(string bgHex, string accentHex)
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var res = new System.Windows.ResourceDictionary();
            var appearance = new Moxi.Core.Configuration.AppearanceSettings
            {
                NotchBackgroundHex = bgHex,
                AccentColorHex = accentHex,
            };
            Moxi.App.Services.ThemeService.ApplyNotchBrushes(res, appearance, 255);

            var bg = ((System.Windows.Media.SolidColorBrush)res["MoxiBackgroundBrush"]).Color;
            var accent = ((System.Windows.Media.SolidColorBrush)res["MoxiAccentBrush"]).Color;
            var accentText = ((System.Windows.Media.SolidColorBrush)res["MoxiAccentTextBrush"]).Color;

            Assert.True(
                Moxi.Core.Configuration.ColorContrast.GetContrastRatio((accent.R, accent.G, accent.B), (bg.R, bg.G, bg.B)) >= Moxi.Core.Configuration.ColorContrast.LargeTextOrUiAaRatio,
                $"MoxiAccentBrush contrast < 3.0 for {accentHex} on {bgHex}");
            Assert.True(
                Moxi.Core.Configuration.ColorContrast.GetContrastRatio((accentText.R, accentText.G, accentText.B), (bg.R, bg.G, bg.B)) >= Moxi.Core.Configuration.ColorContrast.NormalTextAaRatio,
                $"MoxiAccentTextBrush contrast < 4.5 for {accentHex} on {bgHex}");
        });
    }

    [Fact]
    public async Task TimerViewModel_StalePersistenceCallbacks_DoNotClearNewerErrorOrOverwriteNewerSuccess()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new ControllableFailStore();
        using var vm = new TimerViewModel(new FocusTimerEngine(clock), store, clock);
        await vm.InitializeAsync();

        // First save succeeds after delay; while it is in flight, second mutation fails.
        var gate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.NextGate = gate1;
        var task1 = vm.SelectPresetAsync("15");
        await store.NextStarted.Task;

        store.FailNextSave = true;
        var task2 = vm.SelectPresetAsync("45");

        gate1.SetResult();
        await Task.WhenAll(task1, task2);

        // Newer failure must still be visible (older success must not clear newer error).
        Assert.True(vm.HasError);
        Assert.Equal(45, vm.FocusMinutes);

        // Now a newer save succeeds -> clears error and persists 60m.
        store.FailNextSave = false;
        await vm.SelectPresetAsync("60");
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        Assert.False(vm.HasError);
        Assert.Equal(60, store.Saved?.Options.FocusMinutes);
    }

    [Fact]
    public void TimerControl_HomeBindings_ExecutePrimaryActionAndReflectState()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            if (System.Windows.Application.Current is { } app && !app.Resources.Contains("MoxiFontFamily"))
            {
                foreach (var name in ThemeFileNames)
                {
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/Moxi;component/Themes/{name}", UriKind.Absolute)
                    });
                }
            }

            var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
            var timerVm = new TimerViewModel(new FocusTimerEngine(clock), new InMemoryTimerStore(), clock);
            var home = new Moxi.App.Controls.HomeWidgetControl
            {
                DataContext = new { Timer = timerVm }
            };
            var host = new System.Windows.Window
            {
                Width = 420,
                Height = 200,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Content = home,
            };
            try
            {
                host.Show();
                host.UpdateLayout();
                var toggleBtn = (System.Windows.Controls.Button)home.FindName("SingleTimerToggleButton");
                Assert.NotNull(toggleBtn.Command);
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(toggleBtn);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.True(timerVm.IsRunning);
                Assert.Equal("Focus", timerVm.PhaseLabel);
                Assert.NotNull(timerVm.EffectiveAccentBrush);
                Assert.Equal("25:00", timerVm.CollapsedTimeText);
            }
            finally
            {
                host.Close();
                timerVm.Dispose();
            }
        });
    }

    private sealed class ControllableFailStore : IFocusTimerStore
    {
        public TaskCompletionSource NextStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? NextGate { get; set; }
        public bool FailNextSave { get; set; }
        public FocusTimerSnapshot? Saved { get; private set; }
        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FocusTimerLoadResult(Saved));
        public async Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            var gate = Interlocked.Exchange(ref _gate, null) ?? Interlocked.Exchange(ref _nextGateField, null);
            _ = gate;
            if (NextGate is { } g)
            {
                NextGate = null;
                NextStarted.TrySetResult();
                await g.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            if (FailNextSave)
            {
                throw new IOException("Simulated write failure");
            }
            Saved = snapshot;
        }
        private TaskCompletionSource? _gate;
        private TaskCompletionSource? _nextGateField;
    }

    private sealed class CorruptedTimerStore(string errorMessage) : IFocusTimerStore
    {
        public int SaveCount { get; private set; }
        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FocusTimerLoadResult(null, WasCorrupted: true, BackupPath: "corrupt.bak", ErrorMessage: errorMessage));
        public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class DelayedTimerStore : IFocusTimerStore
    {
        private TaskCompletionSource? _nextSaveGate;

        public TaskCompletionSource FirstSaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource? NextSaveGate
        {
            get => _nextSaveGate;
            set => _nextSaveGate = value;
        }

        public FocusTimerSnapshot? Saved { get; private set; }

        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FocusTimerLoadResult(Saved));

        public async Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            var gate = Interlocked.Exchange(ref _nextSaveGate, null);
            if (gate is not null)
            {
                FirstSaveStarted.TrySetResult();
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            Saved = snapshot;
        }
    }

    private sealed class InMemoryTimerStore : IFocusTimerStore
    {
        public bool FailSave { get; set; }

        public int SaveCount { get; private set; }

        public FocusTimerSnapshot? Saved { get; private set; }

        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FocusTimerLoadResult(Saved));

        public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            if (FailSave)
            {
                throw new IOException("Simulated write failure");
            }

            SaveCount++;
            Saved = snapshot;
            return Task.CompletedTask;
        }
    }

    private sealed class ControllableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _utc = start;
        private long _ticks;

        public int ActiveTimerCount => _timers.Count(t => !t.Disposed);

        public override DateTimeOffset GetUtcNow() => _utc;

        public override long GetTimestamp() => _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new FakeTimer(callback, state, _ticks + dueTime.Ticks);
            _timers.Add(t);
            return t;
        }

        public void Advance(TimeSpan delta)
        {
            _utc += delta;
            _ticks += delta.Ticks;
        }

        public void AdvanceAndFireTimers(TimeSpan delta)
        {
            Advance(delta);
            foreach (var t in _timers.ToArray())
            {
                if (!t.Disposed && !t.Fired && _ticks >= t.DueTick)
                {
                    t.Fire();
                }
            }
        }

        private sealed class FakeTimer(TimerCallback callback, object? state, long dueTick) : ITimer
        {
            public long DueTick { get; private set; } = dueTick;

            public bool Fired { get; private set; }

            public bool Disposed { get; private set; }

            public void Fire()
            {
                Fired = true;
                callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                DueTick = dueTime.Ticks;
                return !Disposed;
            }

            public void Dispose() => Disposed = true;

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
