using Microsoft.AspNetCore.TestHost;

namespace Fleetcfg.Tests;

public class StatusStoreTests
{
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
