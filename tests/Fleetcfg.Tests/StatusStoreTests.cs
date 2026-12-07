using Microsoft.AspNetCore.TestHost;

namespace Fleetcfg.Tests;

public class StatusStoreTests
{
    [Theory]
    [InlineData("")]
    [InlineData("{truncated")]
    [InlineData("null")]
    [InlineData("""{"broken":null}""")]
    public async Task UnreadableStoreIsPreservedAndHubAcceptsNewRows(string damaged)
    {
        using var box = new Sandbox();
        var ct = TestContext.Current.CancellationToken;
        string path = box.HomeFile("data/status.json", damaged);
        await using var app = HubSyncTests.Build(path, TimeProvider.System);
        await app.StartAsync(ct);
        using var client = app.GetTestClient();
        Assert.Equal("{}", File.ReadAllText(path));
        Assert.Equal(damaged, File.ReadAllText(path + ".bad"));
        using var posted = await HubSyncTests.Post(client, HubSyncTests.Body);
        posted.EnsureSuccessStatusCode();
        Assert.Contains("mini", File.ReadAllText(path));
        Assert.Equal(damaged, File.ReadAllText(path + ".bad"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetiredRowsExpireOnLoadAndOnReceipt(bool restart)
    {
        var ct = TestContext.Current.CancellationToken;
        using var box = new Sandbox();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        string path = box.HomePath("data/status.json");
        await using var first = HubSyncTests.Build(path, clock);
        await first.StartAsync(ct);
        using var original = first.GetTestClient();
        using var old = await HubSyncTests.Post(original, HubSyncTests.Body.Replace("mini", "retired"));
        old.EnsureSuccessStatusCode();
        clock.Now += TimeSpan.FromDays(1);
        using var active = await HubSyncTests.Post(original, HubSyncTests.Body.Replace("mini", "active"));
        active.EnsureSuccessStatusCode();
        clock.Now += TimeSpan.FromDays(6);
        if (restart) await first.StopAsync(ct);
        await using var second = restart ? HubSyncTests.Build(path, clock) : null;
        if (second is not null) await second.StartAsync(ct);
        else
        {
            using var renamed = await HubSyncTests.Post(original, HubSyncTests.Body.Replace("mini", "renamed"));
            renamed.EnsureSuccessStatusCode();
        }
        using var client = (second ?? first).GetTestClient();
        string page = await client.GetStringAsync("/", ct);
        Assert.DoesNotContain(">retired<", page);
        Assert.DoesNotContain("retired", File.ReadAllText(path));
        Assert.Contains(">active<", page);
    }

    [Fact]
    public async Task RowsPersistAndCompareSuccessiveKnownExpectationsAndReceiptTimes()
    {
        using var box = new Sandbox();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        string path = box.HomePath("data/status.json");
        string served = HubSyncTests.Body.Replace("\"EXPORTED\",\"UNDECLARED\",\"EMPTY\"", "\"EXPORTED\"");
        await using (var app = HubSyncTests.Build(path, clock))
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            using var client = app.GetTestClient();
            await Task.WhenAll(Enumerable.Range(0, 12).Select(i => HubSyncTests.Post(client,
                served.Replace("mini", "node-" + i))));
            Assert.DoesNotContain("class=\"error\"", await client.GetStringAsync("/", TestContext.Current.CancellationToken));
        }
        await using var next = HubSyncTests.Build(path, clock);
        await next.StartAsync(TestContext.Current.CancellationToken);
        using var c = next.GetTestClient();
        string page = await c.GetStringAsync("/", TestContext.Current.CancellationToken);
        for (int i = 0; i < 12; i++) Assert.Contains($">node-{i}<", page);
        string body = served.Replace("mini", "node-0");
        await HubSyncTests.Post(c, body);
        Assert.Contains("class=\"error\"", await c.GetStringAsync("/", TestContext.Current.CancellationToken));
        await HubSyncTests.Post(c, body.Replace("\"b\"", "null"));
        page = await c.GetStringAsync("/", TestContext.Current.CancellationToken);
        Assert.Contains("unknown", page);
        Assert.DoesNotContain("class=\"error\"", page);
        clock.Now += TimeSpan.FromMinutes(30);
        Assert.DoesNotContain("class=\"error\"", await c.GetStringAsync("/", TestContext.Current.CancellationToken));
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.Contains("class=\"error\"", await c.GetStringAsync("/", TestContext.Current.CancellationToken));
    }
}
