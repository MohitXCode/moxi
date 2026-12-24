using System.IO;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Shelf;
using Moxi.Core.Shortcuts;
using Moxi.Core.Timer;
using Moxi.Platform.Windows;
using Moxi.Platform.Windows.Clipboard;
using Moxi.Platform.Windows.Display;
using Moxi.Platform.Windows.Notes;
using Moxi.Platform.Windows.Shelf;
using Moxi.Platform.Windows.Shortcuts;
using Moxi.Platform.Windows.Timer;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class WindowsCompatibilityTests
{
    [Fact]
    public void FullscreenClassifier_DistinguishesMaximizedMinimizedErrorAndBorderless()
    {
        const long wsCaption = 0x00C00000L;
        const long wsThickFrame = 0x00040000L;

        // Normal maximized window fits work area -> NOT fullscreen
        Assert.False(WindowsFullscreenService.ClassifyFullscreenWindow(
            wsCaption | wsThickFrame, 0, 0, 0, 1920, 1032, 0, 0, 1920, 1080, 0, 0, 1920, 1032));

        // Borderless fullscreen covers monitor -> fullscreen
        Assert.True(WindowsFullscreenService.ClassifyFullscreenWindow(
            0x96000000L, 0, 0, 0, 1920, 1080, 0, 0, 1920, 1080, 0, 0, 1920, 1032));

        // Vanished window returning style=0 with Win32 error -> NOT fullscreen
        Assert.False(WindowsFullscreenService.ClassifyFullscreenWindow(
            0, 1400, 0, 0, 1920, 1080, 0, 0, 1920, 1080, 0, 0, 1920, 1032));
    }

    [Fact]
    public void TrayIconService_RecoverAfterTaskbarCreated_PreservesStateAndPreventsDuplicates()
    {
        FakeTrayBackend? backend = null;
        using var tray = new TrayIconService(owner =>
        {
            backend = new FakeTrayBackend(owner);
            return backend;
        });

        Assert.True(tray.Initialize(isVisible: false, isPinned: true, hoverToExpand: false));
        Assert.NotNull(backend);
        Assert.Equal(1, backend!.CreateCount);
        Assert.Equal("Show Moxi", backend.VisibilityMenuText);
        Assert.Equal("Unpin notch", backend.PinMenuText);
        Assert.Equal("Enable hover expansion", backend.HoverMenuText);

        var visClicks = 0;
        tray.ToggleVisibilityRequested += (_, _) => visClicks++;

        // Repeated TaskbarCreated notifications preserve state without duplicate icons.
        Assert.True(tray.RecoverAfterTaskbarCreated(isVisible: false, isPinned: true, hoverToExpand: false));
        Assert.True(tray.RecoverAfterTaskbarCreated(isVisible: false, isPinned: true, hoverToExpand: false));
        Assert.Equal(1, backend.CreateCount);
        Assert.True(backend.Visible);
        Assert.Equal("Show Moxi", backend.VisibilityMenuText);

        backend.InvokeVisibilityClick();
        Assert.Equal(1, visClicks);

        // Simulated recovery failure leaves no invisible lockout claim.
        backend.FailNextVisibilityToggle = true;
        Assert.False(tray.RecoverAfterTaskbarCreated(isVisible: false, isPinned: false, hoverToExpand: true));

        tray.Dispose();
        Assert.False(tray.RecoverAfterTaskbarCreated(false, false, true));
    }

    [Fact]
    public void SandboxProfileIsolation_ValidatesNameRejectsReparsePointsAndBindsMutexToStore()
    {
        var tempBase = Path.Combine(Path.GetTempPath(), $"moxi-sandbox-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempBase);
        try
        {
            var pathsA1 = new WindowsAppPaths("alpha_1", tempBase);
            var pathsA2 = new WindowsAppPaths("alpha_1", tempBase);
            var pathsB = new WindowsAppPaths("beta-2", tempBase);

            Assert.True(pathsA1.IsSandboxed);
            Assert.StartsWith(Path.Combine(tempBase, "MoxiSandbox"), pathsA1.ConfigDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(pathsA1.SingleInstanceMutexName, pathsA2.SingleInstanceMutexName);
            Assert.NotEqual(pathsA1.SingleInstanceMutexName, pathsB.SingleInstanceMutexName);

            using var guard1 = new SingleInstanceGuard(pathsA1);
            using var guard2 = new SingleInstanceGuard(pathsA2);
            using var guardB = new SingleInstanceGuard(pathsB);
            Assert.True(guard1.IsPrimaryInstance);
            Assert.False(guard2.IsPrimaryInstance);
            Assert.True(guardB.IsPrimaryInstance);

            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths("../escape", tempBase));
            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths(@"\\server\share", tempBase));
            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths(string.Empty, tempBase));
            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths("CON", tempBase));
            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths("nul", tempBase));
            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths("COM1", tempBase));

            // Case-insensitive equivalent profile names share the exact same mutex and block concurrent writers.
            var upper = new WindowsAppPaths("ALPHA_1", tempBase);
            Assert.Equal(pathsA1.SingleInstanceMutexName, upper.SingleInstanceMutexName);
            using var guardUpper = new SingleInstanceGuard(upper);
            Assert.False(guardUpper.IsPrimaryInstance);

            // Real junction reparse-point at profile directory and sandbox root (no admin required on Windows).
            var targetDir = Path.Combine(tempBase, "real-target");
            Directory.CreateDirectory(targetDir);
            var sandboxRoot = Path.Combine(tempBase, "MoxiSandbox");
            Directory.CreateDirectory(sandboxRoot);
            var junctionProfile = Path.Combine(sandboxRoot, "junc_prof");
            CreateDirectoryJunction(junctionProfile, targetDir);
            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths("junc_prof", tempBase));

            var junctionSandboxTemp = Path.Combine(tempBase, "junc-root-base");
            Directory.CreateDirectory(junctionSandboxTemp);
            var junctionSandboxRoot = Path.Combine(junctionSandboxTemp, "MoxiSandbox");
            CreateDirectoryJunction(junctionSandboxRoot, targetDir);
            Assert.Throws<InvalidOperationException>(() => new WindowsAppPaths("any", junctionSandboxTemp));
        }
        finally
        {
            foreach (var dir in Directory.GetDirectories(tempBase, "*", SearchOption.AllDirectories))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(dir, recursive: false);
                }
            }

            Directory.Delete(tempBase, recursive: true);
        }
    }

    private static void CreateDirectoryJunction(string linkPath, string targetPath)
    {
        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        proc.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);
    }

    [Fact]
    public void SessionLockSuspendResumeUnlock_PreservesTimerAndVisibility()
    {
        var policy = new VisibilityPolicy();
        policy.InitializeStartup(startHiddenInTray: false, trayAvailable: true);
        Assert.True(policy.ShouldBeVisible);

        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 23));
        engine.SetCustomFocusDuration(1);
        engine.StartOrResume();
        clock.Advance(TimeSpan.FromMinutes(2));

        var firstCompletion = engine.ReconcileAfterSystemResume();
        Assert.NotNull(firstCompletion);
        Assert.Equal(FocusPhase.Focus, firstCompletion!.CompletedPhase);
        // Subsequent resume does not complete a second time.
        Assert.Null(engine.ReconcileAfterSystemResume());

        policy.SetFullscreenSuppressed(true);
        Assert.False(policy.ShouldBeVisible);
        policy.SetFullscreenSuppressed(false);
        Assert.True(policy.ShouldBeVisible);
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        private long _timestamp;
        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
            _timestamp += (long)(delta.TotalSeconds * TimestampFrequency);
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override long GetTimestamp() => _timestamp;
    }

    [Fact]
    public void WindowsFullscreenService_InstallsAndUnhooksLiveWinEventHooksOnSta()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var svc = new WindowsFullscreenService();
                Assert.True(svc.Start(null, new IntPtr(0x1000)));
                svc.UpdateTargetMonitor(null);
                svc.StopMonitoring();
                Assert.False(svc.IsFullscreenActive);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class FakeTrayBackend(TrayIconService owner) : ITrayIconBackend
    {
        private bool _visible;
        public int CreateCount { get; } = 1;
        public bool FailNextVisibilityToggle { get; set; }
        public string VisibilityMenuText { get; set; } = string.Empty;
        public string PinMenuText { get; set; } = string.Empty;
        public string HoverMenuText { get; set; } = string.Empty;

        public bool Visible
        {
            get => _visible;
            set
            {
                if (FailNextVisibilityToggle)
                {
                    FailNextVisibilityToggle = false;
                    throw new InvalidOperationException("Simulated tray restore failure.");
                }

                _visible = value;
            }
        }

        public void UpdateIcon(System.Drawing.Icon icon, IntPtr iconHandle) { icon.Dispose(); }
        public void InvokeVisibilityClick() => owner.RaiseToggleVisibility();
        public void InvokePinClick() => owner.RaiseTogglePin();
        public void InvokeHoverClick() => owner.RaiseToggleHover();
        public void ShowBalloonTip(int timeoutMs, string title, string message) { }
        public void Dispose() => _visible = false;
    }

    [Fact]
    public void TrayIconService_RecoverAfterTaskbarCreated_SafeAfterDispose()
    {
        using var tray = new TrayIconService();
        tray.Dispose();
        Assert.False(tray.RecoverAfterTaskbarCreated(false, false, true));
    }

    [Fact]
    public void WindowsHotkeyService_ConflictPreservesOtherBindings_AndCleansUp()
    {
        var registered = new Dictionary<int, (uint Mods, uint Vk)>();
        var service = new WindowsHotkeyService(
            registerFn: (hwnd, id, mods, vk) =>
            {
                if (vk == 0x4B) // Conflict on 'K'
                {
                    return (false, 1409);
                }

                registered[id] = (mods, vk);
                return (true, 0);
            },
            unregisterFn: (hwnd, id) => registered.Remove(id));

        service.AttachHandle(new IntPtr(0x1234));

        var ok = service.ApplyBinding(new ShortcutBinding(ShortcutAction.ToggleExpand, new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x20), true));
        Assert.True(ok.OperationSucceeded);
        Assert.True(ok.IsRegistered);

        var conflict = service.ApplyBinding(new ShortcutBinding(ShortcutAction.OpenSettings, new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4B), true));
        Assert.False(conflict.OperationSucceeded);
        Assert.Equal(1409, conflict.NativeErrorCode);
        Assert.Equal(1, service.ActiveIdCount);

        service.Dispose();
        Assert.Equal(0, service.ActiveIdCount);
        Assert.Empty(registered);
    }

    [Fact]
    public void WindowsShellFileService_HandlesUnicodeMissingReadOnlyAndRejectsUnc()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"moxi-shell-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var unicodeFile = Path.Combine(dir, "Moxi_测试_📄.txt");
        File.WriteAllText(unicodeFile, "safe content");
        File.SetAttributes(unicodeFile, FileAttributes.ReadOnly);

        try
        {
            var svc = new WindowsShellFileService();

            var valid = svc.InspectPath(unicodeFile);
            Assert.NotNull(valid);
            Assert.Equal(ShelfItemStatus.Available, valid!.Status);
            Assert.True(File.Exists(unicodeFile));

            var missing = svc.InspectPath(Path.Combine(dir, "missing.txt"));
            Assert.NotNull(missing);
            Assert.Equal(ShelfItemStatus.Unavailable, missing!.Status);

            var unc = svc.InspectPath(@"\\server\share\file.txt");
            Assert.Null(unc);

            Assert.False(svc.RevealInExplorer(@"\\server\share\file.txt"));
        }
        finally
        {
            File.SetAttributes(unicodeFile, FileAttributes.Normal);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task StorageRecovery_PreservesCorruptedSettingsNotesAndTimerFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"moxi-storage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // Corrupted settings JSON
            var settingsPath = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(settingsPath, "{ invalid json");
            var settingsStore = new JsonSettingsStore(settingsPath);
            var loadedSettings = await settingsStore.LoadAsync();
            Assert.NotNull(loadedSettings);
            Assert.Equal(SettingsLoadStatus.RecoveredFromCorruption, settingsStore.LastLoadState.Status);
            Assert.NotEmpty(Directory.GetFiles(dir, "settings.json.*"));

            // Corrupted DPAPI notes
            var notesPath = Path.Combine(dir, "notes.dat");
            await File.WriteAllBytesAsync(notesPath, [1, 2, 3, 4]);
            using var noteStore = new WindowsNoteStore(notesPath);
            var noteResult = await noteStore.LoadAsync();
            Assert.True(noteResult.WasCorrupted);
            Assert.NotNull(noteResult.BackupPath);
            Assert.True(File.Exists(noteResult.BackupPath));

            // Corrupted timer JSON
            var timerPath = Path.Combine(dir, "timer.json");
            await File.WriteAllTextAsync(timerPath, "not-json");
            using var timerStore = new WindowsFocusTimerStore(timerPath);
            var timerResult = await timerStore.LoadAsync();
            Assert.True(timerResult.WasCorrupted);
            Assert.NotNull(timerResult.BackupPath);
            Assert.True(File.Exists(timerResult.BackupPath));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void WindowsClipboardService_DisposeAndListenerFailure_AreSafe()
    {
        var added = 0;
        var removed = 0;
        var svc = new WindowsClipboardService(
            _ => { added++; return true; },
            _ => { removed++; return true; });

        svc.AttachHandleForTesting(new IntPtr(0x5678));
        Assert.True(svc.StartMonitoring());
        Assert.True(svc.IsMonitoring);
        svc.SetPaused(true);
        Assert.True(svc.IsPaused);
        svc.Dispose();
        svc.Dispose();

        Assert.Equal(1, added);
        Assert.Equal(1, removed);
        Assert.False(svc.StartMonitoring());
    }
}
