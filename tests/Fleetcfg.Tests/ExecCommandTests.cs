using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Fleetcfg.Tests;

public class ExecCommandTests
{
    private sealed class Broker(string? reply) : HttpMessageHandler
    {
        public readonly List<string> Bodies = [];
        public bool HangAfterFirst;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            if (reply is null) throw new HttpRequestException("fixture hub is down");
            if (HangAfterFirst && Bodies.Count > 1) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    // Requests two names; the hub fixture grants only the first.
    private const string Manifest = """
        {"agent":{},"hub":"http://hub.test",
         "skills":{"src":"skills","to":{"claude":"~/.claude/skills"}},
         "merges":[{"file":"~/.t3/userdata/settings.json","fragment":"t3.json","validate":"t3-settings"}]}
        """;
    private const string Fragment = """
        {"mcpServers":{"test":{"transport":{"type":"http","url":"http://tool","headers":[
          {"name":"A","value":"Bearer ${FCFG_EXEC_CANARY}","sensitive":false},
          {"name":"B","value":"${FCFG_EXEC_WITHHELD}","sensitive":false}]}}}}
        """;

    private sealed class Rig : IDisposable
    {
        public readonly Sandbox Box = new();
        public readonly FixtureForge Forge = new();
        public readonly Broker Hub;
        private readonly HttpClient _http;
        public readonly StringWriter Out = new();
        public readonly StringWriter Err = new();
        public string Report => Path.Combine(Box.Root, "report.json");

        public Rig(string? hubReply = """{"secrets":{"FCFG_EXEC_CANARY":"synthetic"}}""", string manifest = Manifest)
        {
            Hub = new Broker(hubReply);
            _http = new HttpClient(Hub);
            Forge.Archive = FixtureForge.Pack(("s/fleetcfg.jsonc", manifest), ("s/t3.json", Fragment),
                ("s/skills/demo/SKILL.md", "---\nname: demo\n---\n"), ("s/plain.json", """{"a":1}"""));
        }

        public ICommandRunner Commands = BoundedCommands.Instance;

        public CliServices Services(WorkloadLauncher? launch = null) =>
            new(_ => Box.Host(), TimeProvider.System, new FakeProbe())
            {
                Commands = Commands,
                Repository = Forge.Repo,
                ReleaseBase = Forge.Releases,
                Broker = new HubClient(_http),
                LauncherStart = _ => null,
                Launch = launch ?? Workload.Spawn,
            };

        public int Exec(params string[] command) => Exec(null, command);

        public int Exec(WorkloadLauncher? launch, params string[] command) => Raw(launch, ["--", .. command]);

        public int Raw(WorkloadLauncher? launch, string[] args) => Cli.Run(["exec", .. args], Out, Err, Services(launch));

        public int Stoppable(CancellationToken stop, WorkloadLauncher launch, params string[] command) =>
            ExecCommand.Run(["--", .. command], Out, Err, Services(launch), stop);

        public string[] ErrLines => Lines(Err);
        private static string[] Lines(StringWriter w) => w.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);

        public string[] Probe(string code, string names = "", string files = "", params string[] args) =>
            [TestHelperTests.Binary, "probe", Report, code, names, files, .. args];

        public string[] Seen()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Report));
            return [.. doc.RootElement.EnumerateArray().Select(e => e.GetString()!)];
        }

        public void Dispose()
        {
            _http.Dispose();
            Forge.Dispose();
            Box.Dispose();
        }
    }

    [Fact]
    public void ExecPreservesArgvExitAndWorkingDirectory()
    {
        using var rig = new Rig();

        int code = rig.Exec(rig.Probe("7", args: ["a b", "", "{x}", "\"q\" $HOME %PATH%"]));

        Assert.Equal(7, code);
        Assert.Equal("", rig.Out.ToString()); // R15-4: the workload's stdout carries only the workload's output
        Assert.Contains("created", rig.Err.ToString());
        string[] seen = rig.Seen();
        Assert.Equal(["arg=a b", "arg=", "arg={x}", "arg=\"q\" $HOME %PATH%"], seen.Where(s => s.StartsWith("arg=")));
        Assert.Contains("cwd=" + Environment.CurrentDirectory, seen);
    }

    [Fact]
    public void ChildSeesSkillsAndOnlyGrantedSecrets()
    {
        using var rig = new Rig();
        string skill = rig.Box.HomePath(".claude/skills/demo/SKILL.md");
        Environment.SetEnvironmentVariable("FCFG_EXEC_WITHHELD", "stale-inherited");
        Environment.SetEnvironmentVariable("FCFG_EXEC_ORDINARY", "kept");
        try
        {
            Assert.Equal(0, rig.Exec(rig.Probe("0", "FCFG_EXEC_CANARY,FCFG_EXEC_WITHHELD,FCFG_EXEC_ORDINARY", skill)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FCFG_EXEC_WITHHELD", null);
            Environment.SetEnvironmentVariable("FCFG_EXEC_ORDINARY", null);
        }

        string[] seen = rig.Seen();
        Assert.Contains($"file:{skill}=True", seen);
        Assert.Contains("env:FCFG_EXEC_CANARY=synthetic", seen);
        Assert.Contains("unset:FCFG_EXEC_WITHHELD", seen);
        Assert.Contains("env:FCFG_EXEC_ORDINARY=kept", seen);
        Assert.DoesNotContain("synthetic", rig.Out.ToString() + rig.Err.ToString());
    }

    [Fact]
    public void HubDownWarnsAndStartsWithoutRequestedSecrets()
    {
        using var rig = new Rig(hubReply: null);
        Environment.SetEnvironmentVariable("FCFG_EXEC_CANARY", "stale-inherited");
        try
        {
            Assert.Equal(0, rig.Exec(rig.Probe("0", "FCFG_EXEC_CANARY")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FCFG_EXEC_CANARY", null);
        }

        Assert.Contains("unset:FCFG_EXEC_CANARY", rig.Seen());
        string err = rig.Err.ToString();
        Assert.Single(err.Split('\n'), l => l.Contains("starting without requested secrets"));
        Assert.DoesNotContain("FCFG_EXEC_CANARY", err);
        Assert.DoesNotContain("stale-inherited", err + rig.Out);
    }

    [Theory]
    [InlineData("""{"agent":{},"files":[null]}""", ExitCodes.Invalid)]
    [InlineData("""{"agent":{"schema":99}}""", ExitCodes.NeedsUpgrade)]
    [InlineData("""{"agent":{},"merges":[{"file":"~/bad.json","fragment":"plain.json"}]}""", ExitCodes.TargetErrors)]
    public void BadConfigStillStartsTheWorkloadWithOneWarning(string manifest, int expected)
    {
        // R14a: problems show up in status and on the hub, never as a container that won't start.
        using var rig = new Rig(manifest: manifest);
        rig.Box.HomeFile("bad.json", "{user-edited");
        bool launched = false;

        int code = rig.Exec((_, _, _, _) => { launched = true; return 5; }, rig.Probe("0"));

        Assert.True(launched);
        Assert.Equal(5, code);
        Assert.Single(rig.ErrLines, l => l.Contains("starting the command anyway"));
        Assert.Contains($"exit {expected}", Assert.Single(rig.ErrLines, l => l.Contains("starting the command anyway")));
        Assert.Equal("", rig.Out.ToString());
    }

    [Fact]
    public void ColdMissingSnapshotStillStartsTheWorkload()
    {
        using var rig = new Rig();
        rig.Forge.Offline = true;
        bool launched = false;

        Assert.Equal(0, rig.Exec((_, _, _, _) => { launched = true; return 0; }, rig.Probe("0")));
        Assert.True(launched);
        Assert.Contains("exit 6", Assert.Single(rig.ErrLines, l => l.Contains("starting the command anyway")));
    }

    private sealed class Throwing : ICommandRunner
    {
        public CommandResult Run(string program, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken stop = default) =>
            throw new InvalidOperationException("fixture bug");
    }

    private static string HelperEnsure(string check, string timeout = "1h") => $$$"""
        {"agent":{},"hub":"http://hub.test","skills":{"src":"skills","to":{"claude":"~/.claude/skills"}},
         "tools":{"helper":{"candidates":["{{{TestHelperTests.Binary.Replace('\\', '/')}}}"]}},
         "ensures":[{"tool":"helper","check":["{helper}",{{{check}}}],"timeout":"{{{timeout}}}"}]}
        """;

    [Fact]
    public void UnexpectedExceptionStillStartsTheWorkload()
    {
        using var rig = new Rig(manifest: HelperEnsure("\"exit\",\"0\""));
        rig.Commands = new Throwing();
        bool launched = false;

        Assert.Equal(0, rig.Exec((_, _, _, _) => { launched = true; return 0; }, rig.Probe("0")));

        Assert.True(launched);
        Assert.Contains("fixture bug", Assert.Single(rig.ErrLines, l => l.Contains("starting the command anyway")));
    }

    [Fact]
    public async Task StopBeforeHandoffCancelsPreparationAndExits143()
    {
        // R15-2: a stop while an ensure is still running ends exec with 143, kills the ensure's tree, and starts nothing.
        string pids = Path.Combine(Path.GetTempPath(), "fleetcfg-tests", Guid.NewGuid().ToString("N") + ".pids");
        Directory.CreateDirectory(Path.GetDirectoryName(pids)!);
        using var rig = new Rig(manifest: HelperEnsure($"\"spawn-child\",\"{pids.Replace('\\', '/')}\""));
        using var stop = new CancellationTokenSource();
        var ct = TestContext.Current.CancellationToken;
        var tree = new List<Process>();
        var watcher = Task.Run(async () =>
        {
            for (int i = 0; i < 400 && tree.Count == 0; i++)
            {
                await Task.Delay(25, ct);
                if (File.Exists(pids) && File.ReadAllText(pids).Split(' ') is [var parent, var child])
                    tree.AddRange([Process.GetProcessById(int.Parse(parent)), Process.GetProcessById(int.Parse(child))]);
            }
            stop.Cancel();
        }, ct);
        bool launched = false;
        var clock = Stopwatch.StartNew();

        int code = rig.Stoppable(stop.Token, (_, _, _, _) => { launched = true; return 0; }, rig.Probe("0"));
        await watcher.WaitAsync(TimeSpan.FromSeconds(15), ct);

        try
        {
            Assert.Equal(143, code);
            Assert.False(launched);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30));
            Assert.Equal(2, tree.Count);
            Assert.All(tree, p => Assert.True(p.WaitForExit(TimeSpan.FromSeconds(5)), $"pid {p.Id} survived the stop"));
        }
        finally
        {
            foreach (var p in tree) { try { p.Kill(true); } catch (InvalidOperationException) { } p.Dispose(); }
            File.Delete(pids);
        }
    }

    [Fact]
    public void ExecReportsCompletedResultsBeforeHandoff()
    {
        // R15-9: a one-shot container reports this run's results with one status-only post (no names) before handoff.
        using var rig = new Rig();
        int bodiesAtLaunch = 0;

        rig.Exec((_, _, _, _) => { bodiesAtLaunch = rig.Hub.Bodies.Count; return 0; }, rig.Probe("0"));

        Assert.Equal(2, bodiesAtLaunch);
        using var first = JsonDocument.Parse(rig.Hub.Bodies[0]);
        using var report = JsonDocument.Parse(rig.Hub.Bodies[1]);
        Assert.NotEmpty(first.RootElement.GetProperty("names").EnumerateArray());
        Assert.Empty(first.RootElement.GetProperty("results").EnumerateArray());
        Assert.Empty(report.RootElement.GetProperty("names").EnumerateArray());
        Assert.Contains(report.RootElement.GetProperty("results").EnumerateArray(),
            r => r.GetProperty("target").GetString() == "skill" && r.GetProperty("outcome").GetString() == "created");
    }

    [Fact]
    public void SlowStatusReportIsCappedAndIgnored()
    {
        using var rig = new Rig();
        rig.Hub.HangAfterFirst = true;
        bool launched = false;
        var clock = Stopwatch.StartNew();

        Assert.Equal(0, rig.Exec((_, _, _, _) => { launched = true; return 0; }, rig.Probe("0")));

        Assert.True(launched);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15));
        Assert.DoesNotContain(rig.ErrLines, l => l.Contains("starting the command anyway"));
    }

    [Fact]
    public void ExecReleasesLockBeforeWorkload()
    {
        using var rig = new Rig();
        bool free = false;

        rig.Exec((_, _, _, _) =>
        {
            using var held = RunLock.TryAcquire(rig.Box.Host());
            free = held is not null;
            return 0;
        }, rig.Probe("0"));

        Assert.True(free);
    }

    [Theory]
    [InlineData()]
    [InlineData("--")]
    [InlineData("echo", "hi")]
    public void MissingCommandIsUsageError(params string[] args)
    {
        using var rig = new Rig();
        bool launched = false;

        Assert.Equal(ExitCodes.Invalid, rig.Raw((_, _, _, _) => { launched = true; return 0; }, args));

        Assert.False(launched);
        Assert.Contains("exec -- <command>", rig.Err.ToString());
        Assert.Equal(0, rig.Forge.ArchiveRequests);
    }

    [Fact]
    public void MissingProgramExits127()
    {
        using var rig = new Rig();

        Assert.Equal(127, rig.Exec(Path.Combine(rig.Box.Root, "no-such-program")));
    }

    [Fact]
    public void PinMismatchDoesNotRequestReleaseOrReplaceWritableBinary()
    {
        using var rig = new Rig(manifest: """{"agent":{"version":"9.9.9"}}""");
        rig.Forge.Assets["/releases/download/v9.9.9/SHA256SUMS"] = [1];
        bool launched = false;

        Assert.Equal(0, rig.Exec((_, _, _, _) => { launched = true; return 0; }, rig.Probe("0")));

        Assert.True(launched);
        Assert.Equal(0, rig.Forge.AssetRequests);
        Assert.False(Directory.Exists(rig.Box.HomePath(".fleetcfg/bin")));
        var state = StateStore.Load(rig.Box.Host());
        Assert.False(state.TrialPending);
        Assert.Contains("pin mismatch", state.RunNote);
        Assert.Contains("9.9.9", rig.Err.ToString());
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void LinuxExecKeepsThePidRestoresSigpipeAndReportsErrno()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "execvpe is the Linux path");
        using var rig = new Rig(manifest: """{"agent":{}}""");
        string agent = Path.Combine(AppContext.BaseDirectory, "fleetcfg");
        string helperDir = Path.GetDirectoryName(TestHelperTests.Binary)!;
        (int Code, int Pid, string Err) Run(params string[] command)
        {
            var info = new ProcessStartInfo(agent) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string arg in (string[])["exec", "--", .. command]) info.ArgumentList.Add(arg);
            info.Environment["HOME"] = rig.Box.Home;
            info.Environment["FCFG_REPO"] = rig.Forge.Repo.AbsoluteUri;
            info.Environment["PATH"] = helperDir + ":" + Environment.GetEnvironmentVariable("PATH");
            using var p = Process.Start(info)!;
            var stdout = p.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            string err = p.StandardError.ReadToEnd();
            Assert.True(p.WaitForExit(TimeSpan.FromSeconds(60)));
            Assert.Equal("", stdout.Result); // R15-4: fleetcfg's own output went to stderr
            return (p.ExitCode, p.Id, err);
        }

        // PATH search by bare name, argv with spaces and an empty argument, exit status, and the same PID.
        var (code, pid, _) = Run(Path.GetFileName(TestHelperTests.Binary), "probe", rig.Report, "9", "", "", "a b", "");
        Assert.Equal(9, code);
        string[] seen = rig.Seen();
        Assert.Contains($"pid={pid}", seen);
        Assert.Equal(["arg=a b", "arg="], seen.Where(s => s.StartsWith("arg=")));

        // With SIGPIPE still ignored, yes(1) reports EPIPE instead of dying quietly by the signal.
        var (pipeCode, _, pipeErr) = Run("sh", "-c", "yes | head -n 1 >/dev/null");
        Assert.Equal(0, pipeCode);
        Assert.DoesNotContain("Broken pipe", pipeErr);

        Assert.Equal(127, Run("fleetcfg-no-such-program").Code);
        string notExecutable = rig.Box.HomeFile("plain.txt", "data");
        Assert.Equal(126, Run(notExecutable).Code);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task LinuxSigtermDuringPreparationExits143WithoutStartingTheWorkload()
    {
        // R15-2 with a real signal: the ensure is still running when SIGTERM arrives.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "POSIX signals");
        string pids = Path.Combine(Path.GetTempPath(), "fleetcfg-sigterm-" + Guid.NewGuid().ToString("N"));
        using var rig = new Rig(manifest: HelperEnsure($"\"spawn-child\",\"{pids}\""));
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "fleetcfg"))
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in rig.Probe("0")) info.ArgumentList.Add(arg);
        info.ArgumentList.Insert(0, "--");
        info.ArgumentList.Insert(0, "exec");
        info.Environment["HOME"] = rig.Box.Home;
        info.Environment["FCFG_REPO"] = rig.Forge.Repo.AbsoluteUri;
        info.Environment["FCFG_HUB"] = "http://127.0.0.1:9";
        using var agent = Process.Start(info)!;
        var stdout = agent.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = agent.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var tree = new List<Process>();
        try
        {
            for (int i = 0; i < 400 && tree.Count == 0; i++)
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
                if (File.Exists(pids) && File.ReadAllText(pids).Split(' ') is [var parent, var child])
                    tree.AddRange([Process.GetProcessById(int.Parse(parent)), Process.GetProcessById(int.Parse(child))]);
            }
            Assert.Equal(2, tree.Count);
            using (var kill = Process.Start("kill", ["-TERM", agent.Id.ToString()])) kill.WaitForExit();

            Assert.True(agent.WaitForExit(TimeSpan.FromSeconds(15)), "exec ignored SIGTERM");
            Assert.Equal(143, agent.ExitCode);
            Assert.Contains("stopped before the command started", await stderr);
            Assert.Equal("", await stdout);
            Assert.False(File.Exists(rig.Report));
            Assert.All(tree, p => Assert.True(p.WaitForExit(TimeSpan.FromSeconds(5)), $"pid {p.Id} survived the stop"));
        }
        finally
        {
            foreach (var p in tree) { try { p.Kill(true); } catch (InvalidOperationException) { } p.Dispose(); }
            try { agent.Kill(true); } catch (InvalidOperationException) { }
            File.Delete(pids);
        }
    }
}
