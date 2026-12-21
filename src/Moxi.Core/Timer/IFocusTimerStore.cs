namespace Moxi.Core.Timer;

/// <summary>
/// Local persistence abstraction for Focus Timer options, stats, and recovery state.
/// </summary>
public interface IFocusTimerStore
{
    Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default);
}
