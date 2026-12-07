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
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (reply is null) throw new HttpRequestException("fixture hub is down");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(reply, Encoding.UTF8, "application/json") });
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

        public CliServices Services(WorkloadLauncher? launch = null) =>
            new(_ => Box.Host(), TimeProvider.System, new FakeProbe())
            {
                Repository = Forge.Repo,
                ReleaseBase = Forge.Releases,
                Broker = new HubClient(_http),
                LauncherStart = _ => null,
                Launch = launch ?? Workload.Spawn,
            };

        public int Exec(params string[] command) => Exec(null, command);

        public int Exec(WorkloadLauncher? launch, params string[] command) => Raw(launch, ["--", .. command]);

        public int Raw(WorkloadLauncher? launch, string[] args) => Cli.Run(["exec", .. args], Out, Err, Services(launch));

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
    public void BadConfigDoesNotLaunch(string manifest, int expected)
    {
        using var rig = new Rig(manifest: manifest);
        rig.Box.HomeFile("bad.json", "{user-edited");
        bool launched = false;

        int code = rig.Exec((_, _, _, _) => { launched = true; return 0; }, rig.Probe("0"));

        Assert.Equal(expected, code);
        Assert.False(launched);
        Assert.Contains("not starting", rig.Err.ToString());
    }

    [Fact]
    public void ColdMissingSnapshotDoesNotLaunch()
    {
        using var rig = new Rig();
        rig.Forge.Offline = true;
        bool launched = false;

        Assert.Equal(6, rig.Exec((_, _, _, _) => { launched = true; return 0; }, rig.Probe("0")));
        Assert.False(launched);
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
            _ = stdout.Result;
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
}
