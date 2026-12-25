namespace Moxi.Core.Motion;

/// <summary>
/// Immutable snapshot of transition lifecycle counters for diagnostics and deterministic tests.
/// </summary>
public readonly record struct MotionLifecycleStats(
    long Requested,
    long Started,
    long Completed,
    long Interrupted,
    long Cancelled,
    int Outstanding);

/// <summary>
/// Result of advancing <see cref="NotchTransitionCoordinator"/> by one frame.
/// </summary>
public readonly record struct NotchStepResult(
    bool IsAnimating,
    bool CompletedNow,
    bool Expanding,
    long Token,
    double Width,
    double Height,
    double CornerRadius,
    double CollapsedOpacity,
    double ExpandedOpacity,
    bool IsExpandedLayerVisible);

/// <summary>
/// Coordinates interruptible notch silhouette and content opacity transitions using monotonic time.
/// </summary>
public sealed class NotchTransitionCoordinator
{
    private const double Epsilon = 0.01;
    private readonly IMonotonicClock _clock;

    private double _fromWidth;
    private double _fromHeight;
    private double _fromRadius;
    private double _toWidth;
    private double _toHeight;
    private double _toRadius;
    private double _fromCollapsedOpacity;
    private double _fromExpandedOpacity;
    private double _toCollapsedOpacity;
    private double _toExpandedOpacity;

    private double _startTimestamp;
    private double _lastFrameTimestamp;
    private double _durationSeconds;
    private bool _isExpanding;
    private bool _isTabResizeOnly;
    private MotionMode _activeMode;
    private long _activeToken;

    private long _requested;
    private long _started;
    private long _completed;
    private long _interrupted;
    private long _cancelled;
    private int _outstanding;

    public NotchTransitionCoordinator(
        double initialWidth,
        double initialHeight,
        double initialRadius,
        IMonotonicClock? clock = null)
    {
        _clock = clock ?? StopwatchMonotonicClock.Instance;
        CurrentWidth = initialWidth;
        CurrentHeight = initialHeight;
        CurrentRadius = initialRadius;
        CollapsedOpacity = 1.0;
        ExpandedOpacity = 0.0;
        IsExpandedLayerVisible = false;
    }

    public double CurrentWidth { get; private set; }
    public double CurrentHeight { get; private set; }
    public double CurrentRadius { get; private set; }
    public double CollapsedOpacity { get; private set; }
    public double ExpandedOpacity { get; private set; }
    public bool IsExpandedLayerVisible { get; private set; }
    public bool IsAnimating { get; private set; }
    public bool IsExpanding => _isExpanding;
    public long CurrentToken => _activeToken;
    public double LastFrameIntervalMs { get; private set; }
    public double MaxFrameIntervalMs { get; private set; }
    public int ActiveFrameCount { get; private set; }
    public event Action<double>? FrameIntervalRecorded;

    public MotionLifecycleStats GetStats() =>
        new(_requested, _started, _completed, _interrupted, _cancelled, _outstanding);

    /// <summary>
    /// Requests a notch surface and content transition toward the target dimensions.
    /// Returns <c>true</c> if frame-based animation is required, or <c>false</c> if already settled or immediate.
    /// </summary>
    public bool BeginTransition(
        double targetWidth,
        double targetHeight,
        double targetRadius,
        bool expanding,
        MotionMode mode,
        double fullSpanWidth = 0.0,
        double fullSpanHeight = 0.0,
        bool isTabResizeOnly = false)
    {
        _requested++;

        var atTarget = Math.Abs(CurrentWidth - targetWidth) <= Epsilon
            && Math.Abs(CurrentHeight - targetHeight) <= Epsilon
            && Math.Abs(CurrentRadius - targetRadius) <= Epsilon
            && Math.Abs(CollapsedOpacity - (expanding ? 0.0 : 1.0)) <= Epsilon
            && Math.Abs(ExpandedOpacity - (expanding ? 1.0 : 0.0)) <= Epsilon
            && IsExpandedLayerVisible == expanding;

        if (!IsAnimating && atTarget)
        {
            return false;
        }

        if (IsAnimating && _isExpanding == expanding && !_isTabResizeOnly && !isTabResizeOnly
            && Math.Abs(_toWidth - targetWidth) <= Epsilon
            && Math.Abs(_toHeight - targetHeight) <= Epsilon
            && Math.Abs(_toRadius - targetRadius) <= Epsilon)
        {
            // Duplicate in-flight request to the exact same target.
            return true;
        }

        if (IsAnimating && _outstanding > 0)
        {
            if (mode == MotionMode.Off)
            {
                _cancelled++;
            }
            else
            {
                _interrupted++;
            }

            _outstanding = 0;
        }

        _activeToken++;
        _started++;
        _activeMode = mode;
        _isExpanding = expanding;
        _isTabResizeOnly = isTabResizeOnly;

        var baseMs = isTabResizeOnly
            ? MotionTokens.AdaptiveSizeMs
            : (expanding ? MotionTokens.NotchExpandMs : MotionTokens.NotchCollapseMs);

        var travelRatio = ComputeTravelRatio(targetWidth, targetHeight, fullSpanWidth, fullSpanHeight);
        var durationMs = MotionTokens.ResolveDurationMs(baseMs, mode, travelRatio);

        if (durationMs <= 0.0)
        {
            ApplyFinalState(targetWidth, targetHeight, targetRadius, expanding);
            _completed++;
            _outstanding = 0;
            IsAnimating = false;
            return false;
        }

        _fromWidth = CurrentWidth;
        _fromHeight = CurrentHeight;
        _fromRadius = CurrentRadius;
        _toWidth = targetWidth;
        _toHeight = targetHeight;
        _toRadius = targetRadius;

        _fromCollapsedOpacity = CollapsedOpacity;
        _fromExpandedOpacity = ExpandedOpacity;
        _toCollapsedOpacity = expanding ? 0.0 : 1.0;
        _toExpandedOpacity = expanding ? 1.0 : 0.0;

        if (expanding)
        {
            IsExpandedLayerVisible = true;
        }

        _durationSeconds = durationMs / 1000.0;
        var now = _clock.GetTimestampSeconds();
        _startTimestamp = now;
        _lastFrameTimestamp = now;
        LastFrameIntervalMs = 0.0;
        MaxFrameIntervalMs = 0.0;
        ActiveFrameCount = 0;

        _outstanding = 1;
        IsAnimating = true;
        return true;
    }

    /// <summary>
    /// Advances the active transition to the current monotonic timestamp.
    /// </summary>
    public NotchStepResult Step()
    {
        if (!IsAnimating)
        {
            return CurrentResult(completedNow: false);
        }

        var now = _clock.GetTimestampSeconds();
        if (now > _lastFrameTimestamp)
        {
            var intervalMs = (now - _lastFrameTimestamp) * 1000.0;
            if (ActiveFrameCount > 0)
            {
                LastFrameIntervalMs = intervalMs;
                if (intervalMs > MaxFrameIntervalMs)
                {
                    MaxFrameIntervalMs = intervalMs;
                }

                FrameIntervalRecorded?.Invoke(intervalMs);
            }

            _lastFrameTimestamp = now;
        }

        ActiveFrameCount++;

        var elapsed = Math.Max(0.0, now - _startTimestamp);
        var t = _durationSeconds > 0.0 ? Math.Clamp(elapsed / _durationSeconds, 0.0, 1.0) : 1.0;
        var eased = (_isExpanding || _isTabResizeOnly)
            ? MotionTokens.EaseOutCubic(t)
            : MotionTokens.EaseInOutCubic(t);

        CurrentWidth = _fromWidth + ((_toWidth - _fromWidth) * eased);
        CurrentHeight = _fromHeight + ((_toHeight - _fromHeight) * eased);
        CurrentRadius = _fromRadius + ((_toRadius - _fromRadius) * eased);

        UpdateContentOpacities(elapsed * 1000.0, t);

        if (t >= 1.0)
        {
            ApplyFinalState(_toWidth, _toHeight, _toRadius, _isExpanding);
            IsAnimating = false;
            if (_outstanding > 0)
            {
                _completed++;
                _outstanding = 0;
            }

            return CurrentResult(completedNow: true);
        }

        return CurrentResult(completedNow: false);
    }

    /// <summary>
    /// Immediately cancels any active transition and settles to the specified final state.
    /// </summary>
    public void SettleImmediately(double targetWidth, double targetHeight, double targetRadius, bool expanded)
    {
        if (IsAnimating && _outstanding > 0)
        {
            _cancelled++;
            _outstanding = 0;
        }

        _activeToken++;
        IsAnimating = false;
        _isExpanding = expanded;
        _isTabResizeOnly = false;
        ApplyFinalState(targetWidth, targetHeight, targetRadius, expanded);
    }

    /// <summary>
    /// Checks whether a captured token still owns the active or latest transition.
    /// </summary>
    public bool IsCurrentToken(long token) => token == _activeToken;

    private double ComputeTravelRatio(double targetWidth, double targetHeight, double fullSpanWidth, double fullSpanHeight)
    {
        if (fullSpanWidth <= Epsilon && fullSpanHeight <= Epsilon)
        {
            return 1.0;
        }

        var wRatio = fullSpanWidth > Epsilon ? Math.Abs(targetWidth - CurrentWidth) / fullSpanWidth : 0.0;
        var hRatio = fullSpanHeight > Epsilon ? Math.Abs(targetHeight - CurrentHeight) / fullSpanHeight : 0.0;
        return Math.Clamp(Math.Max(wRatio, hRatio), 0.25, 1.0);
    }

    private void UpdateContentOpacities(double elapsedMs, double t)
    {
        if (_isTabResizeOnly)
        {
            CollapsedOpacity = _isExpanding ? 0.0 : 1.0;
            ExpandedOpacity = _isExpanding ? 1.0 : 0.0;
            IsExpandedLayerVisible = _isExpanding;
            return;
        }

        var durationMs = _durationSeconds * 1000.0;
        var exitMs = MotionTokens.ResolveDurationMs(MotionTokens.ContentExitMs, _activeMode);
        var enterMs = MotionTokens.ResolveDurationMs(MotionTokens.ContentEntranceMs, _activeMode);

        if (_isExpanding)
        {
            var hideT = exitMs > 0 ? Math.Clamp(elapsedMs / exitMs, 0.0, 1.0) : 1.0;
            CollapsedOpacity = _fromCollapsedOpacity + ((0.0 - _fromCollapsedOpacity) * MotionTokens.EaseOutCubic(hideT));

            var enterDelayMs = durationMs * 0.42;
            if (elapsedMs >= enterDelayMs)
            {
                var remainingMs = Math.Max(40.0, durationMs - enterDelayMs);
                var showT = Math.Clamp((elapsedMs - enterDelayMs) / Math.Min(enterMs, remainingMs), 0.0, 1.0);
                ExpandedOpacity = _fromExpandedOpacity + ((1.0 - _fromExpandedOpacity) * MotionTokens.EaseOutCubic(showT));
            }
            else
            {
                ExpandedOpacity = _fromExpandedOpacity;
            }

            IsExpandedLayerVisible = true;
        }
        else
        {
            var hideT = exitMs > 0 ? Math.Clamp(elapsedMs / exitMs, 0.0, 1.0) : 1.0;
            ExpandedOpacity = _fromExpandedOpacity + ((0.0 - _fromExpandedOpacity) * MotionTokens.EaseOutCubic(hideT));

            var enterDelayMs = Math.Max(0.0, durationMs - enterMs);
            if (elapsedMs >= enterDelayMs || t >= 0.45)
            {
                var showT = enterMs > 0 ? Math.Clamp((elapsedMs - enterDelayMs) / enterMs, 0.0, 1.0) : 1.0;
                CollapsedOpacity = _fromCollapsedOpacity + ((1.0 - _fromCollapsedOpacity) * MotionTokens.EaseOutCubic(showT));
            }
            else
            {
                CollapsedOpacity = _fromCollapsedOpacity;
            }

            IsExpandedLayerVisible = ExpandedOpacity > 0.005;
        }
    }

    private void ApplyFinalState(double width, double height, double radius, bool expanded)
    {
        CurrentWidth = width;
        CurrentHeight = height;
        CurrentRadius = radius;
        CollapsedOpacity = expanded ? 0.0 : 1.0;
        ExpandedOpacity = expanded ? 1.0 : 0.0;
        IsExpandedLayerVisible = expanded;
    }

    private NotchStepResult CurrentResult(bool completedNow) => new(
        IsAnimating,
        completedNow,
        _isExpanding,
        _activeToken,
        CurrentWidth,
        CurrentHeight,
        CurrentRadius,
        CollapsedOpacity,
        ExpandedOpacity,
        IsExpandedLayerVisible);
}
