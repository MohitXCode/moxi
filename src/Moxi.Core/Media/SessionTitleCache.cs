namespace Moxi.Core.Media;

/// <summary>
/// Tracks per-session display titles with epoch-based freshness and exact session-instance identity checks
/// so delayed metadata responses cannot overwrite newer refreshes or outlive removed/replaced sessions.
/// </summary>
public sealed class SessionTitleCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, object> _trackedTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase);
    private long _refreshEpoch;

    public long BeginRefreshEpoch()
    {
        lock (_gate)
        {
            return ++_refreshEpoch;
        }
    }

    public void ReconcileActiveSessions(IEnumerable<(string SessionId, object SessionToken)> activeSessions)
    {
        ArgumentNullException.ThrowIfNull(activeSessions);

        lock (_gate)
        {
            var nextTokens = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var (sessionId, token) in activeSessions)
            {
                if (!string.IsNullOrEmpty(sessionId) && token is not null)
                {
                    nextTokens[sessionId] = token;
                }
            }

            var toRemove = new List<string>();
            foreach (var existingId in _titles.Keys)
            {
                if (!nextTokens.TryGetValue(existingId, out var nextToken)
                    || !_trackedTokens.TryGetValue(existingId, out var prevToken)
                    || !ReferenceEquals(prevToken, nextToken))
                {
                    toRemove.Add(existingId);
                }
            }

            foreach (var id in toRemove)
            {
                _titles.Remove(id);
            }

            _trackedTokens.Clear();
            foreach (var kvp in nextTokens)
            {
                _trackedTokens[kvp.Key] = kvp.Value;
            }
        }
    }

    public bool TryApplyRefreshedTitle(long expectedEpoch, string sessionId, object sessionToken, string? rawTitle)
    {
        if (string.IsNullOrEmpty(sessionId) || sessionToken is null)
        {
            return false;
        }

        lock (_gate)
        {
            if (expectedEpoch != _refreshEpoch
                || !_trackedTokens.TryGetValue(sessionId, out var currentToken)
                || !ReferenceEquals(currentToken, sessionToken))
            {
                return false;
            }

            return ApplyTitleCore(sessionId, rawTitle);
        }
    }

    public bool SetActiveSessionTitle(string sessionId, object sessionToken, string? rawTitle)
    {
        if (string.IsNullOrEmpty(sessionId) || sessionToken is null)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_trackedTokens.TryGetValue(sessionId, out var currentToken)
                || !ReferenceEquals(currentToken, sessionToken))
            {
                return false;
            }

            return ApplyTitleCore(sessionId, rawTitle);
        }
    }

    public string GetTitleOrEmpty(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return string.Empty;
        }

        lock (_gate)
        {
            return _titles.GetValueOrDefault(sessionId, string.Empty);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _refreshEpoch++;
            _trackedTokens.Clear();
            _titles.Clear();
        }
    }

    private bool ApplyTitleCore(string sessionId, string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return _titles.Remove(sessionId);
        }

        var trimmed = rawTitle.Trim();
        if (_titles.TryGetValue(sessionId, out var existing)
            && string.Equals(existing, trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        _titles[sessionId] = trimmed;
        return true;
    }
}
