using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using Moxi.Core.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Moxi.Platform.Windows.Media;

/// <summary>
/// Event-driven Windows GSMTC implementation of <see cref="IMediaSessionService"/>.
/// Keeps only the active track's artwork bytes cached and cancels obsolete metadata fetches.
/// </summary>
public sealed class WindowsMediaSessionService : IMediaSessionService
{
    private const string DefaultAccentHex = "#8B9CFF";

    private readonly Lock _gate = new();
    private readonly List<(string SessionId, string AppId, GlobalSystemMediaTransportControlsSession Session)> _trackedSessions = [];
    private readonly SessionTitleCache _titleCache = new();
    private int _nextSessionSequence;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private string? _userSelectedSessionId;
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _titleRefreshCts;
    private long _refreshVersion;
    private bool _disposed;

    // Single-entry artwork cache keyed by session|title|artist to avoid repeated decoding or unbounded growth.
    private string? _cachedArtworkKey;
    private byte[]? _cachedArtworkBytes;
    private string? _cachedAccentHex;

    public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;

    public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged;

    public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;

    public IReadOnlyList<MediaSessionSummary> AvailableSessions { get; private set; } = [];

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _manager is not null)
        {
            return;
        }

        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _manager = manager;
            _manager.CurrentSessionChanged += OnManagerSessionsChanged;
            _manager.SessionsChanged += OnManagerSessionsChanged;

            SyncActiveSession();
            await RefreshSnapshotAsync();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException or FileNotFoundException or TypeLoadException)
        {
            PublishSnapshot(MediaSessionSnapshot.Empty);
        }
    }

    public async Task TogglePlayPauseAsync(CancellationToken cancellationToken = default)
    {
        var session = _activeSession;
        if (session is null || _disposed)
        {
            return;
        }

        try
        {
            var succeeded = await session.TryTogglePlayPauseAsync();
            if (!succeeded && !_disposed && ReferenceEquals(_activeSession, session))
            {
                await RefreshSnapshotAsync();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (!_disposed && ReferenceEquals(_activeSession, session))
            {
                await HandleSessionLostAsync();
            }
        }
    }

    public async Task SkipNextAsync(CancellationToken cancellationToken = default)
    {
        var session = _activeSession;
        if (session is null || _disposed)
        {
            return;
        }

        try
        {
            var succeeded = await session.TrySkipNextAsync();
            if (!succeeded && !_disposed && ReferenceEquals(_activeSession, session))
            {
                await RefreshSnapshotAsync();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (!_disposed && ReferenceEquals(_activeSession, session))
            {
                await HandleSessionLostAsync();
            }
        }
    }

    public async Task SkipPreviousAsync(CancellationToken cancellationToken = default)
    {
        var session = _activeSession;
        if (session is null || _disposed)
        {
            return;
        }

        try
        {
            var succeeded = await session.TrySkipPreviousAsync();
            if (!succeeded && !_disposed && ReferenceEquals(_activeSession, session))
            {
                await RefreshSnapshotAsync();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (!_disposed && ReferenceEquals(_activeSession, session))
            {
                await HandleSessionLostAsync();
            }
        }
    }

    public async Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        var session = _activeSession;
        var snapshot = CurrentSnapshot;
        if (session is null || snapshot.Track is null || !snapshot.Capabilities.CanSeek || !snapshot.Track.HasKnownDuration || _disposed)
        {
            return;
        }

        var clamped = MediaProgressCalculator.ClampSeekTarget(position, snapshot.Track.Duration);
        try
        {
            var succeeded = await session.TryChangePlaybackPositionAsync(clamped.Ticks);
            if (!succeeded && !_disposed && ReferenceEquals(_activeSession, session))
            {
                await RefreshSnapshotAsync();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (!_disposed && ReferenceEquals(_activeSession, session))
            {
                await HandleSessionLostAsync();
            }
        }
    }

    public async Task SelectSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        _userSelectedSessionId = sessionId;
        SyncActiveSession();
        await RefreshSnapshotAsync();
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _manager is null || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        SyncActiveSession();
        await RefreshSnapshotAsync();
        await RefreshTrackedSessionTitlesAsync(cancellationToken);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingRefresh();
        DetachSession(_activeSession);
        _activeSession = null;

        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnManagerSessionsChanged;
            _manager.SessionsChanged -= OnManagerSessionsChanged;
            _manager = null;
        }

        _cachedArtworkKey = null;
        _cachedArtworkBytes = null;
        _cachedAccentHex = null;
        _titleCache.Clear();
        _trackedSessions.Clear();
    }

    private void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        SyncActiveSession();
        _ = RefreshSnapshotAsync();
    }

    private void OnSessionPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        _ = RefreshSnapshotAsync();
    }

    private void SyncActiveSession()
    {
        var manager = _manager;
        if (manager is null)
        {
            DetachSession(_activeSession);
            _activeSession = null;
            PublishSessions([]);
            return;
        }

        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
        try
        {
            sessions = manager.GetSessions();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            DetachSession(_activeSession);
            _activeSession = null;
            PublishSessions([]);
            return;
        }

        // Reconcile tracked session identities by underlying session instance so duplicate AppUserModelIds
        // (e.g., two Chrome tabs) remain uniquely addressable without relying on collection indexes.
        var activeEntries = new List<(string SessionId, string AppId, GlobalSystemMediaTransportControlsSession Session)>(sessions.Count);
        foreach (var s in sessions)
        {
            var existing = _trackedSessions.FirstOrDefault(e => ReferenceEquals(e.Session, s) || e.Session.Equals(s));
            if (existing.Session is not null)
            {
                activeEntries.Add((existing.SessionId, existing.AppId, s));
            }
            else
            {
                var seq = Interlocked.Increment(ref _nextSessionSequence);
                var appId = s.SourceAppUserModelId ?? string.Empty;
                activeEntries.Add(($"{appId}#{seq}", appId, s));
            }
        }

        _trackedSessions.Clear();
        _trackedSessions.AddRange(activeEntries);

        (string SessionId, string AppId, GlobalSystemMediaTransportControlsSession Session) selected = default;
        if (!string.IsNullOrEmpty(_userSelectedSessionId))
        {
            selected = activeEntries.FirstOrDefault(e => string.Equals(e.SessionId, _userSelectedSessionId, StringComparison.OrdinalIgnoreCase));
            if (selected.Session is null)
            {
                _userSelectedSessionId = null;
            }
        }

        if (selected.Session is null)
        {
            var current = SafeGetCurrentSession(manager);
            if (current is not null)
            {
                selected = activeEntries.FirstOrDefault(e => ReferenceEquals(e.Session, current) || e.Session.Equals(current));
            }
        }

        if (selected.Session is null && activeEntries.Count > 0)
        {
            selected = activeEntries[0];
        }

        var next = selected.Session;
        if (!ReferenceEquals(_activeSession, next))
        {
            DetachSession(_activeSession);
            _activeSession = next;
            AttachSession(_activeSession);
        }

        var appCounts = activeEntries
            .GroupBy(static e => FormatSourceName(e.AppId), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var seenCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        _titleCache.ReconcileActiveSessions(activeEntries.Select(static e => (e.SessionId, (object)e.Session)));

        var summaries = new List<MediaSessionSummary>(activeEntries.Count);
        foreach (var entry in activeEntries)
        {
            var baseName = FormatSourceName(entry.AppId);
            string displayName = baseName;
            if (appCounts.TryGetValue(baseName, out var total) && total > 1)
            {
                var idx = seenCounts.GetValueOrDefault(baseName, 0) + 1;
                seenCounts[baseName] = idx;
                displayName = $"{baseName} ({idx})";
            }

            var cachedTitle = _titleCache.GetTitleOrEmpty(entry.SessionId);
            summaries.Add(new MediaSessionSummary(
                SessionId: entry.SessionId,
                SourceName: displayName,
                State: MapPlaybackState(SafeGetPlaybackStatus(entry.Session)),
                IsCurrent: ReferenceEquals(entry.Session, _activeSession),
                TrackTitle: cachedTitle));
        }

        PublishSessions(summaries);
    }

    private async Task RefreshTrackedSessionTitlesAsync(CancellationToken cancellationToken)
    {
        CancellationToken linkedToken;
        lock (_gate)
        {
            _titleRefreshCts?.Cancel();
            _titleRefreshCts?.Dispose();
            _titleRefreshCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedToken = _titleRefreshCts.Token;
        }

        var epoch = _titleCache.BeginRefreshEpoch();
        var snapshotEntries = _trackedSessions.ToList();
        var updated = false;

        foreach (var entry in snapshotEntries)
        {
            if (_disposed || linkedToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                var props = await entry.Session.TryGetMediaPropertiesAsync();
                if (_disposed || linkedToken.IsCancellationRequested)
                {
                    return;
                }

                if (_titleCache.TryApplyRefreshedTitle(epoch, entry.SessionId, entry.Session, props?.Title))
                {
                    updated = true;
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        if (updated && !_disposed && !linkedToken.IsCancellationRequested)
        {
            SyncActiveSession();
        }
    }

    private async Task RefreshSnapshotAsync()
    {
        if (_disposed)
        {
            return;
        }

        var version = Interlocked.Increment(ref _refreshVersion);
        CancellationToken token;
        lock (_gate)
        {
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = new CancellationTokenSource();
            token = _refreshCts.Token;
        }

        var session = _activeSession;
        if (session is null)
        {
            ClearArtworkCache();
            PublishSnapshot(MediaSessionSnapshot.Empty);
            return;
        }

        try
        {
            var playbackInfo = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var properties = await session.TryGetMediaPropertiesAsync();

            if (_disposed || token.IsCancellationRequested || version != Interlocked.Read(ref _refreshVersion))
            {
                return;
            }

            var trackedEntry = _trackedSessions.FirstOrDefault(e => ReferenceEquals(e.Session, session) || e.Session.Equals(session));
            var sessionId = !string.IsNullOrEmpty(trackedEntry.SessionId) ? trackedEntry.SessionId : session.SourceAppUserModelId;
            var matchedSummary = AvailableSessions.FirstOrDefault(s => string.Equals(s.SessionId, sessionId, StringComparison.OrdinalIgnoreCase));
            var sourceName = matchedSummary is not null ? matchedSummary.SourceName : FormatSourceName(session.SourceAppUserModelId);
            var title = string.IsNullOrWhiteSpace(properties?.Title) ? "Unknown title" : properties.Title.Trim();
            _titleCache.SetActiveSessionTitle(sessionId, session, properties?.Title);
            var artist = string.IsNullOrWhiteSpace(properties?.Artist)
                ? (string.IsNullOrWhiteSpace(properties?.AlbumTitle) ? sourceName : properties.AlbumTitle.Trim())
                : properties.Artist.Trim();

            var artworkKey = $"{sessionId}|{title}|{artist}";
            byte[]? artworkBytes;
            string? accentHex;

            if (string.Equals(_cachedArtworkKey, artworkKey, StringComparison.Ordinal))
            {
                artworkBytes = _cachedArtworkBytes;
                accentHex = _cachedAccentHex;
            }
            else
            {
                artworkBytes = await ReadThumbnailBytesAsync(properties?.Thumbnail, token);
                if (_disposed || token.IsCancellationRequested || version != Interlocked.Read(ref _refreshVersion))
                {
                    return;
                }

                accentHex = ExtractAccentHex(artworkBytes);
                _cachedArtworkKey = artworkKey;
                _cachedArtworkBytes = artworkBytes;
                _cachedAccentHex = accentHex;
            }

            var duration = timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;
            var position = timeline.Position >= timeline.StartTime
                ? timeline.Position - timeline.StartTime
                : timeline.Position;

            var controls = playbackInfo.Controls;
            var capabilities = new MediaCapabilities(
                CanPlayPause: controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
                CanSkipNext: controls.IsNextEnabled,
                CanSkipPrevious: controls.IsPreviousEnabled,
                CanSeek: controls.IsPlaybackPositionEnabled && duration > TimeSpan.Zero);

            var state = MapPlaybackState(playbackInfo.PlaybackStatus);
            var track = new MediaTrack(
                Title: title,
                Artist: artist,
                SourceName: sourceName,
                ArtworkBytes: artworkBytes,
                AccentHex: accentHex,
                Duration: duration,
                Position: position < TimeSpan.Zero ? TimeSpan.Zero : position,
                PositionUpdatedAtUtc: timeline.LastUpdatedTime.Year > 1970
                    ? timeline.LastUpdatedTime.ToUniversalTime()
                    : DateTimeOffset.UtcNow);

            PublishSnapshot(new MediaSessionSnapshot(sessionId, state, track, capabilities));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or OperationCanceledException)
        {
            if (!_disposed && version == Interlocked.Read(ref _refreshVersion))
            {
                await HandleSessionLostAsync();
            }
        }
    }

    private async Task HandleSessionLostAsync()
    {
        SyncActiveSession();
        if (_activeSession is null)
        {
            ClearArtworkCache();
            PublishSnapshot(MediaSessionSnapshot.Empty);
        }
        else
        {
            await RefreshSnapshotAsync();
        }
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null)
        {
            return;
        }

        session.MediaPropertiesChanged += OnSessionPropertiesChanged;
        session.PlaybackInfoChanged += OnSessionPropertiesChanged;
        session.TimelinePropertiesChanged += OnSessionPropertiesChanged;
    }

    private void DetachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            session.MediaPropertiesChanged -= OnSessionPropertiesChanged;
            session.PlaybackInfoChanged -= OnSessionPropertiesChanged;
            session.TimelinePropertiesChanged -= OnSessionPropertiesChanged;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // Session already torn down by the OS.
        }
    }

    private void CancelPendingRefresh()
    {
        lock (_gate)
        {
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = null;

            _titleRefreshCts?.Cancel();
            _titleRefreshCts?.Dispose();
            _titleRefreshCts = null;
        }
    }

    private void ClearArtworkCache()
    {
        _cachedArtworkKey = null;
        _cachedArtworkBytes = null;
        _cachedAccentHex = null;
    }

    private void PublishSnapshot(MediaSessionSnapshot snapshot)
    {
        CurrentSnapshot = snapshot;
        SnapshotChanged?.Invoke(this, snapshot);
    }

    private void PublishSessions(IReadOnlyList<MediaSessionSummary> sessions)
    {
        AvailableSessions = sessions;
        SessionsChanged?.Invoke(this, sessions);
    }

    private static GlobalSystemMediaTransportControlsSession? SafeGetCurrentSession(
        GlobalSystemMediaTransportControlsSessionManager manager)
    {
        try
        {
            return manager.GetCurrentSession();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return null;
        }
    }

    private static GlobalSystemMediaTransportControlsSessionPlaybackStatus SafeGetPlaybackStatus(
        GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo().PlaybackStatus;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
        }
    }

    private static MediaPlaybackState MapPlaybackState(
        GlobalSystemMediaTransportControlsSessionPlaybackStatus status) => status switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => MediaPlaybackState.Stopped,
            _ => MediaPlaybackState.None,
        };

    private static async Task<byte[]?> ReadThumbnailBytesAsync(
        IRandomAccessStreamReference? thumbnail,
        CancellationToken cancellationToken)
    {
        if (thumbnail is null)
        {
            return null;
        }

        using var stream = await thumbnail.OpenReadAsync();
        if (stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var netStream = stream.AsStreamForRead();
        using var memory = new MemoryStream((int)Math.Min(stream.Size, 256 * 1024));
        await netStream.CopyToAsync(memory, cancellationToken);
        return memory.ToArray();
    }

    private static string ExtractAccentHex(byte[]? artworkBytes)
    {
        if (artworkBytes is null || artworkBytes.Length == 0)
        {
            return DefaultAccentHex;
        }

        try
        {
            using var memory = new MemoryStream(artworkBytes);
            using var source = new Bitmap(memory);
            using var tiny = new Bitmap(12, 12);
            using (var g = Graphics.FromImage(tiny))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(source, 0, 0, 12, 12);
            }

            double rSum = 0;
            double gSum = 0;
            double bSum = 0;
            var count = 0;

            for (var y = 0; y < 12; y++)
            {
                for (var x = 0; x < 12; x++)
                {
                    var p = tiny.GetPixel(x, y);
                    var max = Math.Max(p.R, Math.Max(p.G, p.B));
                    var min = Math.Min(p.R, Math.Min(p.G, p.B));
                    var sat = max == 0 ? 0 : (max - min) / (double)max;

                    if (max >= 70 && sat >= 0.25)
                    {
                        rSum += p.R;
                        gSum += p.G;
                        bSum += p.B;
                        count++;
                    }
                }
            }

            if (count == 0)
            {
                return DefaultAccentHex;
            }

            // Lift dark accents slightly so progress bars and dots keep clear contrast on #050505.
            var r = Math.Clamp((int)Math.Round(rSum / count), 96, 240);
            var gVal = Math.Clamp((int)Math.Round(gSum / count), 96, 240);
            var b = Math.Clamp((int)Math.Round(bSum / count), 96, 240);
            return MediaAccentPolicy.ResolveSafeAccentHex($"#{r:X2}{gVal:X2}{b:X2}");
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException)
        {
            return MediaAccentPolicy.DefaultAccentHex;
        }
    }

    internal static string FormatSourceName(string? appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId))
        {
            return "Media";
        }

        var id = appUserModelId;
        if (id.Contains("spotify", StringComparison.OrdinalIgnoreCase))
        {
            return "Spotify";
        }

        if (id.Contains("msedge", StringComparison.OrdinalIgnoreCase))
        {
            return "Edge";
        }

        if (id.Contains("chrome", StringComparison.OrdinalIgnoreCase))
        {
            return "Chrome";
        }

        if (id.Contains("firefox", StringComparison.OrdinalIgnoreCase))
        {
            return "Firefox";
        }

        if (id.Contains("applemusic", StringComparison.OrdinalIgnoreCase) || id.Contains("itunes", StringComparison.OrdinalIgnoreCase))
        {
            return "Apple Music";
        }

        if (id.Contains("vlc", StringComparison.OrdinalIgnoreCase))
        {
            return "VLC";
        }

        if (id.Contains("zunemusic", StringComparison.OrdinalIgnoreCase) || id.Contains("mediaplayer", StringComparison.OrdinalIgnoreCase))
        {
            return "Media Player";
        }

        var file = Path.GetFileNameWithoutExtension(id);
        var bang = file.IndexOf('!');
        if (bang >= 0)
        {
            file = file[..bang];
        }

        return string.IsNullOrWhiteSpace(file) ? "Media" : file;
    }
}
