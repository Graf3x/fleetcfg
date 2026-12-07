using System.Net;
using System.Text;
using System.Text.Json;
using Fleetcfg.Hub;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace Fleetcfg.Tests;

public class HubSyncTests
{
    internal const string Body = """
        {"host":"mini","os":"linux","version":"1","commit":"a","desiredCommit":"b","desiredVersion":"1",
         "results":[{"target":"file","outcome":"unchanged","message":"private-canary"}],"pending":["private-canary"],"names":["EXPORTED","UNDECLARED","EMPTY"]}
        """;
    internal static WebApplication Build(string path, TimeProvider clock, string edge = "")
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["FCFG_EDGE_ADDR"] = edge, ["FCFG_SECRET_EXPORTED"] = "secret-canary",
            ["UNDECLARED"] = "private-canary", ["FCFG_SECRET_EMPTY"] = ""
        });
        return HubApp.Build(builder, clock, path);
    }
    internal static Task<HttpResponseMessage> Post(HttpClient c, string body) =>
        c.PostAsync("/v1/sync", new StringContent(body, Encoding.UTF8, "application/json"));

    [Fact]
    public async Task OnlyRequestedExportsReturnAndDiagnosticsNeverPersistValues()
    {
        using var box = new Sandbox();
        string path = box.HomePath("status.json");
        await using var app = Build(path, TimeProvider.System);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        using var response = await Post(client, Body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var entry = Assert.Single(json.RootElement.GetProperty("secrets").EnumerateObject());
        Assert.Equal("EXPORTED", entry.Name);
        Assert.Equal("secret-canary", entry.Value.GetString());
        string diagnostics = File.ReadAllText(path) + await client.GetStringAsync("/", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("canary", diagnostics);
        Assert.DoesNotContain("EXPORTED", diagnostics);
        foreach (string name in new[] { "UNDECLARED", "EMPTY" })
        {
            Assert.Contains("secret delivery failed: " + name, File.ReadAllText(path));
            Assert.Contains("secret delivery failed: " + name, await client.GetStringAsync("/", TestContext.Current.CancellationToken));
        }
        Assert.Contains("class=\"error\"", await client.GetStringAsync("/", TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, "{")).StatusCode);
    }

    [Theory]
    [InlineData("192.0.2.8", 403)]
    [InlineData(null, 403)]
    [InlineData("::ffff:192.0.2.7", 400)]
    public async Task FenceUsesImmediatePeer(string? peer, int expected)
    {
        using var box = new Sandbox();
        await using var app = Build(box.HomePath("status.json"), TimeProvider.System, "192.0.2.7");
        await app.StartAsync(TestContext.Current.CancellationToken);
        var context = await app.GetTestServer().SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = peer is null ? null : IPAddress.Parse(peer);
            c.Request.Method = "POST";
            c.Request.Path = "/v1/sync";
            c.Request.Headers["X-Forwarded-For"] = "192.0.2.7";
        }, TestContext.Current.CancellationToken);
        Assert.Equal(expected, context.Response.StatusCode);
    }

    [Fact]
    public void InvalidFenceFailsStartup()
    {
        using var box = new Sandbox();
        Assert.ThrowsAny<ArgumentException>(() => Build(box.HomePath("status.json"), TimeProvider.System, "bad"));
    }
}
