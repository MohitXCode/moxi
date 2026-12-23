using System.Text.Json;
using Moxi.Core.Notes;
using Moxi.Core.Privacy;
using Xunit;

namespace Moxi.UnitTests;

public sealed class PrivacyAndDiagnosticsTests
{
    [Fact]
    public void DiagnosticReportBuilder_IncludesAllowlistedFields_AndSanitizesControlChars()
    {
        var input = new DiagnosticReportInput(
            AppVersion: "0.1.0-dev",
            BuildConfiguration: "Release",
            WindowsVersion: "Windows 11 (10.0.22631)",
            OsArchitecture: "X64",
            ProcessArchitecture: "X64",
            DotNetVersion: ".NET 10.0.0",
            ThemeMode: "Dark\r\nINJECTED",
            MonitorMode: @"C:\Users\SecretCanary\monitor",
            ClipboardMonitoringStatus: "Disabled",
            StartupState: "Disabled",
            FullscreenDetectionEnabled: true,
            SettingsStoreStatus: "Healthy",
            NotesStoreStatus: "Healthy",
            TimerStoreStatus: "Healthy",
            AssignedShortcutCount: 4,
            UnavailableShortcutCount: 0,
            WorkingSetMb: 48.5,
            PrivateMemoryMb: 32.2,
            HandleCount: 612,
            ThreadCount: 14,
            GeneratedAtUtc: new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));

        var report = DiagnosticReportBuilder.Build(input);

        Assert.Contains("Moxi Diagnostic Report (Privacy-Safe Allowlist)", report, StringComparison.Ordinal);
        Assert.Contains("0.1.0-dev", report, StringComparison.Ordinal);
        Assert.Contains("DarkINJECTED", report, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\nINJECTED", report, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretCanary", report, StringComparison.Ordinal);
        Assert.Contains("[Redacted]", report, StringComparison.Ordinal);
        Assert.Contains("Working Set:             48.5 MB", report, StringComparison.Ordinal);
        Assert.Contains("Shortcuts Assigned:      4", report, StringComparison.Ordinal);
    }

    [Fact]
    public void NotesExporter_ToMarkdownAndJson_PreservesUnicodeAndMultiline()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 30, 0, TimeSpan.Zero);
        var notes = new List<Note>
        {
            new(
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                "Café ☕\nLine 2 日本語",
                true,
                now.AddHours(-1),
                now),
        };

        var markdown = NotesExporter.ToMarkdown(notes, now);
        Assert.Contains("# Moxi Quick Notes Export", markdown, StringComparison.Ordinal);
        Assert.Contains("Café ☕", markdown, StringComparison.Ordinal);
        Assert.Contains("Line 2 日本語", markdown, StringComparison.Ordinal);
        Assert.Contains("Pinned", markdown, StringComparison.Ordinal);

        var json = NotesExporter.ToJson(notes, now);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        var first = doc.RootElement.GetProperty("notes")[0];
        Assert.Equal("Café ☕\nLine 2 日本語", first.GetProperty("content").GetString());
        Assert.True(first.GetProperty("isPinned").GetBoolean());
    }

    [Fact]
    public void SafeFileCleanup_DeletesOwnedFilesOnly_AndMeasuresBytes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"moxi-cleanup-{Guid.NewGuid():N}");
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);

        try
        {
            var notesPath = Path.Combine(root, "notes.dat");
            var tmpPath = Path.Combine(root, $"notes.dat.{Guid.NewGuid():N}.tmp");
            var bakPath = Path.Combine(root, "notes.dat.corrupt-20261223100000.bak");
            var settingsCorruptPath = Path.Combine(root, $"notes.dat.20261223100000123-{Guid.NewGuid():N}.corrupt.bak");
            var lookalike1 = Path.Combine(root, "notes.dat.personal-backup.bak");
            var lookalike2 = Path.Combine(root, "notes.dat.manual-copy.tmp");
            var lookalike3 = Path.Combine(root, "notes.dat.important.bak");
            var subNotesPath = Path.Combine(sub, "notes.dat");

            File.WriteAllText(notesPath, "12345");
            File.WriteAllText(tmpPath, "67");
            File.WriteAllText(bakPath, "8");
            File.WriteAllText(settingsCorruptPath, "90");
            File.WriteAllText(lookalike1, "do-not-delete-1");
            File.WriteAllText(lookalike2, "do-not-delete-2");
            File.WriteAllText(lookalike3, "do-not-delete-3");
            File.WriteAllText(subNotesPath, "nested-do-not-delete");

            var bytesBefore = SafeFileCleanup.TryMeasureOwnedStoreBytes(notesPath, "notes.dat", root);
            Assert.Equal(10L, bytesBefore);

            var (ok, primaryDeleted, failed) = SafeFileCleanup.DeleteOwnedStoreFiles(notesPath, "notes.dat", root);
            Assert.True(ok);
            Assert.True(primaryDeleted);
            Assert.Empty(failed);

            Assert.False(File.Exists(notesPath));
            Assert.False(File.Exists(tmpPath));
            Assert.False(File.Exists(bakPath));
            Assert.False(File.Exists(settingsCorruptPath));
            Assert.True(File.Exists(lookalike1));
            Assert.True(File.Exists(lookalike2));
            Assert.True(File.Exists(lookalike3));
            Assert.True(File.Exists(subNotesPath));

            var bytesAfter = SafeFileCleanup.TryMeasureOwnedStoreBytes(notesPath, "notes.dat", root);
            Assert.Equal(0L, bytesAfter);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void DataCategoryInfo_SizeDisplay_FormatsExpectedUnits()
    {
        var memory = new DataCategoryInfo(
            DataCategoryId.Clipboard, "Clipboard", "Desc", DataStorageKind.MemoryOnly, "In memory", null, 3, "Enabled");
        var zero = new DataCategoryInfo(
            DataCategoryId.Timer, "Timer", "Desc", DataStorageKind.PersistentFile, "timer.json", 0, null, "Default");
        var bytes = new DataCategoryInfo(
            DataCategoryId.Preferences, "Prefs", "Desc", DataStorageKind.PersistentFile, "settings.json", 512, null, "Stored");
        var kb = new DataCategoryInfo(
            DataCategoryId.Notes, "Notes", "Desc", DataStorageKind.PersistentFile, "notes.dat", 2048, 1, "1 note");

        Assert.Equal("In memory", memory.SizeDisplay);
        Assert.Equal("0 B", zero.SizeDisplay);
        Assert.Equal("512 B", bytes.SizeDisplay);
        Assert.Equal("2.0 KB", kb.SizeDisplay);
    }

    [Fact]
    public void SafeFileCleanup_RejectsUnexpectedRoot_AndPreservesBackupsWhenPrimaryLocked()
    {
        var root = Path.Combine(Path.GetTempPath(), $"moxi-lock-{Guid.NewGuid():N}");
        var otherRoot = Path.Combine(Path.GetTempPath(), $"moxi-other-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(otherRoot);

        try
        {
            var timerPath = Path.Combine(root, "timer.json");
            var backupPath = Path.Combine(root, "timer.json.corrupt-20261223100000.bak");
            File.WriteAllText(timerPath, "{}");
            File.WriteAllText(backupPath, "{}");

            var outsideResult = SafeFileCleanup.DeleteOwnedStoreFiles(timerPath, "timer.json", otherRoot);
            Assert.False(outsideResult.AllSucceeded);
            Assert.False(outsideResult.PrimaryDeletedOrAbsent);
            Assert.True(File.Exists(timerPath));

            using (new FileStream(timerPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var lockedResult = SafeFileCleanup.DeleteOwnedStoreFiles(timerPath, "timer.json", root);
                Assert.False(lockedResult.AllSucceeded);
                Assert.False(lockedResult.PrimaryDeletedOrAbsent);
                Assert.True(File.Exists(backupPath));
            }

            Assert.False(SafeFileCleanup.IsOwnedArtifactName("timer.json.personal-backup.bak", "timer.json"));
            Assert.False(SafeFileCleanup.IsOwnedArtifactName("timer.json.manual.tmp", "timer.json"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(otherRoot, recursive: true);
        }
    }

    private sealed class FakeFileSystem : IFileCleanupFileSystem
    {
        public Dictionary<string, FileAttributes> Attrs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Exception> AttrExceptions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> EnumeratedFiles { get; } = [];
        public HashSet<string> DeletedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Exception> DeleteExceptions { get; } = new(StringComparer.OrdinalIgnoreCase);

        public FileAttributes GetAttributes(string path)
        {
            if (AttrExceptions.TryGetValue(path, out var ex))
            {
                throw ex;
            }

            if (Attrs.TryGetValue(path, out var a))
            {
                return a;
            }

            throw new FileNotFoundException("Not found", path);
        }

        public IEnumerable<string> EnumerateFiles(string directory) => EnumeratedFiles;

        public void DeleteFile(string path)
        {
            if (DeleteExceptions.TryGetValue(path, out var ex))
            {
                throw ex;
            }

            DeletedFiles.Add(path);
        }

        public long GetFileLength(string path) => 128;
    }

    [Fact]
    public void SafeFileCleanup_DistinguishesConfirmedMissingFromAccessDenied_AndPartialDeletion()
    {
        var root = @"C:\MoxiTestRoot";
        var notesDir = @"C:\MoxiTestRoot\notes";
        var primary = @"C:\MoxiTestRoot\notes\notes.dat";
        var backup = @"C:\MoxiTestRoot\notes\notes.dat.corrupt-20261223100000.bak";

        // 1. Confirmed missing directory -> success and 0 bytes
        var missingFs = new FakeFileSystem();
        missingFs.Attrs[root] = FileAttributes.Directory;
        missingFs.AttrExceptions[notesDir] = new DirectoryNotFoundException();
        var missingDel = SafeFileCleanup.DeleteOwnedStoreFilesCore(primary, "notes.dat", root, missingFs);
        Assert.True(missingDel.AllSucceeded);
        Assert.True(missingDel.PrimaryDeletedOrAbsent);
        Assert.Equal(0L, SafeFileCleanup.TryMeasureOwnedStoreBytesCore(primary, "notes.dat", root, missingFs));

        // 2. Access denied on directory -> NOT treated as absent
        var deniedFs = new FakeFileSystem();
        deniedFs.Attrs[root] = FileAttributes.Directory;
        deniedFs.AttrExceptions[notesDir] = new UnauthorizedAccessException("Access denied");
        var deniedDel = SafeFileCleanup.DeleteOwnedStoreFilesCore(primary, "notes.dat", root, deniedFs);
        Assert.False(deniedDel.AllSucceeded);
        Assert.False(deniedDel.PrimaryDeletedOrAbsent);
        Assert.Null(SafeFileCleanup.TryMeasureOwnedStoreBytesCore(primary, "notes.dat", root, deniedFs));

        // 3. Partial deletion: primary deleted, backup access denied
        var partialFs = new FakeFileSystem();
        partialFs.Attrs[root] = FileAttributes.Directory;
        partialFs.Attrs[notesDir] = FileAttributes.Directory;
        partialFs.Attrs[primary] = FileAttributes.Normal;
        partialFs.Attrs[backup] = FileAttributes.Normal;
        partialFs.EnumeratedFiles.AddRange([primary, backup]);
        partialFs.DeleteExceptions[backup] = new UnauthorizedAccessException("Locked backup");

        var partialDel = SafeFileCleanup.DeleteOwnedStoreFilesCore(primary, "notes.dat", root, partialFs);
        Assert.False(partialDel.AllSucceeded);
        Assert.True(partialDel.PrimaryDeletedOrAbsent);
        Assert.Contains("notes.dat.corrupt-20261223100000.bak", partialDel.FailedNames);
        Assert.Contains(primary, partialFs.DeletedFiles);
    }
}
