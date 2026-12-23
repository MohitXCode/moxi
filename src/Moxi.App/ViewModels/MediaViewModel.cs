using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Media;

namespace Moxi.App.ViewModels;

/// <summary>
/// Presentation view model for active Windows media playback inside the Moxi notch.
/// </summary>
public sealed partial class MediaViewModel : ObservableObject, IDisposable
{
    private static readonly Color FallbackAccent = Color.FromRgb(0x8B, 0x9C, 0xFF);

    private readonly IMediaSessionService _mediaService;
    private byte[]? _lastArtworkBytes;
    private bool _disposed;

    [ObservableProperty]
    private bool _hasActiveMedia;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _artist = string.Empty;

    [ObservableProperty]
    private string _sourceName = string.Empty;

    [ObservableProperty]
    private ImageSource? _artwork;

    [ObservableProperty]
    private bool _hasArtwork;

    [ObservableProperty]
    private Brush _accentBrush = new SolidColorBrush(FallbackAccent);

    [ObservableProperty]
    private bool _canPlayPause;

    [ObservableProperty]
    private bool _canSkipNext;

    [ObservableProperty]
    private bool _canSkipPrevious;

    [ObservableProperty]
    private bool _canSeek;

    [ObservableProperty]
    private bool _hasKnownDuration;

    [ObservableProperty]
    private double _progressFraction;

    [ObservableProperty]
    private string _elapsedText = "0:00";

    [ObservableProperty]
    private string _durationText = "0:00";

    [ObservableProperty]
    private bool _hasMultipleSessions;

    [ObservableProperty]
    private IReadOnlyList<MediaSessionSummary> _availableSessions = [];

    private MediaSessionSnapshot _snapshot = MediaSessionSnapshot.Empty;
    private bool _isUserSeeking;
    private long _snapshotSequence;

    public event EventHandler? SeekCancelled;

    public bool IsUserSeeking => _isUserSeeking;

    public Task RefreshAsync(CancellationToken cancellationToken = default) =>
        _disposed ? Task.CompletedTask : _mediaService.RefreshAsync(cancellationToken);

    public MediaViewModel(IMediaSessionService mediaService)
    {
        _mediaService = mediaService;
        _mediaService.SnapshotChanged += OnSnapshotChanged;
        _mediaService.SessionsChanged += OnSessionsChanged;
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        _mediaService.InitializeAsync(cancellationToken);

    public void ApplySnapshot(MediaSessionSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        var previousSessionId = _snapshot.SessionId;
        var previousTitle = _snapshot.Track?.Title;
        var previousArtist = _snapshot.Track?.Artist;
        _snapshot = snapshot;

        // If the session or track changes mid-seek, cancel seeking cleanly so stale seek commits cannot target the new track.
        if (_isUserSeeking && (
            !snapshot.HasActiveSession ||
            snapshot.Track is null ||
            !snapshot.Capabilities.CanSeek ||
            !snapshot.Track.HasKnownDuration ||
            !string.Equals(previousSessionId, snapshot.SessionId, StringComparison.Ordinal) ||
            !string.Equals(previousTitle, snapshot.Track.Title, StringComparison.Ordinal) ||
            !string.Equals(previousArtist, snapshot.Track.Artist, StringComparison.Ordinal)))
        {
            _isUserSeeking = false;
            SeekCancelled?.Invoke(this, EventArgs.Empty);
        }

        if (!snapshot.HasActiveSession || snapshot.Track is null)
        {
            HasActiveMedia = false;
            IsPlaying = false;
            IsPaused = false;
            Title = string.Empty;
            Artist = string.Empty;
            SourceName = string.Empty;
            Artwork = null;
            HasArtwork = false;
            _lastArtworkBytes = null;
            CanPlayPause = false;
            CanSkipNext = false;
            CanSkipPrevious = false;
            CanSeek = false;
            HasKnownDuration = false;
            ProgressFraction = 0;
            ElapsedText = "0:00";
            DurationText = "0:00";
            SetAccent(null);
            return;
        }

        var track = snapshot.Track;
        HasActiveMedia = true;
        IsPlaying = snapshot.State == MediaPlaybackState.Playing;
        IsPaused = snapshot.State == MediaPlaybackState.Paused;
        Title = track.Title;
        Artist = track.Artist;
        SourceName = track.SourceName;

        CanPlayPause = snapshot.Capabilities.CanPlayPause;
        CanSkipNext = snapshot.Capabilities.CanSkipNext;
        CanSkipPrevious = snapshot.Capabilities.CanSkipPrevious;
        CanSeek = snapshot.Capabilities.CanSeek && track.HasKnownDuration;
        HasKnownDuration = track.HasKnownDuration;
        DurationText = track.HasKnownDuration ? MediaProgressCalculator.FormatTime(track.Duration) : "Live";

        if (!ReferenceEquals(_lastArtworkBytes, track.ArtworkBytes))
        {
            _lastArtworkBytes = track.ArtworkBytes;
            Artwork = DecodeArtwork(track.ArtworkBytes);
            HasArtwork = Artwork is not null;
        }

        SetAccent(track.AccentHex);
        RefreshProgress(DateTimeOffset.UtcNow);
    }

    public void RefreshProgress(DateTimeOffset nowUtc)
    {
        if (_isUserSeeking || !_snapshot.HasActiveSession || _snapshot.Track is null)
        {
            return;
        }

        var pos = MediaProgressCalculator.EstimatePosition(_snapshot, nowUtc);
        ElapsedText = MediaProgressCalculator.FormatTime(pos);
        ProgressFraction = MediaProgressCalculator.CalculateFraction(pos, _snapshot.Track.Duration);
    }

    public void BeginSeek()
    {
        if (!CanSeek)
        {
            return;
        }

        _isUserSeeking = true;
    }

    public void PreviewSeek(double fraction)
    {
        if (!_snapshot.HasActiveSession || _snapshot.Track is null || !_snapshot.Track.HasKnownDuration)
        {
            return;
        }

        var clamped = Math.Clamp(fraction, 0.0, 1.0);
        ProgressFraction = clamped;
        ElapsedText = MediaProgressCalculator.FormatTime(
            MediaProgressCalculator.FractionToPosition(clamped, _snapshot.Track.Duration));
    }

    public async Task CommitSeekAsync(double fraction)
    {
        if (!_isUserSeeking)
        {
            return;
        }

        _isUserSeeking = false;
        if (!_snapshot.HasActiveSession || _snapshot.Track is null || !CanSeek)
        {
            return;
        }

        var target = MediaProgressCalculator.FractionToPosition(fraction, _snapshot.Track.Duration);
        await _mediaService.SeekAsync(target);
    }

    public void CancelSeek()
    {
        if (!_isUserSeeking)
        {
            return;
        }

        _isUserSeeking = false;
        RefreshProgress(DateTimeOffset.UtcNow);
        SeekCancelled?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task TogglePlayPauseAsync()
    {
        if (CanPlayPause)
        {
            await _mediaService.TogglePlayPauseAsync();
        }
    }

    [RelayCommand]
    private async Task SkipNextAsync()
    {
        if (CanSkipNext)
        {
            await _mediaService.SkipNextAsync();
        }
    }

    [RelayCommand]
    private async Task SkipPreviousAsync()
    {
        if (CanSkipPrevious)
        {
            await _mediaService.SkipPreviousAsync();
        }
    }

    public async Task SelectSessionAsync(string sessionId)
    {
        await _mediaService.SelectSessionAsync(sessionId);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _mediaService.SnapshotChanged -= OnSnapshotChanged;
        _mediaService.SessionsChanged -= OnSessionsChanged;
        _disposed = true;
    }

    private void OnSnapshotChanged(object? sender, MediaSessionSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _snapshotSequence);
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (!_disposed && seq == Interlocked.Read(ref _snapshotSequence))
                {
                    ApplySnapshot(snapshot);
                }
            });
            return;
        }

        ApplySnapshot(snapshot);
    }

    private void OnSessionsChanged(object? sender, IReadOnlyList<MediaSessionSummary> sessions)
    {
        if (_disposed)
        {
            return;
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    ApplySessions(sessions);
                }
            });
            return;
        }

        ApplySessions(sessions);
    }

    private void ApplySessions(IReadOnlyList<MediaSessionSummary> sessions)
    {
        AvailableSessions = sessions;
        HasMultipleSessions = sessions.Count > 1;
    }

    private void SetAccent(string? hex)
    {
        var color = FallbackAccent;
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color parsed)
                {
                    color = parsed;
                }
            }
            catch (FormatException)
            {
                color = FallbackAccent;
            }
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        AccentBrush = brush;
    }

    private static BitmapImage? DecodeArtwork(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(bytes);
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 144;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
