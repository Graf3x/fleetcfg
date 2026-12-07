namespace Fleetcfg.Tests;

public class PluginEnsuresTests
{
    private const string Sha = "1111111111111111111111111111111111111111";
    private const string Id = "superpowers@superpowers-marketplace";

    // Provisional transcripts: S5 hasn't recorded the exact output of the installed CLI versions yet. Matching is on the
    // full "<plugin>@<market>" id only, so the look-alikes below must never count as installed.
    private const string LookAlikes = """
        [{"id":"superpowers-lab@superpowers-marketplace","version":"0.3.0","scope":"user","enabled":true},
         {"id":"superpowers@claude-plugins-official","version":"5.0.7","scope":"user","enabled":true}]
        """;
    private const string Installed = """
        [{"id":"superpowers@superpowers-marketplace","version":"5.0.7","scope":"user","enabled":true}]
        """;

    /// <summary>The install forms the design names. Tests only: production uses the unverified seam until S5.</summary>
    private sealed class DesignForms : IInstallForms
    {
        public string[] MarketplaceAdd(string source) => ["plugin", "marketplace", "add", source];
        public string[] PluginInstall(string id) => ["plugin", "install", id, "--scope", "user"];
    }

    private sealed class Rig : IDisposable
    {
        public readonly Sandbox Box = new();
        public readonly FakeProbe Probe = new();
        public readonly FakeCommands Commands = new();
        public readonly State State = new();
        public string Claude { get; }
        public bool PluginInstalled;
        public bool MarketKnown;

        public Rig(string fragment = """
            {"enabledPlugins":{"superpowers@superpowers-marketplace":true,"disabled@superpowers-marketplace":false},
             "extraKnownMarketplaces":{"superpowers-marketplace":{"source":{"source":"github","repo":"obra/superpowers-marketplace"}}}}
            """, string manifestExtra = "")
        {
            Claude = Box.HomeFile("bin/claude", "");
            Probe.Outputs[Claude] = "2.0.31 (Claude Code)";
            Box.RepoFile("fragments/claude.json", fragment);
            Box.RepoFile("fleetcfg.jsonc", $$$"""
                {"agent":{"schema":1},"merges":[{"file":"~/.claude/settings.json","fragment":"fragments/claude.json"}]{{{manifestExtra}}}}
                """);
            Commands.Reply = argv => argv[1..] switch
            {
                ["plugin", "list", "--json"] => new(0, PluginInstalled ? Installed : LookAlikes),
                ["plugin", "marketplace", "list"] => new(0, MarketKnown ? "Configured marketplaces:\n  ❯ superpowers-marketplace\n" : "Configured marketplaces:\n  ❯ claude-plugins-official\n"),
                ["plugin", "marketplace", "add", _] => Do(() => MarketKnown = true),
                ["plugin", "install", _, "--scope", "user"] => Do(() => PluginInstalled = MarketKnown),
                _ => new(2, "error: unknown command"),
            };
        }

        private static CommandResult Do(Action act) { act(); return new(0, "ok"); }

        public HostContext Host => Box.Host("linux", "testhost", Path.GetDirectoryName(Claude)!);

        public IReadOnlyList<TargetResult> Run(IInstallForms? forms = null)
        {
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero));
            var plan = new Engine(Host, clock, Probe).Plan(Box.Repo, State);
            return new EnsureRunner(Host, Commands, clock, forms ?? new DesignForms()).Run(plan, State, Sha);
        }

        public string[][] Calls => [.. Commands.Calls.Select(c => c[1..])];

        public void Dispose() => Box.Dispose();
    }

    [Fact]
    public void UncachedPluginAddsMissingSourceThenInstalls()
    {
        using var rig = new Rig();

        var result = Assert.Single(rig.Run());

        Assert.Equal("ensure:claude-plugin:" + Id, result.Id);
        Assert.Equal(TargetStatus.Updated, result.Status);
        Assert.Contains("next session", result.Message);
        Assert.Equal([
            ["plugin", "list", "--json"],
            ["plugin", "marketplace", "list"],
            ["plugin", "marketplace", "add", "obra/superpowers-marketplace"],
            ["plugin", "install", Id, "--scope", "user"],
            ["plugin", "list", "--json"],
        ], rig.Calls);
        Assert.All(rig.Commands.Calls, c => Assert.Equal(rig.Claude, c[0]));
        Assert.Contains("ensure:claude-plugin:" + Id, rig.State.Ensures.Keys);
    }

    [Fact]
    public void KnownSourceDoesNotReAdd()
    {
        using var rig = new Rig { MarketKnown = true };

        Assert.Equal(TargetStatus.Updated, Assert.Single(rig.Run()).Status);

        Assert.DoesNotContain(rig.Calls, c => c is [_, _, "add", ..]);
        Assert.Contains(rig.Calls, c => c is ["plugin", "install", Id, ..]);
    }

    [Fact]
    public void InstalledPluginIsNoOp()
    {
        using var rig = new Rig { PluginInstalled = true, MarketKnown = true };

        Assert.Equal(TargetStatus.Unchanged, Assert.Single(rig.Run()).Status);

        Assert.Equal([["plugin", "list", "--json"]], rig.Calls);
    }

    [Fact]
    public void DisabledOrUnownedPluginIgnored()
    {
        using var rig = new Rig("""{"enabledPlugins":{"mine@market":false}}""");
        rig.Box.HomeFile(".claude/settings.json", """{"enabledPlugins":{"theirs@market":true}}""");

        Assert.Empty(rig.Run());
        Assert.Empty(rig.Commands.Calls);
    }

    [Fact]
    public void UnverifiedInstallFormsAreReportedAsUnsupported()
    {
        // S5 hasn't confirmed that install and marketplace add run without prompts from a task, so nothing is run.
        using var rig = new Rig();

        var result = Assert.Single(rig.Run(UnverifiedInstallForms.Instance));

        Assert.Equal(TargetStatus.Skipped, result.Status);
        Assert.StartsWith("unsupported (unverified)", result.Message);
        Assert.Contains("2.0.31", result.Message);
        Assert.DoesNotContain(rig.Calls, c => c is [_, "install", ..] or [_, _, "add", ..]);
        Assert.Empty(rig.State.Ensures);
    }

    [Theory]
    [InlineData(1, "Error: failed to read plugin cache")]
    [InlineData(0, "not json")]
    public void ListFailureIsDistinctFromEmptyList(int exit, string output)
    {
        using var rig = new Rig();
        rig.Commands.Reply = _ => new(exit, output);

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Failed, result.Status);
        Assert.Single(rig.Commands.Calls);
    }

    [Fact]
    public void MarketplaceWithoutDeclaredSourceFails()
    {
        using var rig = new Rig("""{"enabledPlugins":{"superpowers@superpowers-marketplace":true}}""");

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Failed, result.Status);
        Assert.Contains("extraKnownMarketplaces", result.Message);
        Assert.DoesNotContain(rig.Calls, c => c is [_, "install", ..]);
    }

    private const string CodexEnsure = """
        ,"tools":{"codex":{"candidates":["~/.t3/tools/codex/*/bin/codex{,.exe}","PATH:codex"],"minVersion":"0.174.0"}},
         "ensures":[{"tool":"codex","check":["{codex}","plugin","marketplace","list"],"match":"cursor-plugins",
                     "run":["{codex}","plugin","marketplace","add","cursor/plugins"]}]
        """;

    [Fact]
    public void CodexPrefersBundledBinary()
    {
        using var rig = new Rig("{}", CodexEnsure);
        string bundled = rig.Box.HomeFile(".t3/tools/codex/0.180.0/bin/codex", "");
        string onPath = rig.Box.HomeFile("bin/codex", "");
        rig.Probe.Outputs[bundled] = "codex-cli 0.180.0";
        rig.Probe.Outputs[onPath] = "codex-cli 0.190.0";
        rig.Commands.Reply = _ => new(0, "cursor-plugins\n");

        Assert.Equal(TargetStatus.Unchanged, Assert.Single(rig.Run()).Status);

        Assert.Equal(bundled, Assert.Single(rig.Commands.Calls)[0]);
    }

    [Fact]
    public void UnsupportedCodexIsSkipped()
    {
        using var rig = new Rig("{}", CodexEnsure);
        string bundled = rig.Box.HomeFile(".t3/tools/codex/0.150.0/bin/codex", "");
        rig.Probe.Outputs[bundled] = "codex-cli 0.150.0";

        var results = rig.Run();

        var result = Assert.Single(results);
        Assert.Equal(TargetStatus.Skipped, result.Status);
        Assert.Contains("too old: 0.150.0", result.Message);
        Assert.Empty(rig.Commands.Calls);
        Assert.True(new ApplyReport(false, results, [], []).Ok);
    }

    [Fact]
    public void PluginJsonIgnoresStderr()
    {
        using var rig = new Rig();
        rig.Commands.Reply = _ => new(0, Installed, "Warning: a newer Claude Code is available\n");

        Assert.Equal(TargetStatus.Unchanged, Assert.Single(rig.Run()).Status);
    }

    [Theory]
    [InlineData(""" "vendor/market" """)]
    [InlineData("""{"source":"vendor/market"}""")]
    public void MalformedMarketplaceEntryIsAConfigError(string entry)
    {
        // R15-7: a wrong JSON type in the repo's fragment is a config error below 70, never an internal error.
        using var rig = new Rig("""{"enabledPlugins":{"plug@market":true},"extraKnownMarketplaces":{"market":""" + entry + "}}");

        var result = Assert.Single(rig.Run());

        Assert.Equal(TargetStatus.Failed, result.Status);
        Assert.StartsWith("config error: extraKnownMarketplaces.market", result.Message);
        Assert.Empty(rig.Commands.Calls);
    }
}
