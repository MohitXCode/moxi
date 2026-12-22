namespace Moxi.Core.Behavior;

/// <summary>
/// Tracks independent visibility reasons so automatic suppression (fullscreen, display sleep, startup hidden)
/// never overrides explicit user visibility choices or leaves Moxi unreachable without a tray icon.
/// </summary>
public sealed class VisibilityPolicy
{
    public bool UserHidden { get; private set; }

    public bool FullscreenSuppressed { get; private set; }

    public bool DisplayAsleep { get; private set; }

    public bool TrayAvailable { get; private set; } = true;

    public bool ShouldBeVisible
    {
        get
        {
            if (DisplayAsleep)
            {
                return false;
            }

            if (!TrayAvailable)
            {
                // Safety fallback: never leave the user with zero recovery paths.
                return true;
            }

            if (UserHidden || FullscreenSuppressed)
            {
                return false;
            }

            return true;
        }
    }

    public void InitializeStartup(bool startHiddenInTray, bool trayAvailable)
    {
        TrayAvailable = trayAvailable;
        UserHidden = startHiddenInTray && trayAvailable;
    }

    public void SetTrayAvailable(bool available) => TrayAvailable = available;

    public void SetUserHidden(bool hidden)
    {
        // Only allow hiding when a tray recovery path exists.
        UserHidden = hidden && TrayAvailable;
    }

    public void SetFullscreenSuppressed(bool suppressed) => FullscreenSuppressed = suppressed;

    public void SetDisplayAsleep(bool asleep) => DisplayAsleep = asleep;

    /// <summary>
    /// Handles an explicit user Show action (e.g., tray click or global shortcut) even while suppressed.
    /// Clears both <see cref="UserHidden"/> and temporary <see cref="FullscreenSuppressed"/>.
    /// </summary>
    public void RequestExplicitShow()
    {
        UserHidden = false;
        FullscreenSuppressed = false;
    }
}
