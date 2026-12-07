using System.Diagnostics;

namespace Fleetcfg.Tests;

public class RunCycleTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void OutageAfterPartialApplyKeepsNewestAppliedConfig(bool hadGood, bool appliedIsCached)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe()) { Repository = forge.Repo };
        int Run() => Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services);
        const string first = """{"agent":{},"files":[{"src":"note","dest":"~/note"}]}""";
        const string second = """
            {"agent":{},"files":[{"src":"note","dest":"~/note"},{"src":"extra","dest":"~/extra"}],
             "merges":[{"file":"~/settings.json","fragment":"fragment"}]}
            """;
        string good = forge.Sha;
        if (hadGood)
        {
            forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", first), ("s/note", "v1"));
            Assert.Equal(0, Run());
        }
        box.HomeFile("settings.json", "{user-edited");
        forge.Sha = new string('b', 40);
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", second), ("s/note", "v2"),
            ("s/extra", "new"), ("s/fragment", """{"a":1}"""));
        Assert.Equal(ExitCodes.TargetErrors, Run());
        Assert.Equal(forge.Sha, StateStore.Load(box.Host()).Commit);
        if (!appliedIsCached)
            File.Delete(box.HomePath($".fleetcfg/repo/{forge.Sha}/fleetcfg.jsonc"));
        forge.Offline = true;
        box.HomeFile("note", "drift");
        Assert.Equal(appliedIsCached ? ExitCodes.TargetErrors : ExitCodes.Ok, Run());
        Assert.Equal(appliedIsCached ? "v2" : "v1", box.ReadHome("note"));
        Assert.Equal(appliedIsCached, File.Exists(box.HomePath("extra")));
        Assert.Equal(appliedIsCached ? forge.Sha : good, StateStore.Load(box.Host()).Commit);
    }

    [Fact]
    public void RepairsUnchangedAndOfflineThenRejectsInvalidRevision()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", """{"agent":{"schema":1},"files":[{"src":"note","dest":"~/note"}]}"""), ("s/note", "desired"));
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe()) { Repository = forge.Repo };
        var output = new StringWriter();
        int Run() => Cli.Run(["run"], output, output, services);
        Assert.Equal(0, Run());
        var good = forge.Sha;
        box.HomeFile("note", "drift");
        Assert.Equal(0, Run());
        Assert.Equal("desired", box.ReadHome("note"));
        Assert.Equal(1, forge.ArchiveRequests);
        forge.Offline = true;
        box.HomeFile("note", "drift");
        Assert.Equal(0, Run());
        Assert.Equal("desired", box.ReadHome("note"));
        Assert.Contains("stale", box.ReadHome(".fleetcfg/state.json"));
        forge.Offline = false;
        forge.Sha = new string('b', 40);
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", "{"));
        Assert.Equal(ExitCodes.Invalid, Run());
        Assert.Equal(good, StateStore.Load(box.Host()).LastGoodSha);
        Assert.Equal(0, Cli.Run(["status"], output, output, services));
        Assert.Contains(forge.Sha, output.ToString());
    }

    [Fact]
    public async Task OtherProcessHoldingLockExcludesScheduledAndManualWrites()
    {
        using var box = new Sandbox();
        var host = box.Host();
        Directory.CreateDirectory(host.StateDir);
        using var p = Process.Start(TestHelperTests.Start(TestHelperTests.Binary, "hold-lock", RunLock.PathFor(host)))!;
        try
        {
            Assert.Equal("READY", await p.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken));
            var services = new CliServices(_ => host, TimeProvider.System, new FakeProbe());
            Assert.Equal(0, Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services));
            Assert.Equal(ExitCodes.Busy, Cli.Run(["apply", "--from-dir", box.Repo], TextWriter.Null, TextWriter.Null, services));
            Assert.Single(Directory.GetFileSystemEntries(host.StateDir));
        }
        finally
        {
            p.StandardInput.Close();
            await p.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void ColdOfflineRunReportsFailureAndRotatesLog()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge { Offline = true };
        box.HomeFile(".fleetcfg/log.txt", new string('x', 1024 * 1024));
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe()) { Repository = forge.Repo };
        var output = new StringWriter();
        Assert.InRange(Cli.Run(["run"], output, output, services), 1, 69);
        Assert.True(File.Exists(box.HomePath(".fleetcfg/log.txt.1")));
        Assert.Equal(0, Cli.Run(["status"], output, output, services));
        Assert.Contains("unavailable", output.ToString());
    }
}
