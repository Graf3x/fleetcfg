using System.Diagnostics;

namespace Fleetcfg.Tests;

public class ReleaseTrialTests
{
    private const string Pin = "1.2.3";
    private static string Current(Sandbox b) => b.HomePath(".fleetcfg/bin/fleetcfg" + (OperatingSystem.IsWindows() ? ".exe" : ""));
    private static string Previous(Sandbox b) => b.HomePath(".fleetcfg/bin/fleetcfg.prev" + (OperatingSystem.IsWindows() ? ".exe" : ""));
    private static CliServices Services(Sandbox b, FixtureForge f, TimeSpan timeout) =>
        new(_ => b.Host(), TimeProvider.System, new FakeProbe()) { Repository = f.Repo, ReleaseBase = f.Releases, TrialTimeout = timeout };

    [Theory]
    [InlineData("0", false)]
    [InlineData("2", false)]
    [InlineData("70", true)]
    [InlineData("throw", true)]
    [InlineData("sleep", true)]
    [InlineData("tree", true)]
    public void ScheduledRunDownloadsStagesAndJudgesRealCandidate(string outcome, bool rolledBack)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        ReleaseUpdateTests.ServeRelease(forge, Pin);
        // Deliberately unreadable by the old full manifest loader: bootstrap must go first.
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", """{"agent":{"version":"1.2.3","schema":99},"files":"future"}"""),
            ("s/fixture-trial", outcome));
        var services = Services(box, forge, outcome is "sleep" or "tree" ? TimeSpan.FromSeconds(4) : TimeSpan.FromSeconds(20));
        Directory.CreateDirectory(Path.GetDirectoryName(Current(box))!);
        File.WriteAllText(Current(box), "previous image");
        int Run() => Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services);
        int code = Run();
        var state = StateStore.Load(box.Host());
        Assert.Equal("previous image", File.ReadAllText(Previous(box)));
        if (rolledBack)
        {
            Assert.True(ExitCodes.IsBinaryFailure(code), state.RunNote);
            Assert.Equal("previous image", File.ReadAllText(Current(box)));
            Assert.Equal(Pin, state.FailedPin);
            if (outcome == "tree")
            {
                // The descendant held this file open exclusively while the candidate hung.
                string marker = Path.Combine(box.Host().StateDir, "repo", forge.Sha, "descendant.lock");
                using var unlocked = File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            var requests = forge.AssetRequests;
            Assert.NotEqual(0, Run());
            Assert.Equal(requests, forge.AssetRequests);
        }
        else
        {
            Assert.Equal(int.Parse(outcome), code);
            Assert.Equal(File.ReadAllBytes(TestHelperTests.Binary), File.ReadAllBytes(Current(box)));
            Assert.Equal(Pin, state.TrialVersion);
            Assert.Null(state.FailedPin);
            // Fake candidate changes its ledger; parent must not save its old copy back over it.
            Assert.Equal("child-state", state.LastGoodSha);
            using var ledger = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(StateStore.PathFor(box.Host())));
            Assert.Equal("preserve me", ledger.RootElement.GetProperty("futureReleaseField").GetString());
            Assert.Equal(0, state.BinaryStrikes);
        }
    }

    [Theory]
    [InlineData("bad-release", 1)]
    [InlineData("release-unreachable", 1)]
    [InlineData("release-unreachable", 99)]
    public void RejectedPinStillAppliesSupportedConfigWithCurrentBinary(string fault, int schema)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge();
        if (fault == "bad-release") ReleaseUpdateTests.ServeRelease(forge, Pin);
        string manifest = $$"""{"agent":{"schema":{{schema}},"version":"1.2.3"},"files":[{"src":"source","dest":"~/note"}]}""";
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", manifest), ("s/source", "desired"), ("s/fixture-selftest", "70"));
        var services = Services(box, forge, TimeSpan.FromSeconds(10));
        int Run() => Cli.Run(["run"], TextWriter.Null, TextWriter.Null, services);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            box.HomeFile("note", "drift");
            Assert.Equal(7, Run());
            var state = StateStore.Load(box.Host());
            Assert.Contains(Pin, state.RunNote);
            Assert.Equal(schema == 1 ? "desired" : "drift", box.ReadHome("note"));
            Assert.Equal(schema == 1 ? forge.Sha : null, state.Commit);
            if (schema != 1) Assert.Contains("needs-upgrade", state.RunNote);
            string log = box.ReadHome(".fleetcfg/log.txt");
            Assert.Contains("exit=7", log);
            Assert.Contains(Pin, log);
        }
    }

    [Fact]
    public void HostTargetErrorsBelongToTrialAfterSuccessfulPreflight()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{"agent":{},"merges":[{"file":"~/settings.json","fragment":"fragment"}]}""");
        box.RepoFile("fragment", """{"managed":true}""");
        box.HomeFile("settings.json", "{unreadable json");
        var services = new CliServices(_ => box.Host(), TimeProvider.System, new FakeProbe());
        int Invoke(params string[] args) => Cli.Run(args, TextWriter.Null, TextWriter.Null, services);
        Assert.Equal(0, Invoke("selftest", "--from-dir", box.Repo));
        Assert.Equal(ExitCodes.TargetErrors, Invoke("apply", "--from-dir", box.Repo, "--dry-run"));
        Assert.Equal("{unreadable json", box.ReadHome("settings.json"));
    }

    [Fact]
    public void TrialUsesSelectedSnapshotOnceUnderParentLock()
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge { Offline = true };
        var host = box.Host();
        var dir = Path.Combine(host.StateDir, "repo", forge.Sha);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "fleetcfg.jsonc"), """{"agent":{"schema":1},"files":[{"src":"source","dest":"~/test"}]}""");
        File.WriteAllText(Path.Combine(dir, "source"), "applied");
        using var held = RunLock.TryAcquire(host);
        StateStore.Save(host, new State { AttemptedSha = forge.Sha, TrialVersion = BuildInfo.Version, TrialPending = true });
        var services = Services(box, forge, TimeSpan.FromSeconds(1));
        Assert.Equal(0, Cli.Run(["run","--trial","--from-dir",dir], TextWriter.Null, TextWriter.Null, services));
        Assert.Equal("applied", box.ReadHome("test"));
        Assert.Equal(forge.Sha, StateStore.Load(host).LastGoodSha);
        Assert.Equal(0, forge.AssetRequests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(69)]
    public void OrderlyResultsBreakTheFailureStreak(int exit)
    {
        using var box = new Sandbox();
        var host = box.Host();
        Directory.CreateDirectory(host.StateDir);
        var state = new State { TrialVersion = BuildInfo.Version, BinaryStrikes = 2 };
        Assert.True(ReleaseTrial.BeginAttempt(host, state));
        ReleaseTrial.FinishAttempt(host, exit);
        Assert.Equal(0, StateStore.Load(host).BinaryStrikes);
    }

    [Theory]
    [InlineData(false, ExitCodes.Invalid)]
    [InlineData(true, 6)]
    public void HandledScheduledFailuresResetTwoStrikes(bool offline, int expected)
    {
        using var box = new Sandbox();
        using var forge = new FixtureForge { Offline = offline };
        forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", "{bad json"));
        Directory.CreateDirectory(box.Host().StateDir);
        StateStore.Save(box.Host(), new State { TrialVersion = BuildInfo.Version, BinaryStrikes = 2 });
        int code = Cli.Run(["run"], TextWriter.Null, TextWriter.Null, Services(box, forge, TimeSpan.FromSeconds(1)));
        Assert.Equal(expected, code);
        var state = StateStore.Load(box.Host());
        Assert.Equal(0, state.BinaryStrikes);
        Assert.Null(state.FailedPin);
    }

    [Fact]
    public void CrashKillCrashRestoresPreviousAndSuppressesOnlyCandidatePin()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(Path.GetDirectoryName(Current(box))!);
        File.WriteAllText(Current(box), "bad");
        File.WriteAllText(Previous(box), "good");
        var host = box.Host();
        StateStore.Save(host, new State { TrialVersion = BuildInfo.Version });
        Assert.True(ReleaseTrial.BeginAttempt(host, StateStore.Load(host)));
        ReleaseTrial.FinishAttempt(host, 70);
        Assert.True(ReleaseTrial.BeginAttempt(host, StateStore.Load(host)));
        // Simulate a time-limit kill: there is no process left to call FinishAttempt.
        Assert.True(ReleaseTrial.BeginAttempt(host, StateStore.Load(host)));
        ReleaseTrial.FinishAttempt(host, -1);
        Assert.Equal("good", File.ReadAllText(Current(box)));
        Assert.Equal("good", File.ReadAllText(Previous(box)));
        Assert.Equal(BuildInfo.Version, StateStore.Load(host).FailedPin);
    }

    [Fact]
    public void ThirdTimeLimitKillIsRecoveredAtNextStartup()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(Path.GetDirectoryName(Current(box))!);
        File.WriteAllText(Current(box), "bad");
        File.WriteAllText(Previous(box), "good");
        var host = box.Host();
        var state = new State { TrialVersion = BuildInfo.Version, BinaryStrikes = 3 };
        Assert.False(ReleaseTrial.BeginAttempt(host, state));
        Assert.Equal("good", File.ReadAllText(Current(box)));
    }

    [Fact]
    public void LaunchFailureIsNotABinaryFailure()
    {
        using var box = new Sandbox();
        string exe = box.HomePath("absent" + Path.GetExtension(TestHelperTests.Binary));
        Assert.ThrowsAny<IOException>(() => BoundedProcess.Run(exe, ["exit", "0"], TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrialLaunchFailureRestoresCurrentAndItsRollbackState(bool hadPrevious)
    {
        using var box = new Sandbox();
        var host = box.Host();
        Directory.CreateDirectory(Path.GetDirectoryName(Current(box))!);
        File.WriteAllText(Current(box), "current");
        if (hadPrevious) File.WriteAllText(Previous(box), "earlier");
        var state = new State { TrialVersion = hadPrevious ? BuildInfo.Version : null };
        StateStore.Save(host, state);
        string staged = Current(box) + ".candidate";
        File.WriteAllBytes(staged, [0, 1, 2, 3]);
        Assert.Throws<ReleaseException>(() => ReleaseTrial.Activate(host, state, new StagedRelease(Pin, staged),
            new Snapshot(new string('a', 40), box.Repo), TimeSpan.FromSeconds(1)));
        var after = StateStore.Load(host);
        Assert.Equal(hadPrevious ? BuildInfo.Version : null, after.TrialVersion);
        Assert.Equal(0, after.BinaryStrikes);
        Assert.False(after.TrialPending);
        Assert.Null(after.FailedPin);
        Assert.Equal("current", File.ReadAllText(Current(box)));
        Assert.Equal(hadPrevious ? "earlier" : "current", File.ReadAllText(Previous(box)));
    }

    [Fact]
    public void FailedActivationKeepsEarlierRollbackTracking()
    {
        using var box = new Sandbox();
        var host = box.Host();
        Directory.CreateDirectory(Path.GetDirectoryName(Current(box))!);
        File.WriteAllText(Current(box), "current");
        File.WriteAllText(Previous(box), "previous");
        var state = new State { TrialVersion = BuildInfo.Version, BinaryStrikes = 1 };
        StateStore.Save(host, state);
        var missing = new StagedRelease(Pin, Path.Combine(host.StateDir, "missing"));
        Assert.ThrowsAny<IOException>(() => ReleaseTrial.Activate(host, state, missing,
            new Snapshot(new string('a', 40), box.Repo), TimeSpan.FromSeconds(1)));
        Assert.Equal(BuildInfo.Version, StateStore.Load(host).TrialVersion);
        Assert.Equal("current", File.ReadAllText(Current(box)));
        Assert.Equal("previous", File.ReadAllText(Previous(box)));
    }

    [Fact]
    public void FailedSecondRenameRestoresLaunchPath()
    {
        using var box = new Sandbox();
        var dir = Path.GetDirectoryName(Current(box))!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(Current(box), "working");
        Assert.ThrowsAny<IOException>(() => ReleaseTrial.Swap(Current(box), Previous(box), Path.Combine(dir,"missing")));
        Assert.Equal("working", File.ReadAllText(Current(box)));
        Assert.Equal("working", File.ReadAllText(Previous(box)));
    }

    [Fact]
    public async Task RunningExecutableCanBeRetainedAsPrevious()
    {
        using var box = new Sandbox();
        string dir = Path.GetDirectoryName(Current(box))!;
        Directory.CreateDirectory(dir);
        File.Copy(TestHelperTests.Binary, Current(box));
        using var p = TestHelperTests.Launch(TestHelperTests.Start(Current(box), "hold-lock", Path.Combine(dir, "ready")));
        try
        {
            Assert.Equal("READY", await p.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken));
            string next = Path.Combine(dir, "next");
            File.WriteAllText(next, "next");
            ReleaseTrial.Swap(Current(box), Previous(box), next);
            Assert.False(p.HasExited);
            Assert.Equal(File.ReadAllBytes(TestHelperTests.Binary), File.ReadAllBytes(Previous(box)));
            Assert.Equal("next", File.ReadAllText(Current(box)));
        }
        finally
        {
            p.StandardInput.Close();
            await p.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }
}
