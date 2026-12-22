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
            MonitorMode: "Primary",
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
            var tmpPath = Path.Combine(root, "notes.dat.tmp");
            var bakPath = Path.Combine(root, "notes.dat.bak");
            var corruptPath = Path.Combine(root, "notes.dat.corrupt.bak");
            var unrelatedPath = Path.Combine(root, "keep.txt");
            var subNotesPath = Path.Combine(sub, "notes.dat");

            File.WriteAllText(notesPath, "12345");
            File.WriteAllText(tmpPath, "67");
            File.WriteAllText(bakPath, "8");
            File.WriteAllText(corruptPath, "90");
            File.WriteAllText(unrelatedPath, "do-not-delete");
            File.WriteAllText(subNotesPath, "nested-do-not-delete");

            var bytesBefore = SafeFileCleanup.TryMeasureOwnedStoreBytes(notesPath, "notes.dat");
            Assert.Equal(10L, bytesBefore);

            var (ok, failed) = SafeFileCleanup.DeleteOwnedStoreFiles(notesPath, "notes.dat");
            Assert.True(ok);
            Assert.Empty(failed);

            Assert.False(File.Exists(notesPath));
            Assert.False(File.Exists(tmpPath));
            Assert.False(File.Exists(bakPath));
            Assert.False(File.Exists(corruptPath));
            Assert.True(File.Exists(unrelatedPath));
            Assert.True(File.Exists(subNotesPath));

            var bytesAfter = SafeFileCleanup.TryMeasureOwnedStoreBytes(notesPath, "notes.dat");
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
}
