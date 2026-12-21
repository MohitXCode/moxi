namespace Moxi.Core.Shelf;

/// <summary>
/// Pure policy helpers for validating incoming file drag-and-drop operations.
/// </summary>
public static class FileDragPolicy
{
    /// <summary>
    /// Incoming file drops are accepted only when they are not a self-drag,
    /// carry <c>FileDrop</c> data, and explicitly permit <c>Copy</c>.
    /// </summary>
    public static bool IsEligibleDrop(bool isSelfDrag, bool hasFileDropData, bool allowsCopy) =>
        !isSelfDrag && hasFileDropData && allowsCopy;

    /// <summary>
    /// Fast, allocation-light syntactic check used to decide whether a drop batch
    /// contains at least one candidate path before asynchronous metadata inspection runs.
    /// </summary>
    public static bool HasPotentiallyEligiblePath(
        IReadOnlyList<string>? paths,
        int currentCount,
        int maxItems,
        IReadOnlySet<string> existingPaths)
    {
        ArgumentNullException.ThrowIfNull(existingPaths);

        if (paths is null || paths.Count == 0 || currentCount >= maxItems)
        {
            return false;
        }

        for (var i = 0; i < paths.Count; i++)
        {
            var raw = paths[i];
            if (string.IsNullOrWhiteSpace(raw) || FileShelf.IsUncOrDevicePath(raw))
            {
                continue;
            }

            if (!existingPaths.Contains(raw.Trim()))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Tracks drag-enter, drag-leave, drop, and cancel state transitions so cancelled drags
/// always restore the previous widget tab and expanded/collapsed/pinned shell state.
/// </summary>
public sealed class FileDragSession<TTab> where TTab : struct, Enum
{
    private bool _isActive;
    private bool _expandedByDrag;
    private TTab _previousTab;

    public bool IsActive => _isActive;

    public bool ExpandedByDrag => _expandedByDrag;

    public TTab PreviousTab => _previousTab;

    /// <summary>
    /// Records entry of an eligible drag. Returns <c>true</c> when this call starts a new session
    /// (so callers should switch to the Shelf tab and expand if currently collapsed).
    /// </summary>
    public bool Begin(TTab currentTab, bool isCurrentlyExpandedOrExpanding)
    {
        if (_isActive)
        {
            return false;
        }

        _isActive = true;
        _previousTab = currentTab;
        _expandedByDrag = !isCurrentlyExpandedOrExpanding;
        return true;
    }

    /// <summary>
    /// Ends an active drag session due to leave, cancel, Escape, or rejected drop.
    /// Always reports whether the previous tab should be restored, and whether the notch should collapse.
    /// </summary>
    public (bool ShouldRestoreTab, TTab PreviousTab, bool ShouldCollapse) Cancel(bool isPinned)
    {
        if (!_isActive)
        {
            return (false, default, false);
        }

        var prev = _previousTab;
        var shouldCollapse = _expandedByDrag && !isPinned;

        _isActive = false;
        _expandedByDrag = false;
        _previousTab = default;

        return (true, prev, shouldCollapse);
    }

    /// <summary>
    /// Completes an active drag session on an accepted drop, keeping the Shelf open.
    /// </summary>
    public void CompleteDrop()
    {
        _isActive = false;
        _expandedByDrag = false;
        _previousTab = default;
    }
}
