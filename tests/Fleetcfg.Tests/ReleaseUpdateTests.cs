using System.Security.Cryptography;
using System.Text;

namespace Fleetcfg.Tests;

public class ReleaseUpdateTests
{
    internal static readonly string Asset = OperatingSystem.IsWindows() ? "fleetcfg-win-x64.exe" : "fleetcfg-linux-x64";
    internal static string ServeRelease(FixtureForge server, string version)
    {
        var path = "/releases/download/v" + version + "/";
        byte[] image = File.ReadAllBytes(TestHelperTests.Binary);
        server.Assets[path + Asset] = image;
        server.Assets[path + "SHA256SUMS"] = Encoding.ASCII.GetBytes($"{Convert.ToHexString(SHA256.HashData(image))}  {Asset}\n");
        return path;
    }

    [Theory]
    [InlineData("wrongHash")]

    [InlineData("selftest")]
    public async Task ConfirmedBadPinIsSuppressedUntilItChanges(string fault)
    {
        using var box = new Sandbox();
        using var server = new FixtureForge();
        using var http = new HttpClient();
        var state = new State();
        var host = box.Host();
        var updater = new ReleaseUpdate(http, server.Releases);
        var snapshot = new Snapshot(server.Sha, box.Repo);
        var path = ServeRelease(server, "1.2.3") + "SHA256SUMS";
        if (fault == "selftest") box.RepoFile("fixture-selftest", "70");
        else server.Assets[path] = Encoding.ASCII.GetBytes($"{new string('0', 64)}  {Asset}\n");
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"version":"1.2.3","schema":99},"files":"new schema"}""");
        await Assert.ThrowsAsync<ReleaseException>(() => updater.Prepare(host, snapshot, state, "1.0.0"));
        Assert.Equal("1.2.3", state.FailedPin);
        var count = server.AssetRequests;
        await Assert.ThrowsAsync<ReleaseException>(() => updater.Prepare(host, snapshot, state, "1.0.0"));
        Assert.Equal(count, server.AssetRequests);
        box.RepoFile("fixture-selftest", "0");
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"version":"1.2.4","schema":99},"files":"new schema"}""");
        ServeRelease(server, "1.2.4");
        var staged = await updater.Prepare(host, snapshot, state, "1.0.0");
        Assert.NotNull(staged);
        Assert.Equal(File.ReadAllBytes(TestHelperTests.Binary), File.ReadAllBytes(staged.Path));
        Assert.Null(state.FailedPin);
    }

    // A busy candidate image is a launch race, not a bad release (R12b).
    [Fact]
    public async Task CandidateStagedWhileOtherThreadsForkIsNotRecordedAsBad()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "ETXTBSY is a Linux exec race");
        using var box = new Sandbox();
        using var server = new FixtureForge();
        using var http = new HttpClient();
        var updater = new ReleaseUpdate(http, server.Releases);
        var snapshot = new Snapshot(server.Sha, box.Repo);
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"version":"1.2.3"}}""");
        ServeRelease(server, "1.2.3");
        await using var forks = new ForkPressure();
        for (int i = 0; i < 40; i++)
        {
            var state = new State();
            var staged = await updater.Prepare(box.Host(), snapshot, state, "1.0.0");
            Assert.NotNull(staged);
            Assert.Null(state.FailedPin);
        }
    }

    [Theory]
    [InlineData("selftest-2")]
    [InlineData("selftest-5")]
    [InlineData("missing-checksum")]
    [InlineData("duplicate-checksum")]
    [InlineData("cannot-launch")]
    public async Task TransientPreflightFailureIsRetried(string fault)
    {
        using var box = new Sandbox();
        using var server = new FixtureForge();
        using var http = new HttpClient();
        var updater = new ReleaseUpdate(http, server.Releases);
        var state = new State();
        var snap = new Snapshot(server.Sha, box.Repo);
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"version":"1.2.3"}}""");
        string root = ServeRelease(server, "1.2.3");
        string checksum = root + "SHA256SUMS";
        byte[] sums = server.Assets[checksum];
        switch (fault)
        {
            case "missing-checksum": server.Assets[checksum] = []; break;
            case "duplicate-checksum": server.Assets[checksum] = [.. sums, .. sums]; break;
            case "cannot-launch":
                byte[] invalidImage = [0, 0, 0, 0];
                server.Assets[root + Asset] = invalidImage;
                server.Assets[checksum] = Encoding.ASCII.GetBytes($"{Convert.ToHexString(SHA256.HashData(invalidImage))}  {Asset}\n");
                break;
            default: box.RepoFile("fixture-selftest", fault.Split('-')[1]); break;
        }
        await Assert.ThrowsAsync<ReleaseException>(() => updater.Prepare(box.Host(), snap, state, "1.0.0"));
        Assert.Null(state.FailedPin);
        ServeRelease(server, "1.2.3");
        box.RepoFile("fixture-selftest", "0");
        Assert.NotNull(await updater.Prepare(box.Host(), snap, state, "1.0.0"));
    }

    [Fact]
    public async Task TransportFailureRetriesAndInvalidPinNeverRequestsAnAsset()
    {
        using var box = new Sandbox();
        using var server = new FixtureForge();
        using var http = new HttpClient();
        var updater = new ReleaseUpdate(http, server.Releases);
        var state = new State();
        var snap = new Snapshot(server.Sha, box.Repo);
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"version":"latest"}}""");
        await Assert.ThrowsAsync<ManifestException>(() => updater.Prepare(box.Host(), snap, state, "1.0.0"));
        Assert.Equal(0, server.AssetRequests);
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"version":"2.0.0"}}""");
        await Assert.ThrowsAsync<ReleaseException>(() => updater.Prepare(box.Host(), snap, state, "1.0.0"));
        Assert.Null(state.FailedPin);
        ServeRelease(server, "2.0.0");
        Assert.NotNull(await updater.Prepare(box.Host(), snap, state, "1.0.0"));
    }

    private sealed class InterruptedDownload : MemoryStream
    {
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct)
        {
            await destination.WriteAsync(new byte[] { 1, 2, 3 }, ct);
            throw new IOException("fixture connection dropped");
        }
    }

    private sealed class BrokenRelease : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            HttpContent content = request.RequestUri!.AbsolutePath.EndsWith("/SHA256SUMS", StringComparison.Ordinal)
                ? new StringContent($"{new string('0', 64)}  {Asset}\n")
                : new StreamContent(new InterruptedDownload());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task DroppedDownloadReturnsRetryableUpdateErrorAndRemovesPartialAsset()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        using var http = new HttpClient(new BrokenRelease());
        var updater = new ReleaseUpdate(http, forge.Releases);
        var state = new State();
        var snap = new Snapshot(forge.Sha, box.Repo);
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"version":"1.2.3"}}""");
        var error = await Assert.ThrowsAsync<ReleaseException>(() => updater.Prepare(box.Host(), snap, state, "1.0.0"));
        Assert.Contains("1.2.3", error.Message);
        Assert.Contains("retry", error.Message);
        Assert.Null(state.FailedPin);
        Assert.Empty(Directory.GetFiles(box.HomePath(".fleetcfg/bin")));
    }

    [Fact]
    public void SelftestValidatesWithoutChangingTargetsOrCreatingState()
    {
        using var box = new Sandbox();
        box.HomeFile("target", "existing");
        box.RepoFile("source", "desired");
        box.RepoFile("fleetcfg.jsonc", """{"agent":{},"files":[{"src":"source","dest":"~/target"}]}""");
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe());
        int Test() => Cli.Run(["selftest", "--from-dir", box.Repo], TextWriter.Null, TextWriter.Null, services);
        Assert.Equal(0, Test());
        box.RepoFile("fleetcfg.jsonc", """{"agent":{"schema":999}}""");
        Assert.Equal(ExitCodes.NeedsUpgrade, Test());
        Assert.False(Directory.Exists(box.Host().StateDir));
        Assert.Equal("existing", box.ReadHome("target"));
    }
}
