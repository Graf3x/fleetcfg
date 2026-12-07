namespace Fleetcfg.Tests;

public class ManifestLoaderTests
{
    private const string Minimal = """
        {
          // comments and trailing commas are allowed in the manifest
          "agent": { "version": "0.3.0", "schema": 1, },
          "hub": "https://fleetcfg-hub.int.graf3x.com",
          "hosts": { "navistudio": ["command-center"] },
          "tools": { "codex": { "candidates": ["PATH:codex"], "minVersion": "0.174.0" } },
          "files": [ { "src": "instructions/AGENTS.md", "dest": "~/.codex/AGENTS.md", "when": { "tools": ["codex"] } } ],
          "skills": { "src": "skills", "to": { "claude": "~/.claude/skills" } },
          "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3.json", "validate": "t3-settings" } ],
          "ensures": [ { "tool": "codex", "check": ["{codex}", "plugin", "marketplace", "list"], "match": "x", "run": ["{codex}"], "timeout": "2m" } ],
        }
        """;

    [Fact]
    public void Loads_the_design_example_shape()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", Minimal);

        Manifest m = ManifestLoader.Load(box.Repo);

        Assert.Equal("0.3.0", m.Agent.Version);
        Assert.Equal(["command-center"], m.Hosts["navistudio"]);
        Assert.Equal("0.174.0", m.Tools["codex"].MinVersion);
        Assert.Equal("~/.codex/AGENTS.md", m.Files.Single().Dest);
        Assert.Equal(["codex"], m.Files.Single().When!.Tools!);
        Assert.Equal("~/.claude/skills", m.Skills!.To["claude"]);
        Assert.Equal("t3-settings", m.Merges.Single().Validate);
        Assert.Equal("2m", m.Ensures.Single().Timeout);
    }

    [Fact]
    public void Unknown_key_is_an_error_at_the_supported_schema()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "schema": 1 }, "filez": [] }""");

        var e = Assert.Throws<ManifestException>(() => ManifestLoader.Load(box.Repo));
        Assert.Contains("filez", e.Message);
    }

    [Fact]
    public void Newer_schema_stops_before_the_rest_is_parsed()
    {
        using var box = new Sandbox();
        // "brandNewSection" would be an error at schema 1; the gate must fire first.
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "version": "0.9.0", "schema": 2 }, "brandNewSection": {} }""");

        var e = Assert.Throws<SchemaTooNewException>(() => ManifestLoader.Load(box.Repo));
        Assert.Equal("0.9.0", e.Agent.Version);
        Assert.Equal(2, e.Agent.Schema);
    }

    [Fact]
    public void ReadAgent_works_when_the_rest_is_invalid()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "version": "1.2.3", "futureKey": true }, "files": "not-an-array" }""");

        AgentSection a = ManifestLoader.ReadAgent(box.Repo);

        Assert.Equal("1.2.3", a.Version);
        Assert.Equal(1, a.Schema);
    }

    [Fact]
    public void Unknown_keys_inside_agent_are_tolerated()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "version": "1.0.0", "schema": 1, "channel": "beta" } }""");
        Assert.Equal("1.0.0", ManifestLoader.Load(box.Repo).Agent.Version);
    }

    [Theory]
    [InlineData("""{ "files": [] }""", "agent")]
    [InlineData("""{ "agent": { "schema": "one" } }""", "schema")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/.x.json", "fragment": "f.json", "validate": "bogus" } ] }""", "validate")]
    [InlineData("""{ "agent": {}, "files": [ { "dest": "~/.x" } ] }""", "src")]
    [InlineData("""{ "agent": {}, "skills": { "src": "skills", "to": {} } }""", "skills.to")]
    [InlineData("""{ "agent": {}, "hub": "fleetcfg-hub.int.graf3x.com" }""", "hub")]
    [InlineData("""{ "agent": {}, "files": null }""", "files")]
    [InlineData("""{ "agent": {}, "files": [ null ] }""", "files[0]")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a", "dest": "~/a", "when": { "hosts": [ null ] } } ] }""", "hosts")]
    [InlineData("""{ "agent": {}, "ensures": [ { "tool": "t", "check": [ "", "list" ] } ] }""", "ensures[0].check")]
    [InlineData("""{ "agent": {}, "ensures": [ { "tool": "t", "check": [] } ] }""", "ensures[0].check")]
    [InlineData("""{ "agent": {}, "ensures": [ { "tool": "t", "check": [ "{t}" ], "run": [ " ", "add" ] } ] }""", "ensures[0].run")]
    [InlineData("""{ "agent": {}, "ensures": [ { "tool": "t", "check": [ "{t}" ], "timeout": "1200h" } ] }""", "ensures[0].timeout")]
    [InlineData("""{ "agent": {}, "ensures": [ { "tool": "t", "check": [ "{t}" ], "timeout": "61m" } ] }""", "ensures[0].timeout")]
    [InlineData("""{ "agent": {}, "ensures": [ { "tool": "t", "check": [ "{t}" ], "timeout": "0s" } ] }""", "ensures[0].timeout")]
    [InlineData("""{ "agent": {}, "ensures": [ { "tool": "t", "check": [ "{t}" ], "timeout": "2 min" } ] }""", "ensures[0].timeout")]
    public void Invalid_manifests_say_what_is_wrong(string json, string mentions)
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", json);
        var e = Assert.ThrowsAny<ManifestException>(() => ManifestLoader.Load(box.Repo));
        Assert.Contains(mentions, e.Message);
    }

    [Fact]
    public void Missing_manifest_is_reported()
    {
        using var box = new Sandbox();
        var e = Assert.Throws<ManifestException>(() => ManifestLoader.Load(box.Repo));
        Assert.Contains("fleetcfg.jsonc", e.Message);
    }

    [Theory]
    [InlineData("1h")]
    [InlineData("3600s")]
    [InlineData("60m")]
    public void Ensure_timeouts_up_to_an_hour_are_valid(string timeout)
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", $$"""{ "agent": {}, "ensures": [ { "tool": "t", "check": [ "{t}" ], "timeout": "{{timeout}}" } ] }""");

        Assert.Single(ManifestLoader.Load(box.Repo).Ensures);
    }
}
