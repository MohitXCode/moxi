using System.IO;
using Moxi.Core.Configuration;
using Moxi.Core.Shelf;
using Moxi.Core.Shortcuts;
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
