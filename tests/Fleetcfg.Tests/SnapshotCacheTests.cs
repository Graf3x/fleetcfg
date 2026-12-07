namespace Fleetcfg.Tests;

public class SnapshotCacheTests
{
    [Fact]
    public async Task HeadThenArchiveAndWarmFallback()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        using var http = new HttpClient();
        var cache = new SnapshotCache(http, forge.Repo, box.Repo);
        var first = await cache.FetchAsync(null, TestContext.Current.CancellationToken);
        Assert.False(first.Stale);
        Assert.True(File.Exists(Path.Combine(first.Directory, "fleetcfg.jsonc")));
        Assert.Equal(first, await cache.FetchAsync(first.Sha, TestContext.Current.CancellationToken));
        Assert.Equal(1, forge.ArchiveRequests);
        forge.Offline = true;
        Assert.True((await cache.FetchAsync(first.Sha, TestContext.Current.CancellationToken)).Stale);
        await Assert.ThrowsAsync<SnapshotException>(() => cache.FetchAsync(null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("duplicate")]
    [InlineData("escape")]
    public async Task RejectedArchivePreservesGoodSnapshot(string error)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        using var http = new HttpClient();
        var cache = new SnapshotCache(http, forge.Repo, box.Repo);
        var good = await cache.FetchAsync(null, TestContext.Current.CancellationToken);
        forge.Sha = new string('b', 40);
        forge.Archive = error switch
        {
            "truncated" => forge.Archive[..^6],
            "duplicate" => FixtureForge.Pack(("s/fleetcfg.jsonc", "{}"), ("s/fleetcfg.jsonc", "bad")),
            _ => FixtureForge.Pack(("s/fleetcfg.jsonc", "{}"), ("s/../escape", "bad"))
        };
        var fallback = await cache.FetchAsync(good.Sha, TestContext.Current.CancellationToken);
        Assert.True(fallback.Stale);
        Assert.Equal(good.Directory, fallback.Directory);
        Assert.Single(Directory.GetFileSystemEntries(box.Repo));
    }
}
