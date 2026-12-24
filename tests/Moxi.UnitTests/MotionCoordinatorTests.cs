using Moxi.Core.Motion;
using Moxi.Core.Notch;
using Xunit;

namespace Moxi.UnitTests;

public sealed class MotionCoordinatorTests
{
    private sealed class FakeClock : IMonotonicClock
    {
        public double NowSeconds { get; set; }
        public double GetTimestampSeconds() => NowSeconds;
        public void AdvanceMs(double ms) => NowSeconds += ms / 1000.0;
    }

    [Theory]
    [InlineData("Full", false, false, MotionMode.Full)]
    [InlineData("Subtle", false, false, MotionMode.Subtle)]
    [InlineData("Off", false, false, MotionMode.Off)]
    [InlineData("Full", true, true, MotionMode.Off)]
    [InlineData("Subtle", true, true, MotionMode.Off)]
    [InlineData("Full", false, true, MotionMode.Full)]
    public void ResolveMode_RespectsConfiguredAndSystemPreferences(
        string configured, bool respectSystem, bool systemReduce, MotionMode expected)
    {
        Assert.Equal(expected, MotionTokens.ResolveMode(configured, respectSystem, systemReduce));
    }

    [Fact]
    public void EasingFunctions_HaveExactEndpointsAndNoOvershoot()
    {
        Assert.Equal(0.0, MotionTokens.EaseOutCubic(-0.1));
        Assert.Equal(1.0, MotionTokens.EaseOutCubic(1.5));
        Assert.Equal(0.0, MotionTokens.EaseInOutCubic(-0.2));
        Assert.Equal(1.0, MotionTokens.EaseInOutCubic(1.2));

        for (var i = 0; i <= 100; i++)
        {
            var t = i / 100.0;
            var eo = MotionTokens.EaseOutCubic(t);
            var eio = MotionTokens.EaseInOutCubic(t);
            Assert.InRange(eo, 0.0, 1.0);
            Assert.InRange(eio, 0.0, 1.0);
        }
    }

    [Fact]
    public void ExpandAndCollapse_CompleteWithExactGeometryAndValidIntermediateSpecs()
    {
        var clock = new FakeClock();
        var coord = new NotchTransitionCoordinator(164, 34, 16, clock);

        Assert.True(coord.BeginTransition(380, 224, 24, expanding: true, MotionMode.Full, 216, 190));
        var expandToken = coord.CurrentToken;

        for (var ms = 0; ms < 224; ms += 16)
        {
            clock.AdvanceMs(16);
            var step = coord.Step();
            var metrics = NotchGeometrySpec.CalculateSignatureGeometry(step.Width, step.Height, step.CornerRadius);
            Assert.True(metrics.TotalWidth > 164);
            Assert.True(metrics.Height >= 34);
            Assert.InRange(step.CollapsedOpacity, 0.0, 1.0);
            Assert.InRange(step.ExpandedOpacity, 0.0, 1.0);
        }

        clock.AdvanceMs(16);
        var finalExpand = coord.Step();
        Assert.True(finalExpand.CompletedNow);
        Assert.False(finalExpand.IsAnimating);
        Assert.Equal(380, finalExpand.Width);
        Assert.Equal(224, finalExpand.Height);
        Assert.Equal(24, finalExpand.CornerRadius);
        Assert.Equal(0.0, finalExpand.CollapsedOpacity);
        Assert.Equal(1.0, finalExpand.ExpandedOpacity);
        Assert.True(coord.IsCurrentToken(expandToken));

        Assert.True(coord.BeginTransition(164, 34, 16, expanding: false, MotionMode.Full, 216, 190));
        clock.AdvanceMs(190);
        var finalCollapse = coord.Step();
        Assert.True(finalCollapse.CompletedNow);
        Assert.Equal(164, finalCollapse.Width);
        Assert.Equal(34, finalCollapse.Height);
        Assert.Equal(16, finalCollapse.CornerRadius);
        Assert.Equal(1.0, finalCollapse.CollapsedOpacity);
        Assert.Equal(0.0, finalCollapse.ExpandedOpacity);
        Assert.False(finalCollapse.IsExpandedLayerVisible);

        var stats = coord.GetStats();
        Assert.Equal(2, stats.Requested);
        Assert.Equal(2, stats.Started);
        Assert.Equal(2, stats.Completed);
        Assert.Equal(0, stats.Interrupted);
        Assert.Equal(0, stats.Outstanding);
    }

    [Theory]
    [InlineData(36)]  // ~15% of 240ms
    [InlineData(120)] // 50% of 240ms
    [InlineData(204)] // ~85% of 240ms
    public void ReversalMidExpansion_StartsFromActualRenderedStateWithoutJump(double interruptAtMs)
    {
        var clock = new FakeClock();
        var coord = new NotchTransitionCoordinator(164, 34, 16, clock);

        coord.BeginTransition(380, 224, 24, expanding: true, MotionMode.Full, 216, 190);
        var firstToken = coord.CurrentToken;
        clock.AdvanceMs(interruptAtMs);
        var mid = coord.Step();
        Assert.True(mid.IsAnimating);

        Assert.True(coord.BeginTransition(164, 34, 16, expanding: false, MotionMode.Full, 216, 190));
        Assert.False(coord.IsCurrentToken(firstToken));

        var afterReverse = coord.Step();
        Assert.Equal(mid.Width, afterReverse.Width, 6);
        Assert.Equal(mid.Height, afterReverse.Height, 6);

        clock.AdvanceMs(300);
        var settled = coord.Step();
        Assert.True(settled.CompletedNow);
        Assert.Equal(164, settled.Width);
        Assert.Equal(34, settled.Height);
        Assert.Equal(1, coord.GetStats().Interrupted);
        Assert.Equal(0, coord.GetStats().Outstanding);
    }

    [Fact]
    public void DuplicateAndNoOpRequests_DoNotInflateCompletedOrCancelInFlight()
    {
        var clock = new FakeClock();
        var coord = new NotchTransitionCoordinator(164, 34, 16, clock);

        // Already collapsed -> no-op
        Assert.False(coord.BeginTransition(164, 34, 16, expanding: false, MotionMode.Full));
        Assert.Equal(0, coord.GetStats().Started);

        // Start expand, duplicate expand to same target
        Assert.True(coord.BeginTransition(380, 224, 24, expanding: true, MotionMode.Full));
        var token = coord.CurrentToken;
        clock.AdvanceMs(50);
        coord.Step();
        Assert.True(coord.BeginTransition(380, 224, 24, expanding: true, MotionMode.Full));
        Assert.Equal(token, coord.CurrentToken);
        Assert.Equal(1, coord.GetStats().Started);
        Assert.Equal(0, coord.GetStats().Interrupted);
    }

    [Fact]
    public void SettleImmediately_CancelsInFlightAndAppliesExactFinalState()
    {
        var clock = new FakeClock();
        var coord = new NotchTransitionCoordinator(164, 34, 16, clock);
        coord.BeginTransition(380, 224, 24, expanding: true, MotionMode.Full);
        var oldToken = coord.CurrentToken;
        clock.AdvanceMs(60);
        coord.Step();

        coord.SettleImmediately(164, 34, 16, expanded: false);
        Assert.False(coord.IsAnimating);
        Assert.False(coord.IsCurrentToken(oldToken));
        Assert.Equal(164, coord.CurrentWidth);
        Assert.Equal(34, coord.CurrentHeight);
        Assert.Equal(1.0, coord.CollapsedOpacity);
        Assert.Equal(0.0, coord.ExpandedOpacity);
        Assert.Equal(1, coord.GetStats().Cancelled);
        Assert.Equal(0, coord.GetStats().Outstanding);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(165)]
    [InlineData(240)]
    public void FramePacing_HandlesRepresentativeRefreshRatesAndRepeatedOrDelayedTimestamps(int hz)
    {
        var clock = new FakeClock();
        var coord = new NotchTransitionCoordinator(164, 34, 16, clock);
        coord.BeginTransition(380, 224, 24, expanding: true, MotionMode.Full);

        var stepMs = 1000.0 / hz;
        // Repeated timestamp + backward timestamp must not regress or throw
        coord.Step();
        clock.NowSeconds -= 0.05;
        var clamped = coord.Step();
        Assert.Equal(164, clamped.Width);
        clock.NowSeconds += 0.05;

        while (coord.IsAnimating)
        {
            clock.AdvanceMs(stepMs);
            coord.Step();
        }

        Assert.Equal(380, coord.CurrentWidth);
        Assert.Equal(0, coord.GetStats().Outstanding);
    }

    [Fact]
    public void Stress1200MixedTransitions_SettlesWithZeroOutstanding()
    {
        var clock = new FakeClock();
        var coord = new NotchTransitionCoordinator(164, 34, 16, clock);

        for (var i = 0; i < 1200; i++)
        {
            var expand = i % 2 == 0;
            var mode = (i % 15 == 0) ? MotionMode.Off : (i % 5 == 0 ? MotionMode.Subtle : MotionMode.Full);
            coord.BeginTransition(
                expand ? 380 : 164,
                expand ? 224 : 34,
                expand ? 24 : 16,
                expand,
                mode,
                216,
                190);
            clock.AdvanceMs((i % 7) * 20 + 16);
            coord.Step();
        }

        // Allow final transition to settle
        clock.AdvanceMs(500);
        coord.Step();

        var stats = coord.GetStats();
        Assert.Equal(1200, stats.Requested);
        Assert.Equal(0, stats.Outstanding);
        Assert.False(coord.IsAnimating);
        Assert.Equal(stats.Started, stats.Completed + stats.Interrupted + stats.Cancelled);
    }

    [Fact]
    public void FrameIntervalRecorded_ExcludesFirstFrameAndIdleGapsBetweenTransitions()
    {
        var clock = new FakeClock();
        var coord = new NotchTransitionCoordinator(164, 34, 16, clock);
        var intervals = new List<double>();
        coord.FrameIntervalRecorded += ms => intervals.Add(ms);

        coord.BeginTransition(380, 224, 24, expanding: true, MotionMode.Full, 216, 190);
        // First frame (ActiveFrameCount == 0 before step) must NOT emit an interval
        clock.AdvanceMs(16);
        coord.Step();
        Assert.Empty(intervals);

        // Subsequent active frames emit exact 16ms intervals
        clock.AdvanceMs(16);
        coord.Step();
        Assert.Single(intervals);
        Assert.Equal(16.0, intervals[0], 3);

        // Complete transition
        clock.AdvanceMs(220);
        coord.Step();
        Assert.Equal(2, intervals.Count);

        // Long 5-second idle gap before next transition must NOT appear in intervals
        clock.AdvanceMs(5000);
        coord.BeginTransition(164, 34, 16, expanding: false, MotionMode.Full, 216, 190);
        clock.AdvanceMs(16);
        coord.Step(); // First frame of collapse -> excluded
        Assert.Equal(2, intervals.Count);

        clock.AdvanceMs(12);
        coord.Step(); // Second frame of collapse -> 12ms
        Assert.Equal(3, intervals.Count);
        Assert.Equal(12.0, intervals[2], 3);
    }
}
