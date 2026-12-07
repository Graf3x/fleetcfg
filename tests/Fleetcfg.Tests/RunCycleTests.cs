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

    [Theory]
    [InlineData("short", "Incomplete gzip archive")]
    [InlineData("member", "Invalid archive member path")]
    [InlineData("manifest", "Archive lacks")]
    public void WarmHostWithRejectedCommitReportsWhy(string fault, string reason)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", """{"agent":{},"files":[{"src":"note","dest":"~/note"}]}"""),
            ("s/note", "applied"));
        var output = new StringWriter();
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe()) { Repository = forge.Repo };
        int Run() => Cli.Run(["run"], output, output, services);
        string applied = forge.Sha;
        Assert.Equal(0, Run());
        box.HomeFile("note", "drift");
        forge.Sha = new string('c', 40);
        forge.Archive = fault switch
        {
            "short" => [1, 2, 3],
            "member" => FixtureForge.Pack(("s/not:a-filename", "unused")),
            _ => FixtureForge.Pack(("s/README", "missing manifest"))
        };
        Assert.Equal(6, Run());
        Assert.Equal("applied", box.ReadHome("note"));
        var state = StateStore.Load(box.Host());
        Assert.Equal(forge.Sha, state.AttemptedSha);
        Assert.Equal(applied, state.Commit);
        Assert.Equal(applied, state.LastGoodSha);
        Assert.Contains(reason, state.RunNote);
        output.GetStringBuilder().Clear();
        Assert.Equal(0, Cli.Run(["status"], output, output, services));
        Assert.Contains(forge.Sha, output.ToString());
        Assert.Contains(reason, output.ToString());
        forge.Sha = applied;
        Assert.Equal(0, Run());
        Assert.DoesNotContain(reason, StateStore.Load(box.Host()).RunNote);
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
    public void ColdOfflineRunPrunesOnlyExpiredWorkDirectories()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge { Offline = true };
        var clock = new FixedClock(new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero));
        var services = new CliServices(_ => box.Host(), clock, new FakeProbe()) { Repository = forge.Repo };
        void Work(string relative, int minutes)
        {
            var path = box.HomePath(".fleetcfg/" + relative);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "partial"), "scratch");
            Directory.SetLastWriteTimeUtc(path, clock.Now.AddMinutes(-minutes).UtcDateTime);
        }
        Work("repo/.stage-expired", 61);
        Work("bin/.install-expired", 61);
        Work("repo/.stage-recent", 60);
        Work("bin/.install-recent", 1);
        Work("repo/other", 90);
        Work("bin/.stage-other", 90);
        Assert.Equal(6, Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services));
        Assert.False(Directory.Exists(box.HomePath(".fleetcfg/repo/.stage-expired")));
        Assert.False(Directory.Exists(box.HomePath(".fleetcfg/bin/.install-expired")));
        foreach (string keep in new[] { "repo/.stage-recent", "bin/.install-recent", "repo/other", "bin/.stage-other" })
            Assert.Equal("scratch", box.ReadHome(".fleetcfg/" + keep + "/partial"));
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

    [Fact]
    public void EnsuresRunAfterTargetsAndAFailureIsATargetError()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        string codex = box.HomeFile("bin/codex", "");
        var commands = new FakeCommands();
        bool noteWritten = false;
        commands.Reply = _ => { noteWritten = File.Exists(box.HomePath("note")); return new(1, "boom"); };
        var services = new CliServices(_ => box.Host("linux", "testhost", Path.GetDirectoryName(codex)!), TimeProvider.System,
            new FakeProbe { Outputs = { [codex] = "codex-cli 0.180.0" } }) { Repository = forge.Repo, Commands = commands };
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", """
            {"agent":{},"files":[{"src":"note","dest":"~/note"}],
             "ensures":[{"tool":"codex","check":["{codex}","plugin","marketplace","list"],"match":"x","run":["{codex}","add"]}]}
            """), ("s/note", "v1"));
        var stdout = new StringWriter();

        Assert.Equal(ExitCodes.TargetErrors, Cli.Run(["run"], stdout, TextWriter.Null, services));

        Assert.True(noteWritten);
        Assert.Contains("failed     ensure:codex:", stdout.ToString());
        var state = StateStore.Load(box.Host());
        Assert.Contains(state.Results, r => r.Id.StartsWith("ensure:codex:") && r.Status == TargetStatus.Failed);
        Assert.Empty(state.Ensures);
    }

    [Theory]
    [InlineData(0.5, 10)]
    [InlineData(5, 8)]
    [InlineData(12.5, 1)]
    [InlineData(20, 1)]
    public void TrialLimitLeavesRoomInTheOuterRun(double elapsedMinutes, double limitMinutes) =>
        Assert.Equal(TimeSpan.FromMinutes(limitMinutes), RunCycle.TrialLimit(TimeSpan.FromMinutes(elapsedMinutes)));
}
