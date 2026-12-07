using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Fleetcfg.Tests;

public class HubClientTests
{
    private sealed class Broker : HttpMessageHandler
    {
        public string Reply = """{"secrets":{"CANARY":"synthetic"}}""";
        public readonly List<(Uri Endpoint,string Body)> Requests = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!, await request.Content!.ReadAsStringAsync(ct)));
            return new(HttpStatusCode.OK) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class BrokenResponse(bool unknownCharset) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!unknownCharset) throw new InvalidOperationException("fixture handler error");
            var content = new StringContent("""{"secrets":{}}""", Encoding.UTF8, "application/json");
            content.Headers.ContentType!.CharSet = "unknown-fixture-encoding";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrokerResponseExceptionsRemainOperationalAndPreserveValues(bool unknownCharset)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        using var http = new HttpClient(new BrokenResponse(unknownCharset));
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", """{"agent":{},"hub":"http://hub.test","files":[{"src":"src","dest":"~/target"}]}"""), ("s/src","desired"));
        box.HomeFile(".t3/service.env", "CANARY=\"existing\"\n");
        StateStore.Save(box.Host(), new State { OwnedEnvNames = ["CANARY"] });
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe())
            { Repository = forge.Repo, Broker = new HubClient(http), LauncherStart = _ => null };
        Assert.Equal(0, Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services));
        var state = StateStore.Load(box.Host());
        Assert.Contains("hub unavailable", state.Pending);
        Assert.Equal(["CANARY"], state.OwnedEnvNames);
        Assert.Equal("CANARY=\"existing\"\n", box.ReadHome(".t3/service.env"));
        Assert.Equal("desired", box.ReadHome("target"));
    }

    [Fact]
    public async Task OnlyActiveValidatedTransportReferencesReachBrokerAndChild()
    {
        using var box = new Sandbox();
        var handler = new Broker();
        using var http = new HttpClient(handler);
        var hub = new HubClient(http);
        box.RepoFile("fleetcfg.jsonc", """{"agent":{},"hub":"http://hub.test","merges":[{"file":"~/.t3/userdata/settings.json","fragment":"fragment","validate":"t3-settings"}]}""");
        box.RepoFile("fragment", """{"ignored":"${UNOWNED}","mcpServers":{"test":{"transport":{"type":"http","url":"http://tool","headers":[{"name":"Auth","value":"Bearer ${CANARY}","sensitive":false}]}}}}""");
        var state = new State { Commit = "previous", Results = [new TargetResult("file:~/a", TargetStatus.Refused, "canary-diagnostic")] };
        var plan = new Engine(box.Host(), TimeProvider.System, new FakeProbe()).Plan(box.Repo, state);
        var snap = new Snapshot("abc", box.Repo, Stale: true);
        var delivery = await hub.Sync(box.Host(), plan, state, snap, TestContext.Current.CancellationToken);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://hub.test/v1/sync", request.Endpoint.AbsoluteUri);
        Assert.DoesNotContain("canary-diagnostic", request.Body);
        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal("refused", json.RootElement.GetProperty("results")[0].GetProperty("outcome").GetString());
        Assert.Equal("CANARY", Assert.Single(json.RootElement.GetProperty("names").EnumerateArray()).GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("desiredCommit").ValueKind);
        plan.Manifest.Hub = "http://moved.test";
        var child = TestHelperTests.Start(TestHelperTests.Binary, "env", "CANARY");
        child.Environment["FCFG_TEST_EXPECTED"] = "synthetic";
        delivery.SetChildEnvironment(child.Environment);
        using var process = Process.Start(child)!;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, process.ExitCode);
        foreach (string invalid in new[] { "{}", "{", """{"secrets":{"EXTRA":"bad"}}""", """{"secrets":{"CANARY":null}}""" })
        {
            handler.Reply = invalid;
            delivery = await hub.Sync(box.Host(), plan, state, snap, TestContext.Current.CancellationToken);
            Assert.Null(delivery.Values);
            child.Environment["CANARY"] = "stale";
            delivery.SetChildEnvironment(child.Environment);
            Assert.False(child.Environment.ContainsKey("CANARY"));
        }
        Assert.Equal("moved.test", handler.Requests[^1].Endpoint.Host);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingRequestedNameIsReportedWithoutRevokingItsAssignment(bool previouslyGranted)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        var broker = new Broker();
        using var http = new HttpClient(broker);
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe())
            { Repository = forge.Repo, Broker = new HubClient(http), LauncherStart = _ => null };
        const string manifest = """{"agent":{},"hub":"http://hub.test","merges":[{"file":"~/.t3/userdata/settings.json","fragment":"fragment","validate":"t3-settings"}]}""";
        const string fragment = """{"mcpServers":{"test":{"transport":{"type":"http","url":"http://tool","headers":[{"name":"Auth","value":"Bearer ${CANARY}","sensitive":false}]}}}}""";
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", manifest), ("s/fragment", fragment));
        int Run() => Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services);
        if (previouslyGranted) Assert.Equal(0, Run());
        broker.Reply = """{"secrets":{}}""";
        Assert.Equal(0, Run());
        var state = StateStore.Load(box.Host());
        const string note = "secret delivery failed: CANARY";
        Assert.Contains(note, state.Pending);
        Assert.Contains(note, state.RunNote);
        if (previouslyGranted)
        {
            Assert.Contains("CANARY=\"synthetic\"", box.ReadHome(".t3/service.env"));
            Assert.Equal(["CANARY"], state.OwnedEnvNames);
        }
        else Assert.Empty(state.OwnedEnvNames);
        broker.Reply = """{"secrets":{"CANARY":"rotated"}}""";
        Assert.Equal(0, Run());
        Assert.DoesNotContain(note, StateStore.Load(box.Host()).Pending);
        Assert.Contains("CANARY=\"rotated\"", box.ReadHome(".t3/service.env"));
    }

    [Fact]
    public void ScheduledOutageKeepsOwnershipAndInvalidPlanNeverContactsBroker()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        var broker = new Broker { Reply = "{}" };
        using var http = new HttpClient(broker);
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe())
            { Repository = forge.Repo, Broker = new HubClient(http) };
        var path = box.HomeFile(".t3/service.env", "OLD=\"unchanged\"\n");
        StateStore.Save(box.Host(), new State { OwnedEnvNames = ["OLD"] });
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", """{"agent":{},"hub":"http://hub.test","files":[{"src":"source","dest":"~/managed"}]}"""), ("s/source","desired"));
        int Run() => Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services);
        Run();
        Assert.Single(broker.Requests);
        Assert.Equal("desired", box.ReadHome("managed"));
        Assert.Equal("OLD=\"unchanged\"\n", File.ReadAllText(path));
        Assert.Equal(["OLD"], StateStore.Load(box.Host()).OwnedEnvNames);
        Assert.Contains("hub unavailable", StateStore.Load(box.Host()).Pending);
        broker.Reply = """{"secrets":{}}""";
        Assert.Equal(0, Run());
        Assert.DoesNotContain("hub unavailable", broker.Requests[^1].Body);
        Assert.DoesNotContain("hub unavailable", StateStore.Load(box.Host()).Pending);
        Assert.Equal("", File.ReadAllText(path));
        forge.Sha = new string('c',40);
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", """{"agent":{},"hub":"http://hub.test","files":[{"src":"missing","dest":"~/other"}]}"""));
        Assert.Equal(ExitCodes.Invalid, Run());
        Assert.Equal(2, broker.Requests.Count);
    }
}
