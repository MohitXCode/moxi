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
    private static readonly Color FallbackAccent = Color.FromRgb(0x7A, 0x97, 0xFF);
    private static readonly SolidColorBrush FrozenFallbackBrush = CreateFrozenBrush(FallbackAccent);

    private readonly IMediaSessionService _mediaService;
    private byte[]? _lastArtworkBytes;
    private string _lastAccentHex = MediaAccentPolicy.DefaultAccentHex;
    private string? _notchBackgroundHex;
    private bool _isHighContrast = System.Windows.SystemParameters.HighContrast;
    private bool _disposed;

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    [ObservableProperty]
    private bool _hasActiveMedia;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _playbackStatusText = string.Empty;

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
    [NotifyPropertyChangedFor(nameof(EffectiveAccentBrush))]
    private Brush _accentBrush = FrozenFallbackBrush;

    public Brush EffectiveAccentBrush => _isHighContrast ? System.Windows.SystemColors.HighlightBrush : AccentBrush;

    public void SetHighContrast(bool isHighContrast)
    {
        if (_isHighContrast == isHighContrast)
        {
            return;
        }

        _isHighContrast = isHighContrast;
        OnPropertyChanged(nameof(EffectiveAccentBrush));
    }

    public void SetNotchBackgroundHex(string? notchBackgroundHex)
    {
        if (string.Equals(_notchBackgroundHex, notchBackgroundHex, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _notchBackgroundHex = notchBackgroundHex;
        SetAccent(_snapshot.Track?.AccentHex, forceRecompute: true);
    }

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
    private long _seekSequence;
    private long _activeCommandId;
    private long _nextCommandId;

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

        // Reset in-flight command ownership when the active session changes so a delayed command
        // from an old session cannot block controls on the replacement session.
        if (!string.Equals(previousSessionId, snapshot.SessionId, StringComparison.Ordinal))
        {
            Interlocked.Exchange(ref _activeCommandId, 0);
        }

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
            Interlocked.Increment(ref _seekSequence);
            SeekCancelled?.Invoke(this, EventArgs.Empty);
        }

        if (!snapshot.HasActiveSession || snapshot.Track is null)
        {
            HasActiveMedia = false;
            IsPlaying = false;
            IsPaused = false;
            PlaybackStatusText = string.Empty;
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
        IsPaused = snapshot.State != MediaPlaybackState.Playing;
        PlaybackStatusText = snapshot.State switch
        {
            MediaPlaybackState.Playing => "Playing",
            MediaPlaybackState.Paused => "Paused",
            MediaPlaybackState.Stopped => "Stopped",
            _ => string.Empty,
        };
        Title = MediaAccentPolicy.NormalizeTitle(track.Title);
        Artist = MediaAccentPolicy.NormalizeArtist(track.Artist);
        SourceName = MediaAccentPolicy.NormalizeSource(track.SourceName);

        CanPlayPause = snapshot.Capabilities.CanPlayPause;
        CanSkipNext = snapshot.Capabilities.CanSkipNext;
        CanSkipPrevious = snapshot.Capabilities.CanSkipPrevious;
        CanSeek = snapshot.Capabilities.CanSeek && track.HasKnownDuration;
        HasKnownDuration = track.HasKnownDuration;
        DurationText = track.HasKnownDuration ? MediaProgressCalculator.FormatTime(track.Duration) : "Live";

        if (!AreSameArtworkBytes(_lastArtworkBytes, track.ArtworkBytes))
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
        Interlocked.Increment(ref _seekSequence);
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

        var seq = Interlocked.Read(ref _seekSequence);
        var sessionId = _snapshot.SessionId;
        _isUserSeeking = false;
        if (!_snapshot.HasActiveSession || _snapshot.Track is null || !CanSeek)
        {
            return;
        }

        var target = MediaProgressCalculator.FractionToPosition(fraction, _snapshot.Track.Duration);
        try
        {
            await _mediaService.SeekAsync(target);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Swallow native rejection/disappearance and reconcile timeline below if still on same session.
        }

        if (_disposed || seq != Interlocked.Read(ref _seekSequence) || !string.Equals(sessionId, _snapshot.SessionId, StringComparison.Ordinal))
        {
            return;
        }

        RefreshProgress(DateTimeOffset.UtcNow);
    }

    public void CancelSeek()
    {
        if (!_isUserSeeking)
        {
            return;
        }

        _isUserSeeking = false;
        Interlocked.Increment(ref _seekSequence);
        RefreshProgress(DateTimeOffset.UtcNow);
        SeekCancelled?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private Task TogglePlayPauseAsync() =>
        ExecutePlaybackCommandAsync(CanPlayPause, () => _mediaService.TogglePlayPauseAsync());

    [RelayCommand]
    private Task SkipNextAsync() =>
        ExecutePlaybackCommandAsync(CanSkipNext, () => _mediaService.SkipNextAsync());

    [RelayCommand]
    private Task SkipPreviousAsync() =>
        ExecutePlaybackCommandAsync(CanSkipPrevious, () => _mediaService.SkipPreviousAsync());

    private async Task ExecutePlaybackCommandAsync(bool canExecute, Func<Task> operation)
    {
        if (_disposed || !canExecute)
        {
            return;
        }

        var commandId = Interlocked.Increment(ref _nextCommandId);
        if (Interlocked.CompareExchange(ref _activeCommandId, commandId, 0) != 0)
        {
            return;
        }

        try
        {
            await operation();
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Native session disappearance, cancellation, or COM rejection is reconciled via snapshot events.
        }
        finally
        {
            Interlocked.CompareExchange(ref _activeCommandId, 0, commandId);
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

    private void SetAccent(string? hex, bool forceRecompute = false)
    {
        var safeHex = MediaAccentPolicy.ResolveSafeAccentHex(hex, _notchBackgroundHex);
        if (!forceRecompute && string.Equals(_lastAccentHex, safeHex, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastAccentHex = safeHex;
        var color = FallbackAccent;
        try
        {
            if (ColorConverter.ConvertFromString(safeHex) is Color parsed)
            {
                color = parsed;
            }
        }
        catch (FormatException)
        {
            color = FallbackAccent;
        }

        AccentBrush = CreateFrozenBrush(color);
    }

    private static bool AreSameArtworkBytes(byte[]? left, byte[]? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Length != right.Length)
        {
            return false;
        }

        return left.Length <= 65536 && left.AsSpan().SequenceEqual(right);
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
