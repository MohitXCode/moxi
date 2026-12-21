#if DEBUG
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using Moxi.Core.Media;

namespace Moxi.App.Preview;

/// <summary>
/// Isolated Debug-only fake media session service used strictly for local visual and interaction preview.
/// Compiled out of Release builds so no preview data ever ships in production binaries.
/// </summary>
public sealed class PreviewMediaSessionService : IMediaSessionService
{
    private readonly string _initialScenario;
    private readonly Dictionary<string, MediaSessionSnapshot> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private string _activeSessionId = string.Empty;
    private bool _disposed;

    public PreviewMediaSessionService(string? initialScenario = null)
    {
        _initialScenario = string.IsNullOrWhiteSpace(initialScenario) ? "playing" : initialScenario.Trim().ToLowerInvariant();
    }

    public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;

    public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged;

    public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;

    public IReadOnlyList<MediaSessionSummary> AvailableSessions { get; private set; } = [];

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ApplyScenario(_initialScenario);
        return Task.CompletedTask;
    }

    public void ApplyScenario(string scenario)
    {
        if (_disposed)
        {
            return;
        }

        _sessions.Clear();
        var now = DateTimeOffset.UtcNow;

        switch (scenario.Trim().ToLowerInvariant())
        {
            case "clock":
            case "none":
                _activeSessionId = string.Empty;
                PublishAll();
                return;

            case "paused":
                AddSession(
                    "spotify#1",
                    new MediaSessionSnapshot(
                        "spotify#1",
                        MediaPlaybackState.Paused,
                        new MediaTrack(
                            "Midnight Drift",
                            "Kaelen Vance",
                            "Spotify",
                            CreateGeneratedArtwork(Color.FromArgb(46, 56, 130), Color.FromArgb(148, 163, 255), Color.FromArgb(20, 24, 48)),
                            "#8B9CFF",
                            TimeSpan.FromSeconds(225),
                            TimeSpan.FromSeconds(84),
                            now),
                        new MediaCapabilities(true, true, true, true)));
                _activeSessionId = "spotify#1";
                break;

            case "missing-artwork":
                AddSession(
                    "vlc#1",
                    new MediaSessionSnapshot(
                        "vlc#1",
                        MediaPlaybackState.Playing,
                        new MediaTrack(
                            "Field Recording No. 4",
                            "Acoustic Archive",
                            "VLC",
                            null,
                            null,
                            TimeSpan.FromSeconds(312),
                            TimeSpan.FromSeconds(96),
                            now),
                        new MediaCapabilities(true, true, true, true)));
                _activeSessionId = "vlc#1";
                break;

            case "long-title":
                AddSession(
                    "applemusic#1",
                    new MediaSessionSnapshot(
                        "applemusic#1",
                        MediaPlaybackState.Playing,
                        new MediaTrack(
                            "Echoes Across the Glass Harbor (Late Night Ambient Rework — Extended Anniversary Edition)",
                            "The Northern Observatory Ensemble featuring Elena Rostova & Studio Four",
                            "Apple Music",
                            CreateGeneratedArtwork(Color.FromArgb(118, 54, 92), Color.FromArgb(232, 132, 168), Color.FromArgb(34, 18, 30)),
                            "#E884A8",
                            TimeSpan.FromSeconds(418),
                            TimeSpan.FromSeconds(172),
                            now),
                        new MediaCapabilities(true, true, true, true)));
                _activeSessionId = "applemusic#1";
                break;

            case "podcast":
                AddSession(
                    "spotify#2",
                    new MediaSessionSnapshot(
                        "spotify#2",
                        MediaPlaybackState.Playing,
                        new MediaTrack(
                            "Ep. 42 — Designing Calm Desktop Tools",
                            "Systems Craft Podcast",
                            "Spotify",
                            CreateGeneratedArtwork(Color.FromArgb(28, 92, 86), Color.FromArgb(98, 212, 198), Color.FromArgb(12, 34, 34)),
                            "#62D4C6",
                            new TimeSpan(1, 14, 22),
                            TimeSpan.FromMinutes(28) + TimeSpan.FromSeconds(14),
                            now),
                        new MediaCapabilities(true, false, false, true)));
                _activeSessionId = "spotify#2";
                break;

            case "livestream":
            case "unknown-duration":
                AddSession(
                    "chrome#1",
                    new MediaSessionSnapshot(
                        "chrome#1",
                        MediaPlaybackState.Playing,
                        new MediaTrack(
                            "Late Night Lo-Fi Radio — 24/7 Live",
                            "Signal Desk",
                            "Chrome",
                            CreateGeneratedArtwork(Color.FromArgb(156, 82, 36), Color.FromArgb(255, 178, 102), Color.FromArgb(46, 22, 12)),
                            "#FFB266",
                            TimeSpan.Zero,
                            TimeSpan.FromMinutes(19) + TimeSpan.FromSeconds(42),
                            now),
                        new MediaCapabilities(true, false, false, false)));
                _activeSessionId = "chrome#1";
                break;

            case "unsupported":
                AddSession(
                    "edge#1",
                    new MediaSessionSnapshot(
                        "edge#1",
                        MediaPlaybackState.Playing,
                        new MediaTrack(
                            "Embedded Browser Stream",
                            "Web Player",
                            "Edge",
                            CreateGeneratedArtwork(Color.FromArgb(72, 74, 84), Color.FromArgb(164, 168, 184), Color.FromArgb(24, 26, 30)),
                            "#A4A8B8",
                            TimeSpan.FromSeconds(180),
                            TimeSpan.FromSeconds(45),
                            now),
                        MediaCapabilities.None));
                _activeSessionId = "edge#1";
                break;

            case "multi-session":
                AddSession(
                    "spotify#1",
                    new MediaSessionSnapshot(
                        "spotify#1",
                        MediaPlaybackState.Playing,
                        new MediaTrack(
                            "Midnight Drift",
                            "Kaelen Vance",
                            "Spotify",
                            CreateGeneratedArtwork(Color.FromArgb(46, 56, 130), Color.FromArgb(148, 163, 255), Color.FromArgb(20, 24, 48)),
                            "#8B9CFF",
                            TimeSpan.FromSeconds(225),
                            TimeSpan.FromSeconds(84),
                            now),
                        new MediaCapabilities(true, true, true, true)));
                AddSession(
                    "chrome#1",
                    new MediaSessionSnapshot(
                        "chrome#1",
                        MediaPlaybackState.Paused,
                        new MediaTrack(
                            "Designing Calm Desktop Tools",
                            "Systems Craft",
                            "Chrome (1)",
                            CreateGeneratedArtwork(Color.FromArgb(28, 92, 86), Color.FromArgb(98, 212, 198), Color.FromArgb(12, 34, 34)),
                            "#62D4C6",
                            TimeSpan.FromSeconds(615),
                            TimeSpan.FromSeconds(120),
                            now),
                        new MediaCapabilities(true, true, true, true)));
                AddSession(
                    "chrome#2",
                    new MediaSessionSnapshot(
                        "chrome#2",
                        MediaPlaybackState.Paused,
                        new MediaTrack(
                            "Ambient Focus Stream",
                            "Signal Desk",
                            "Chrome (2)",
                            null,
                            "#FFB266",
                            TimeSpan.Zero,
                            TimeSpan.FromSeconds(54),
                            now),
                        new MediaCapabilities(true, false, false, false)));
                _activeSessionId = "spotify#1";
                break;

            case "playing":
            default:
                AddSession(
                    "spotify#1",
                    new MediaSessionSnapshot(
                        "spotify#1",
                        MediaPlaybackState.Playing,
                        new MediaTrack(
                            "Midnight Drift",
                            "Kaelen Vance",
                            "Spotify",
                            CreateGeneratedArtwork(Color.FromArgb(46, 56, 130), Color.FromArgb(148, 163, 255), Color.FromArgb(20, 24, 48)),
                            "#8B9CFF",
                            TimeSpan.FromSeconds(225),
                            TimeSpan.FromSeconds(84),
                            now),
                        new MediaCapabilities(true, true, true, true)));
                _activeSessionId = "spotify#1";
                break;
        }

        PublishAll();
    }

    public Task TogglePlayPauseAsync(CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryGetValue(_activeSessionId, out var snap) || snap.Track is null)
        {
            return Task.CompletedTask;
        }

        var now = DateTimeOffset.UtcNow;
        var pos = MediaProgressCalculator.EstimatePosition(snap, now);
        var nextState = snap.State == MediaPlaybackState.Playing ? MediaPlaybackState.Paused : MediaPlaybackState.Playing;
        _sessions[_activeSessionId] = snap with
        {
            State = nextState,
            Track = snap.Track with { Position = pos, PositionUpdatedAtUtc = now },
        };
        PublishAll();
        return Task.CompletedTask;
    }

    public Task SkipNextAsync(CancellationToken cancellationToken = default)
    {
        ApplyScenario("long-title");
        return Task.CompletedTask;
    }

    public Task SkipPreviousAsync(CancellationToken cancellationToken = default)
    {
        ApplyScenario("playing");
        return Task.CompletedTask;
    }

    public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryGetValue(_activeSessionId, out var snap) || snap.Track is null || !snap.Capabilities.CanSeek)
        {
            return Task.CompletedTask;
        }

        var clamped = MediaProgressCalculator.ClampSeekTarget(position, snap.Track.Duration);
        _sessions[_activeSessionId] = snap with
        {
            Track = snap.Track with { Position = clamped, PositionUpdatedAtUtc = DateTimeOffset.UtcNow },
        };
        PublishAll();
        return Task.CompletedTask;
    }

    public Task SelectSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (_sessions.ContainsKey(sessionId))
        {
            _activeSessionId = sessionId;
            PublishAll();
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _disposed = true;
        _sessions.Clear();
    }

    private void AddSession(string id, MediaSessionSnapshot snapshot) => _sessions[id] = snapshot;

    private void PublishAll()
    {
        var summaries = _sessions
            .Select(kvp => new MediaSessionSummary(
                kvp.Key,
                kvp.Value.Track?.SourceName ?? "Media",
                kvp.Value.State,
                string.Equals(kvp.Key, _activeSessionId, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        AvailableSessions = summaries;
        SessionsChanged?.Invoke(this, summaries);

        CurrentSnapshot = _sessions.TryGetValue(_activeSessionId, out var snap)
            ? snap
            : MediaSessionSnapshot.Empty;
        SnapshotChanged?.Invoke(this, CurrentSnapshot);
    }

    private static byte[] CreateGeneratedArtwork(Color baseDark, Color accent, Color deepBg)
    {
        using var bmp = new Bitmap(256, 256);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, 256, 256), baseDark, deepBg, 135f);
            g.FillRectangle(bg, 0, 0, 256, 256);

            using var orb = new SolidBrush(Color.FromArgb(180, accent));
            g.FillEllipse(orb, 56, 36, 152, 152);

            using var ring = new Pen(Color.FromArgb(90, 255, 255, 255), 3);
            g.DrawEllipse(ring, 38, 128, 180, 180);
        }

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}
#endif
