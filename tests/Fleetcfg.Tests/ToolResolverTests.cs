namespace Fleetcfg.Tests;

public class ToolResolverTests
{
    [Fact]
    public void Braces_expand_to_each_alternative()
    {
        Assert.Equal(["bin/codex", "bin/codex.exe"], ToolResolver.ExpandBraces("bin/codex{,.exe}"));
        Assert.Equal(["a1x", "a1y", "a2x", "a2y"], ToolResolver.ExpandBraces("a{1,2}{x,y}"));
        Assert.Equal(["plain"], ToolResolver.ExpandBraces("plain"));
    }

    [Theory]
    [InlineData("codex-cli 0.174.0", "0.174.0")]
    [InlineData("v1.2", "1.2.0")]
    [InlineData("2.0.31 (Claude Code)", "2.0.31")]
    [InlineData("no digits here", null)]
    public void Versions_are_read_from_free_text(string output, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), ToolResolver.ParseVersion(output));

    [Fact]
    public void Glob_picks_the_highest_version_that_meets_minVersion()
    {
        using var box = new Sandbox();
        string old = box.HomeFile(".t3/tools/codex/0.170.0/bin/codex", "");
        string mid = box.HomeFile(".t3/tools/codex/0.174.0/bin/codex", "");
        string newest = box.HomeFile(".t3/tools/codex/0.180.1/bin/codex", "");
        var probe = new FakeProbe
        {
            Outputs = { [old] = "codex-cli 0.170.0", [mid] = "codex-cli 0.174.0", [newest] = "codex-cli 0.180.1" },
        };
        var specs = new Dictionary<string, ToolSpec>
        {
            ["codex"] = new() { Candidates = ["~/.t3/tools/codex/*/bin/codex{,.exe}", "PATH:codex"], MinVersion = "0.174.0" },
        };

        ToolResolution r = new ToolResolver(box.Host(), specs, probe).Resolve("codex");

        Assert.Equal(newest, r.Path);
        Assert.Equal(new Version(0, 180, 1), r.Version);
    }

    [Fact]
    public void Too_old_everywhere_gives_a_skip_reason_naming_version_and_path()
    {
        using var box = new Sandbox();
        string bin = box.HomeFile("bin/codex", "");
        var probe = new FakeProbe { Outputs = { [bin] = "codex-cli 0.42.0" } };
        var specs = new Dictionary<string, ToolSpec>
        {
            ["codex"] = new() { Candidates = ["PATH:codex"], MinVersion = "0.174.0" },
        };

        ToolResolution r = new ToolResolver(box.Host("linux", "h", box.HomePath("bin")), specs, probe).Resolve("codex");

        Assert.False(r.IsResolved);
        Assert.Equal($"tool too old: 0.42.0 at {bin}", r.SkipReason);
    }

    [Fact]
    public void Earlier_candidate_wins_over_a_later_one()
    {
        using var box = new Sandbox();
        string bundled = box.HomeFile(".t3/tools/codex/1.0.0/bin/codex", "");
        string onPath = box.HomeFile("bin/codex", "");
        var probe = new FakeProbe { Outputs = { [bundled] = "1.0.0", [onPath] = "9.9.9" } };
        var specs = new Dictionary<string, ToolSpec>
        {
            ["codex"] = new() { Candidates = ["~/.t3/tools/codex/*/bin/codex", "PATH:codex"] },
        };

        var r = new ToolResolver(box.Host("linux", "h", box.HomePath("bin")), specs, probe).Resolve("codex");

        Assert.Equal(bundled, r.Path);
    }

    [Fact]
    public void Windows_PATH_lookup_tries_exe_then_cmd()
    {
        using var box = new Sandbox();
        string cmd = box.HomeFile("npm/claude.cmd", "");

        var r = new ToolResolver(box.Host("windows", "h", box.HomePath("npm")), new Dictionary<string, ToolSpec>(), new FakeProbe())
            .Resolve("claude");

        Assert.Equal(cmd, r.Path);
    }

    [Fact]
    public void Missing_tool_is_not_resolved_and_says_not_found()
    {
        using var box = new Sandbox();
        var r = new ToolResolver(box.Host(), new Dictionary<string, ToolSpec>(), new FakeProbe()).Resolve("codex");
        Assert.False(r.IsResolved);
        Assert.Equal("tool not found", r.SkipReason);
    }

    [Fact]
    public void Config_folder_alone_counts_as_present_for_when()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(box.HomePath(".claude"));
        var tools = new ToolResolver(box.Host(), new Dictionary<string, ToolSpec>(), new FakeProbe());

        Assert.True(tools.IsPresent("claude"));
        Assert.False(tools.IsPresent("codex"));
    }

    [Fact]
    public void Presence_for_when_ignores_candidates_and_never_runs_the_tool()
    {
        using var box = new Sandbox();
        string bin = box.HomeFile("opt/codex/codex", "");
        var probe = new FakeProbe { Outputs = { [bin] = "codex-cli 9.9.9" } };
        var specs = new Dictionary<string, ToolSpec> { ["codex"] = new() { Candidates = ["~/opt/codex/codex"] } };
        var tools = new ToolResolver(box.Host(), specs, probe);

        Assert.False(tools.IsPresent("codex"));   // not on PATH and no ~/.codex
        Assert.Empty(probe.Calls);
        Assert.True(tools.Resolve("codex").IsResolved);   // ensures still find it
    }

    [Fact]
    public void Each_binary_is_probed_once_per_resolver()
    {
        using var box = new Sandbox();
        string bin = box.HomeFile("bin/codex", "");
        var probe = new FakeProbe { Outputs = { [bin] = "1.0.0" } };
        var tools = new ToolResolver(box.Host("linux", "h", box.HomePath("bin")), new Dictionary<string, ToolSpec>(), probe);

        tools.Resolve("codex");
        tools.Resolve("codex");
        tools.IsPresent("codex");

        Assert.Single(probe.Calls);
    }

    [Fact]
    public void Bad_minVersion_is_a_manifest_error()
    {
        using var box = new Sandbox();
        var specs = new Dictionary<string, ToolSpec> { ["codex"] = new() { Candidates = ["PATH:codex"], MinVersion = "latest" } };
        Assert.Throws<ManifestException>(() => new ToolResolver(box.Host(), specs, new FakeProbe()).Resolve("codex"));
    }

    [Fact]
    public void Version_probe_gives_the_tool_a_closed_stdin()
    {
        // R15-3: a probe must not read (or wait on) the input that belongs to an exec workload.
        Assert.Equal("helper 1.2.3 stdin=closed", new ProcessToolProbe().VersionOutput(TestHelperTests.Binary)?.Trim());
    }
}
