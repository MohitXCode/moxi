using Moxi.Core.Media;
using Xunit;

namespace Moxi.UnitTests;

public sealed class SessionTitleCacheTests
{
    [Fact]
    public void RefreshUpdatesChangedInactiveTitleInsteadOfSkippingCachedSession()
    {
        var cache = new SessionTitleCache();
        var tokenA = new object();
        var tokenB = new object();
        cache.ReconcileActiveSessions([("appA#1", tokenA), ("appB#2", tokenB)]);

        var epoch1 = cache.BeginRefreshEpoch();
        Assert.True(cache.TryApplyRefreshedTitle(epoch1, "appB#2", tokenB, "First Inactive Song"));
        Assert.Equal("First Inactive Song", cache.GetTitleOrEmpty("appB#2"));

        var epoch2 = cache.BeginRefreshEpoch();
        Assert.True(cache.TryApplyRefreshedTitle(epoch2, "appB#2", tokenB, "Second Inactive Song"));
        Assert.Equal("Second Inactive Song", cache.GetTitleOrEmpty("appB#2"));
    }

    [Fact]
    public void OutOfOrderStaleEpochCannotOverwriteNewerTitle()
    {
        var cache = new SessionTitleCache();
        var token = new object();
        cache.ReconcileActiveSessions([("appB#2", token)]);

        var oldEpoch = cache.BeginRefreshEpoch();
        var newerEpoch = cache.BeginRefreshEpoch();

        Assert.True(cache.TryApplyRefreshedTitle(newerEpoch, "appB#2", token, "Newer Track"));
        Assert.False(cache.TryApplyRefreshedTitle(oldEpoch, "appB#2", token, "Stale Track"));
        Assert.Equal("Newer Track", cache.GetTitleOrEmpty("appB#2"));
    }

    [Fact]
    public void MissingOrBlankTitleRemovesStaleCachedTitle()
    {
        var cache = new SessionTitleCache();
        var token = new object();
        cache.ReconcileActiveSessions([("appB#2", token)]);

        var epoch1 = cache.BeginRefreshEpoch();
        Assert.True(cache.TryApplyRefreshedTitle(epoch1, "appB#2", token, "Previous Track"));
        Assert.Equal("Previous Track", cache.GetTitleOrEmpty("appB#2"));

        var epoch2 = cache.BeginRefreshEpoch();
        Assert.True(cache.TryApplyRefreshedTitle(epoch2, "appB#2", token, "   "));
        Assert.Equal(string.Empty, cache.GetTitleOrEmpty("appB#2"));
    }

    [Fact]
    public void RemovedSessionAndIdentityReuseClearOldTitleAndRejectLateMetadata()
    {
        var cache = new SessionTitleCache();
        var originalToken = new object();
        cache.ReconcileActiveSessions([("chrome#1", originalToken)]);

        var epoch1 = cache.BeginRefreshEpoch();
        Assert.True(cache.TryApplyRefreshedTitle(epoch1, "chrome#1", originalToken, "Original Tab"));

        // Session removed
        cache.ReconcileActiveSessions([]);
        Assert.Equal(string.Empty, cache.GetTitleOrEmpty("chrome#1"));
        Assert.False(cache.TryApplyRefreshedTitle(epoch1, "chrome#1", originalToken, "Late Original"));

        // Same ID reused by a brand new session instance
        var replacementToken = new object();
        cache.ReconcileActiveSessions([("chrome#1", replacementToken)]);
        Assert.Equal(string.Empty, cache.GetTitleOrEmpty("chrome#1"));
        Assert.False(cache.TryApplyRefreshedTitle(epoch1, "chrome#1", originalToken, "Stale Instance"));

        var epoch2 = cache.BeginRefreshEpoch();
        Assert.True(cache.TryApplyRefreshedTitle(epoch2, "chrome#1", replacementToken, "Replacement Tab"));
        Assert.Equal("Replacement Tab", cache.GetTitleOrEmpty("chrome#1"));
    }
}
