namespace Moxi.Core.Media;

/// <summary>
/// Event-driven abstraction over the operating system's media transport controls.
/// </summary>
public interface IMediaSessionService : IDisposable
{
    event EventHandler<MediaSessionSnapshot>? SnapshotChanged;

    event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged;

    MediaSessionSnapshot CurrentSnapshot { get; }

    IReadOnlyList<MediaSessionSummary> AvailableSessions { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task TogglePlayPauseAsync(CancellationToken cancellationToken = default);

    Task SkipNextAsync(CancellationToken cancellationToken = default);

    Task SkipPreviousAsync(CancellationToken cancellationToken = default);

    Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default);

    Task SelectSessionAsync(string sessionId, CancellationToken cancellationToken = default);

    Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
