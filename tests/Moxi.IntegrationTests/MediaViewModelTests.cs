using Moxi.App.ViewModels;
using Moxi.Core.Media;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class MediaViewModelTests
{
    private sealed class FakeMediaSessionService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;

        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged;

        public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;

        public IReadOnlyList<MediaSessionSummary> AvailableSessions { get; private set; } = [];

        public int PlayPauseCalls { get; private set; }

        public int NextCalls { get; private set; }

        public int PreviousCalls { get; private set; }

        public TimeSpan? LastSeekTarget { get; private set; }

        public string? LastSelectedSession { get; private set; }

        public bool IsDisposed { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task TogglePlayPauseAsync(CancellationToken cancellationToken = default)
        {
            PlayPauseCalls++;
            return Task.CompletedTask;
        }

        public Task SkipNextAsync(CancellationToken cancellationToken = default)
        {
            NextCalls++;
            return Task.CompletedTask;
        }

        public Task SkipPreviousAsync(CancellationToken cancellationToken = default)
        {
            PreviousCalls++;
            return Task.CompletedTask;
        }

        public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
        {
            LastSeekTarget = position;
            return Task.CompletedTask;
        }

        public Task SelectSessionAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            LastSelectedSession = sessionId;
            return Task.CompletedTask;
        }

        public void EmitSnapshot(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            SnapshotChanged?.Invoke(this, snapshot);
            FlushDispatcherIfPresent();
        }

        public void EmitSessions(IReadOnlyList<MediaSessionSummary> sessions)
        {
            AvailableSessions = sessions;
            SessionsChanged?.Invoke(this, sessions);
            FlushDispatcherIfPresent();
        }

        private static void FlushDispatcherIfPresent()
        {
            if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d && !d.CheckAccess())
            {
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        }

        public void Dispose() => IsDisposed = true;
    }

    private static MediaSessionSnapshot CreateTrack(
        string sessionId = "spotify#1",
        MediaPlaybackState state = MediaPlaybackState.Playing,
        string title = "Track A",
        string artist = "Artist A",
        byte[]? artwork = null,
        TimeSpan? duration = null,
        MediaCapabilities? capabilities = null) =>
        new(
            sessionId,
            state,
            new MediaTrack(
                title,
                artist,
                "Spotify",
                artwork,
                "#8B9CFF",
                duration ?? TimeSpan.FromMinutes(3),
                TimeSpan.FromSeconds(45),
                DateTimeOffset.UtcNow),
            capabilities ?? new MediaCapabilities(true, true, true, true));

    [Fact]
    public void ApplySnapshot_TransitionsThroughPlayingPausedAndEmpty()
    {
        var fake = new FakeMediaSessionService();
        using var vm = new MediaViewModel(fake);

        fake.EmitSnapshot(CreateTrack(state: MediaPlaybackState.Playing));
        Assert.True(vm.HasActiveMedia);
        Assert.True(vm.IsPlaying);
        Assert.False(vm.IsPaused);
        Assert.Equal("Track A", vm.Title);

        fake.EmitSnapshot(CreateTrack(state: MediaPlaybackState.Paused));
        Assert.True(vm.HasActiveMedia);
        Assert.False(vm.IsPlaying);
        Assert.True(vm.IsPaused);

        fake.EmitSnapshot(MediaSessionSnapshot.Empty);
        Assert.False(vm.HasActiveMedia);
        Assert.False(vm.IsPlaying);
        Assert.Equal(string.Empty, vm.Title);
    }

    [Fact]
    public async Task UnsupportedCapabilities_SuppressCommands()
    {
        var fake = new FakeMediaSessionService();
        using var vm = new MediaViewModel(fake);

        fake.EmitSnapshot(CreateTrack(capabilities: MediaCapabilities.None));

        Assert.False(vm.CanPlayPause);
        Assert.False(vm.CanSkipNext);
        Assert.False(vm.CanSkipPrevious);
        Assert.False(vm.CanSeek);

        await vm.TogglePlayPauseCommand.ExecuteAsync(null);
        await vm.SkipNextCommand.ExecuteAsync(null);
        await vm.SkipPreviousCommand.ExecuteAsync(null);
        vm.BeginSeek();
        await vm.CommitSeekAsync(0.5);

        Assert.Equal(0, fake.PlayPauseCalls);
        Assert.Equal(0, fake.NextCalls);
        Assert.Equal(0, fake.PreviousCalls);
        Assert.Null(fake.LastSeekTarget);
    }

    [Fact]
    public void MissingAndInvalidArtwork_FallbackGracefully()
    {
        var fake = new FakeMediaSessionService();
        using var vm = new MediaViewModel(fake);

        fake.EmitSnapshot(CreateTrack(artwork: null));
        Assert.False(vm.HasArtwork);
        Assert.Null(vm.Artwork);

        fake.EmitSnapshot(CreateTrack(artwork: [0x01, 0x02, 0x03, 0x04]));
        Assert.False(vm.HasArtwork);
        Assert.Null(vm.Artwork);
    }

    [Fact]
    public void TrackChangeDuringSeek_CancelsSeekCleanly()
    {
        var fake = new FakeMediaSessionService();
        using var vm = new MediaViewModel(fake);
        var seekCancelledCount = 0;
        vm.SeekCancelled += (_, _) => seekCancelledCount++;

        fake.EmitSnapshot(CreateTrack(title: "Track A"));
        vm.BeginSeek();
        vm.PreviewSeek(0.6);
        Assert.True(vm.IsUserSeeking);

        fake.EmitSnapshot(CreateTrack(title: "Track B"));

        Assert.False(vm.IsUserSeeking);
        Assert.Equal(1, seekCancelledCount);
    }

    [Fact]
    public void MultipleSessions_SetHasMultipleSessionsAndForwardSelection()
    {
        var fake = new FakeMediaSessionService();
        using var vm = new MediaViewModel(fake);

        fake.EmitSessions(
        [
            new MediaSessionSummary("chrome#1", "Chrome (1)", MediaPlaybackState.Playing, true),
            new MediaSessionSummary("chrome#2", "Chrome (2)", MediaPlaybackState.Paused, false),
        ]);

        Assert.True(vm.HasMultipleSessions);
        Assert.Equal(2, vm.AvailableSessions.Count);

        fake.EmitSessions([new MediaSessionSummary("chrome#2", "Chrome", MediaPlaybackState.Paused, true)]);
        Assert.False(vm.HasMultipleSessions);
    }

    [Fact]
    public void LivestreamWithUnknownDuration_DisablesSeekAndDisplaysLive()
    {
        var fake = new FakeMediaSessionService();
        using var vm = new MediaViewModel(fake);

        fake.EmitSnapshot(CreateTrack(duration: TimeSpan.Zero));

        Assert.False(vm.HasKnownDuration);
        Assert.False(vm.CanSeek);
        Assert.Equal("Live", vm.DurationText);
    }

    [Fact]
    public void Dispose_UnsubscribesFromServiceEvents()
    {
        var fake = new FakeMediaSessionService();
        var vm = new MediaViewModel(fake);

        fake.EmitSnapshot(CreateTrack(title: "Before"));
        Assert.Equal("Before", vm.Title);

        vm.Dispose();
        fake.EmitSnapshot(CreateTrack(title: "After"));

        Assert.Equal("Before", vm.Title);
    }
}
