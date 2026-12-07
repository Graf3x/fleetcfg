using System.Diagnostics;

namespace Fleetcfg.Tests;

/// <summary>Records argv and answers from a transcript. Never starts a process.</summary>
internal sealed class FakeCommands : ICommandRunner
{
    public readonly List<string[]> Calls = [];
    public Func<string[], CommandResult> Reply = _ => new(0, "");

    public CommandResult Run(string program, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken stop = default)
    {
        string[] argv = [program, .. args];
        Calls.Add(argv);
        return Reply(argv);
    }
}

public class EnsureRunnerTests
{
    private const string Sha1 = "1111111111111111111111111111111111111111";
    private const string Sha2 = "2222222222222222222222222222222222222222";

    private const string Marketplace = """
        "ensures":[{"tool":"codex","check":["{codex}","plugin","marketplace","list"],"match":"cursor-plugins",
                    "run":["{codex}","plugin","marketplace","add","cursor/plugins"],"timeout":"2m"}]
        """;

    private sealed class Rig : IDisposable
    {
        public readonly Sandbox Box = new();
        public readonly FakeProbe Probe = new();
        public readonly FakeCommands Commands = new();
        public readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero));
        public readonly State State = new();
        public string Codex { get; }

        public Rig(string ensures, string version = "codex-cli 0.180.0", string tools = """{"codex":{"candidates":["PATH:codex"],"minVersion":"0.174.0"}}""")
        {
            Codex = Box.HomeFile("bin/codex", "");
            Probe.Outputs[Codex] = version;
            Box.RepoFile("fleetcfg.jsonc", $$$"""{"agent":{"schema":1},"tools":{{{tools}}},{{{ensures}}}}""");
        }

        public HostContext Host => Box.Host("linux", "testhost", Path.GetDirectoryName(Codex)!);

        public IReadOnlyList<TargetResult> Run(string sha = Sha1, ICommandRunner? commands = null)
        {
            var plan = new Engine(Host, Clock, Probe).Plan(Box.Repo, State);
            return new EnsureRunner(Host, commands ?? Commands, Clock).Run(plan, State, sha);
        }

        public void Dispose() => Box.Dispose();
    }

    [Fact]
    public void CheckHitSkipsInstall()
    {
        using var rig = new Rig(Marketplace);
        rig.Commands.Reply = _ => new(0, "openai-curated\ncursor-plugins  https://github.com/cursor/plugins\n");

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Unchanged, result.Status);
        Assert.StartsWith("ensure:codex:", result.Id);
        Assert.Equal([[rig.Codex, "plugin", "marketplace", "list"]], rig.Commands.Calls);
    }

    [Fact]
    public void MissingMatchRunsOnce()
    {
        using var rig = new Rig(Marketplace);
        bool added = false;
        rig.Commands.Reply = argv =>
        {
            if (argv[^2] == "add") { added = true; return new(0, "added"); }
            return new(0, added ? "cursor-plugins\n" : "openai-curated\n");
        };

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Updated, result.Status);
        Assert.Equal(3, rig.Commands.Calls.Count); // check, run, re-check
        Assert.Single(rig.Commands.Calls, c => c[^2] == "add");
        Assert.Equal(["cursor/plugins"], rig.Commands.Calls[1][^1..]);
    }

    [Fact]
    public void RunThatDoesNotSatisfyTheCheckFails()
    {
        using var rig = new Rig(Marketplace);
        rig.Commands.Reply = argv => new(0, argv[^2] == "add" ? "added" : "openai-curated\n");

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Failed, result.Status);
        Assert.Contains("still", result.Message);
        Assert.Empty(rig.State.Ensures);
    }

    [Theory]
    [InlineData(2, "error: unrecognized subcommand 'plugin'\n\nUsage: codex [OPTIONS] [PROMPT]")]
    [InlineData(1, "error: unknown command 'plugin'")]
    [InlineData(2, "error: unexpected argument 'marketplace' found")]
    public void UsageErrorSkips(int exit, string diagnostic)
    {
        using var rig = new Rig(Marketplace);
        rig.Commands.Reply = _ => new(exit, diagnostic);

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Skipped, result.Status);
        Assert.Contains("0.180.0", result.Message);
        Assert.Contains(rig.Codex, result.Message);
        Assert.Single(rig.Commands.Calls);
    }

    [Theory]
    [InlineData("codex-cli 0.170.0", "too old")]
    [InlineData(null, "not found")]
    public void OldOrMissingCliSkips(string? version, string reason)
    {
        using var rig = new Rig(Marketplace, version ?? "");
        if (version is null) File.Delete(rig.Codex);

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Skipped, result.Status);
        Assert.Contains(reason, result.Message);
        Assert.Empty(rig.Commands.Calls);
        Assert.Empty(rig.State.Ensures);
    }

    [Fact]
    public void CheckOperationalErrorIsReported()
    {
        // The second ensure is independent and still runs after the first fails.
        using var rig = new Rig("""
            "ensures":[
              {"tool":"codex","check":["{codex}","plugin","marketplace","list"],"match":"cursor-plugins","run":["{codex}","x"]},
              {"tool":"codex","check":["{codex}","features","list"],"match":"apps"}]
            """);
        string token = "gh" + "p_" + "abcdefghijklmnopqrstuvwxyz0123456789";
        rig.Commands.Reply = argv => argv[1] == "plugin"
            ? new(3, $"Error: permission denied reading config (token {token})\nsecond line")
            : new(0, "apps\n");

        var results = rig.Run();

        Assert.Equal(TargetStatus.Failed, results[0].Status);
        Assert.Contains("exit 3", results[0].Message);
        Assert.Contains("permission denied", results[0].Message);
        Assert.DoesNotContain(token, results[0].Message);
        Assert.DoesNotContain("second line", results[0].Message);
        Assert.DoesNotContain(rig.Commands.Calls, c => c[1] == "x");
        Assert.Equal(TargetStatus.Unchanged, results[1].Status);
    }

    [Fact]
    public void NonzeroCheckWithoutMatchIsAbsence()
    {
        using var rig = new Rig("""
            "ensures":[{"tool":"codex","check":["{codex}","login","status"],"run":["{codex}","login","--with-api-key"]}]
            """);
        bool ran = false;
        rig.Commands.Reply = argv =>
        {
            if (argv[1] == "login" && argv[2] == "--with-api-key") { ran = true; return new(0, ""); }
            return new(ran ? 0 : 1, "Not logged in");
        };

        Assert.Equal(TargetStatus.Updated, Assert.Single(rig.Run()).Status);
    }

    [Fact]
    public void ArgumentsAreLiteral()
    {
        using var rig = new Rig("""
            "ensures":[{"tool":"codex","check":["{codex}","a b","{codex}","","\"q\" $HOME %PATH% ; rm"]}]
            """);

        rig.Run();

        Assert.Equal([[rig.Codex, "a b", "{codex}", "", "\"q\" $HOME %PATH% ; rm"]], rig.Commands.Calls);
    }

    [Fact]
    public void SameShaDailyCheckUsesClock()
    {
        using var rig = new Rig(Marketplace);
        rig.Commands.Reply = _ => new(0, "cursor-plugins");

        rig.Run();
        Assert.Single(rig.Commands.Calls);

        rig.Clock.Now += TimeSpan.FromHours(23);
        Assert.Equal(TargetStatus.Unchanged, Assert.Single(rig.Run()).Status);
        Assert.Single(rig.Commands.Calls);

        rig.Clock.Now += TimeSpan.FromHours(2);
        rig.Run();
        Assert.Equal(2, rig.Commands.Calls.Count);

        rig.Clock.Now += TimeSpan.FromMinutes(5);
        rig.Run(Sha2);
        Assert.Equal(3, rig.Commands.Calls.Count);
    }

    [Fact]
    public void FailedEnsureRetries()
    {
        using var rig = new Rig(Marketplace);
        rig.Commands.Reply = argv => argv[^2] == "add" ? new(1, "network unreachable") : new(0, "none");

        Assert.Equal(TargetStatus.Failed, Assert.Single(rig.Run()).Status);
        Assert.Empty(rig.State.Ensures);

        rig.Clock.Now += TimeSpan.FromMinutes(15);
        rig.Commands.Reply = _ => new(0, "cursor-plugins");
        Assert.Equal(TargetStatus.Unchanged, Assert.Single(rig.Run()).Status);
        var record = Assert.Single(rig.State.Ensures).Value;
        Assert.Equal(Sha1, record.Sha);
        Assert.Equal(rig.Clock.Now, record.VerifiedAt);
    }

    [Fact]
    public void RemovedEnsureForgetsItsVerification()
    {
        using var rig = new Rig(Marketplace);
        rig.Commands.Reply = _ => new(0, "cursor-plugins");
        rig.Run();
        Assert.Single(rig.State.Ensures);

        rig.Box.RepoFile("fleetcfg.jsonc", """{"agent":{"schema":1}}""");
        Assert.Empty(rig.Run());
        Assert.Empty(rig.State.Ensures);
    }

    [Fact]
    public void UnlaunchableToolIsAnEnsureFailure()
    {
        // R12b: a resolved tool that can't start fails the ensure below 70. The bytes aren't an executable on either OS.
        using var rig = new Rig("""
            "ensures":[{"tool":"broken","check":["{broken}","--list"]}]
            """, tools: """{"broken":{"candidates":["~/bin/broken.exe"]}}""");
        rig.Box.HomeFile("bin/broken.exe", "not a program");

        var result = Assert.Single(rig.Run(commands: BoundedCommands.Instance));

        Assert.Equal(TargetStatus.Failed, result.Status);
        Assert.Contains("could not start broken", result.Message);
    }

    [Fact]
    public async Task HungTreeIsGoneBeforeNextEnsure()
    {
        using var rig = new Rig(Marketplace);
        string pidFile = Path.Combine(rig.Box.Root, "pids.txt");
        string Json(string value) => '"' + value.Replace('\\', '/') + '"';
        rig.Box.RepoFile("fleetcfg.jsonc", $$$"""
            {"agent":{"schema":1},"tools":{"helper":{"candidates":[{{{Json(TestHelperTests.Binary)}}}]}},
             "ensures":[{"tool":"helper","check":["{helper}","spawn-child",{{{Json(pidFile)}}}],"timeout":"2s"},
                        {"tool":"helper","check":["{helper}","exit","0"]}]}
            """);
        var tree = new List<Process>();
        var ct = TestContext.Current.CancellationToken;
        var watcher = Task.Run(async () =>
        {
            // Hold handles while the tree is alive, so the assertion can't be fooled by a reused PID.
            for (int i = 0; i < 200 && tree.Count == 0; i++)
            {
                await Task.Delay(25, ct);
                if (File.Exists(pidFile) && File.ReadAllText(pidFile).Split(' ') is [var parent, var child])
                    tree.AddRange([Process.GetProcessById(int.Parse(parent)), Process.GetProcessById(int.Parse(child))]);
            }
        }, ct);

        var started = Stopwatch.StartNew();
        var results = rig.Run(commands: BoundedCommands.Instance);
        await watcher.WaitAsync(TimeSpan.FromSeconds(10), ct);

        try
        {
            Assert.Equal(2, tree.Count);
            Assert.All(tree, p => Assert.True(p.WaitForExit(TimeSpan.FromSeconds(5)), $"pid {p.Id} survived the timeout"));
            Assert.Equal(TargetStatus.Failed, results[0].Status);
            Assert.Contains("timed out", results[0].Message);
            Assert.Equal(TargetStatus.Unchanged, results[1].Status);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(30));
        }
        finally
        {
            foreach (var p in tree) { try { p.Kill(true); } catch (InvalidOperationException) { } p.Dispose(); }
        }
    }

    [Fact]
    public void StderrDoesNotSatisfyAPresenceCheck()
    {
        // R15-5: a warning that names the wanted item on stderr is not a listing.
        using var rig = new Rig(Marketplace);
        bool added = false;
        rig.Commands.Reply = argv => argv[^2] == "add"
            ? Added(ref added)
            : new(0, added ? "cursor-plugins\n" : "openai-curated\n", "warning: cursor-plugins is unavailable\n");

        Assert.Equal(TargetStatus.Updated, Assert.Single(rig.Run()).Status);
        Assert.Contains(rig.Commands.Calls, c => c[^2] == "add");
    }

    private static CommandResult Added(ref bool added)
    {
        added = true;
        return new(0, "");
    }

    [Fact]
    public void ConditionalTwinsRunTheOneThatApplies()
    {
        // R15-6: the same command declared once per OS. The one for this host must run, not be hidden by its twin.
        using var rig = new Rig("""
            "ensures":[
              {"tool":"codex","check":["{codex}","plugin","marketplace","list"],"match":"cursor-plugins","when":{"os":["windows"]}},
              {"tool":"codex","check":["{codex}","plugin","marketplace","list"],"match":"cursor-plugins","when":{"os":["linux"]}}]
            """);
        rig.Commands.Reply = _ => new(0, "cursor-plugins\n");

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Unchanged, result.Status);
        Assert.Single(rig.Commands.Calls);
    }
}
