namespace Moxi.Core.Configuration;

/// <summary>
/// Provides access to application settings stored on the local machine.
/// </summary>
public interface ISettingsStore
{
    Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default);
}
