using Moxi.Core.Notch;
using Xunit;

namespace Moxi.UnitTests;

public sealed class NotchStateMachineTests
{
    [Fact]
    public void InitialState_IsCollapsed()
    {
        var sm = new NotchStateMachine();

        Assert.Equal(NotchState.Collapsed, sm.CurrentState);
        Assert.False(sm.IsPinned);
        Assert.False(sm.IsExpandedOrExpanding);
    }

    [Fact]
    public void ExpandAndCollapse_TransitionThroughAnimationStates()
    {
        var sm = new NotchStateMachine();
        var history = new List<NotchState>();
        sm.StateChanged += (_, state) => history.Add(state);

        sm.RequestExpand();
        sm.CompleteExpandAnimation();
        sm.RequestCollapse();
        sm.CompleteCollapseAnimation();

        Assert.Equal(
            [NotchState.Expanding, NotchState.Expanded, NotchState.Collapsing, NotchState.Collapsed],
            history);
    }

    [Fact]
    public void RapidInteraction_ReversesSmoothlyWithoutInvalidStates()
    {
        var sm = new NotchStateMachine();

        sm.RequestExpand();
        Assert.Equal(NotchState.Expanding, sm.CurrentState);

        sm.RequestCollapse();
        Assert.Equal(NotchState.Collapsing, sm.CurrentState);

        sm.RequestExpand();
        Assert.Equal(NotchState.Expanding, sm.CurrentState);

        // Stale collapse completion while expanding must be ignored
        sm.CompleteCollapseAnimation();
        Assert.Equal(NotchState.Expanding, sm.CurrentState);

        sm.CompleteExpandAnimation();
        Assert.Equal(NotchState.Expanded, sm.CurrentState);
    }

    [Fact]
    public void PinnedState_PreventsAutoCollapseUntilUnpinnedOrForced()
    {
        var sm = new NotchStateMachine();

        sm.TogglePin();
        Assert.Equal(NotchState.Pinned, sm.CurrentState);
        Assert.True(sm.IsPinned);

        sm.RequestCollapse();
        Assert.Equal(NotchState.Pinned, sm.CurrentState);

        sm.HandleEscape();
        Assert.Equal(NotchState.Expanded, sm.CurrentState);

        sm.HandleEscape();
        Assert.Equal(NotchState.Collapsing, sm.CurrentState);
    }

    [Fact]
    public void ToggleExpand_FromPinned_Collapses()
    {
        var sm = new NotchStateMachine();
        sm.TogglePin();

        sm.ToggleExpand();

        Assert.Equal(NotchState.Collapsing, sm.CurrentState);
    }
}
