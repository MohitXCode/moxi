namespace Moxi.Core.Notch;

/// <summary>
/// Represents the visual and interactive state of the Moxi notch.
/// </summary>
public enum NotchState
{
    Collapsed,
    Expanding,
    Expanded,
    Collapsing,
    Pinned,
}

/// <summary>
/// Deterministic state machine controlling notch expansion, collapse, pin, and interruption transitions.
/// </summary>
public sealed class NotchStateMachine
{
    public NotchState CurrentState { get; private set; } = NotchState.Collapsed;

    public bool IsPinned => CurrentState == NotchState.Pinned;

    public bool IsExpandedOrExpanding =>
        CurrentState is NotchState.Expanding or NotchState.Expanded or NotchState.Pinned;

    public event EventHandler<NotchState>? StateChanged;

    public void RequestExpand()
    {
        switch (CurrentState)
        {
            case NotchState.Collapsed:
            case NotchState.Collapsing:
                TransitionTo(NotchState.Expanding);
                break;
            case NotchState.Expanding:
            case NotchState.Expanded:
            case NotchState.Pinned:
                break;
        }
    }

    public void RequestCollapse(bool force = false)
    {
        switch (CurrentState)
        {
            case NotchState.Pinned when !force:
                return;
            case NotchState.Expanding:
            case NotchState.Expanded:
            case NotchState.Pinned:
                TransitionTo(NotchState.Collapsing);
                break;
            case NotchState.Collapsed:
            case NotchState.Collapsing:
                break;
        }
    }

    public void ToggleExpand()
    {
        if (CurrentState is NotchState.Collapsed or NotchState.Collapsing)
        {
            TransitionTo(NotchState.Expanding);
        }
        else if (CurrentState is NotchState.Expanding or NotchState.Expanded)
        {
            TransitionTo(NotchState.Collapsing);
        }
        else if (CurrentState == NotchState.Pinned)
        {
            TransitionTo(NotchState.Collapsing);
        }
    }

    public void TogglePin()
    {
        if (CurrentState == NotchState.Pinned)
        {
            TransitionTo(NotchState.Expanded);
        }
        else
        {
            TransitionTo(NotchState.Pinned);
        }
    }

    public void HandleEscape()
    {
        if (CurrentState == NotchState.Pinned)
        {
            TransitionTo(NotchState.Expanded);
            return;
        }

        RequestCollapse(force: true);
    }

    public void CompleteExpandAnimation()
    {
        if (CurrentState == NotchState.Expanding)
        {
            TransitionTo(NotchState.Expanded);
        }
    }

    public void CompleteCollapseAnimation()
    {
        if (CurrentState == NotchState.Collapsing)
        {
            TransitionTo(NotchState.Collapsed);
        }
    }

    private void TransitionTo(NotchState next)
    {
        if (CurrentState == next)
        {
            return;
        }

        CurrentState = next;
        StateChanged?.Invoke(this, next);
    }
}
