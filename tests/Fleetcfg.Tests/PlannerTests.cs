namespace Fleetcfg.Tests;

public class PlannerTests
{
    private static Plan PlanFor(Sandbox box, string manifest, State? previous = null, HostContext? host = null)
    {
        box.RepoFile("fleetcfg.jsonc", manifest);
        HostContext h = host ?? box.Host();
        Manifest m = ManifestLoader.Load(box.Repo);
        return Planner.Build(box.Repo, m, h, previous ?? new State(), new ToolResolver(h, m.Tools, new FakeProbe()));
    }

    [Fact]
    public void Files_merges_and_skills_become_targets_with_home_ids()
    {
        using var box = new Sandbox();
        box.RepoFile("instructions/AGENTS.md", "x");
        box.RepoFile("fragments/claude.json", """{ "a": 1 }""");
        box.RepoFile("skills/alpha/SKILL.md", "a");
        box.RepoFile("skills/SOURCES.md", "not a skill: files at the top of skills/ are ignored");

        Plan p = PlanFor(box, """
            { "agent": {},
              "files": [ { "src": "instructions/AGENTS.md", "dest": "~/.codex/AGENTS.md" } ],
              "merges": [ { "file": "~/.claude/settings.json", "fragment": "fragments/claude.json" } ],
              "skills": { "src": "skills", "to": { "agents": "~/.agents/skills", "claude": "~/.claude/skills/" } } }
            """);

        Assert.Equal(
            ["file:~/.codex/AGENTS.md", "merge:~/.claude/settings.json", "skill:~/.agents/skills/alpha", "skill:~/.claude/skills/alpha"],
            p.Targets.Select(t => t.Id));
        Assert.All(p.Targets, t => Assert.True(t.Applies));
        Assert.Equal(box.HomePath(".codex/AGENTS.md"), ((FileTarget)p.Targets[0]).Dest);
    }

    [Fact]
    public void When_false_keeps_the_target_but_marks_it_not_applicable()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        Plan p = PlanFor(box, """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md", "when": { "os": ["windows"] } } ] }""");
        Assert.Equal("when.os: this host is linux", p.Targets.Single().NotApplicable);
    }

    [Fact]
    public void Skill_meta_limits_destinations_and_roles()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/only-claude/SKILL.md", "x");
        box.RepoFile("skills/only-claude/fleetcfg.skill.json", """{ "to": ["claude"] }""");
        box.RepoFile("skills/workers/SKILL.md", "x");
        box.RepoFile("skills/workers/fleetcfg.skill.json", """{ "roles": ["worker"] }""");

        Plan p = PlanFor(box, """{ "agent": {}, "skills": { "src": "skills", "to": { "agents": "~/.agents/skills", "claude": "~/.claude/skills" } } }""");

        Assert.Equal(["skill:~/.claude/skills/only-claude"], p.Targets.Select(t => t.Id));
    }

    [Fact]
    public void Owned_targets_no_longer_declared_become_removals()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        var previous = new State
        {
            Targets =
            {
                ["file:~/a.md"] = new TargetState { Kind = "file" },
                ["file:~/gone.md"] = new TargetState { Kind = "file" },
                ["skill:~/.claude/skills/old"] = new TargetState { Kind = "skill" },
            },
        };

        Plan p = PlanFor(box, """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md", "when": { "os": ["windows"] } } ] }""", previous);

        Assert.Equal(["file:~/gone.md", "skill:~/.claude/skills/old"], p.Removals.Select(r => r.Id));
        Assert.Equal(box.HomePath(".claude/skills/old"), p.Removals[1].Dest);
    }

    [Fact]
    public void Secret_names_come_only_from_an_applicable_t3_fragment()
    {
        using var box = new Sandbox();
        box.RepoFile("fragments/t3.json", """
            { "mcpServers": { "github": { "transport": { "type": "http", "url": "u",
              "headers": [ { "name": "Authorization", "value": "Bearer ${GITHUB_PAT}", "sensitive": false } ] } } } }
            """);
        Plan p = PlanFor(box, """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3.json", "validate": "t3-settings" } ] }""");
        Assert.Equal(["GITHUB_PAT"], p.SecretNames);
    }

    [Theory]
    [InlineData("""{ "agent": {}, "files": [ { "src": "missing.md", "dest": "~/x.md" } ] }""", "does not exist")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/.claude/CLAUDE.md" } ] }""", "never a target")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "/etc/x" } ] }""", "must start with ~/")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "../a.md", "dest": "~/x" } ] }""", "must not contain")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/x" }, { "src": "a.md", "dest": "~/x" } ] }""", "already a target")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/c.json" } ], "merges": [ { "file": "~/c.json", "fragment": "ok.json" } ] }""", "already a target")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "list.json", "validate": "t3-settings" } ] }""", "must be an object")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "bad.json" } ] }""", "bad.json")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "ref.json" } ] }""", "only allowed")]
    [InlineData("""{ "agent": {}, "skills": { "src": "nope", "to": { "c": "~/s" } } }""", "not a folder")]
    public void Invalid_commits_list_every_error_and_write_nothing(string manifest, string mentions)
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        box.RepoFile("bad.json", "{ nope");
        box.RepoFile("ref.json", """{ "env": { "X": "${X}" } }""");
        box.RepoFile("ok.json", """{ "a": 1 }""");
        box.RepoFile("list.json", """{ "mcpServers": [] }""");

        var e = Assert.Throws<CommitInvalidException>(() => PlanFor(box, manifest));

        Assert.Contains(e.Errors, err => err.Contains(mentions));
        Assert.Empty(Directory.GetFileSystemEntries(box.Home));
    }

    [Fact]
    public void Case_only_rename_is_a_removal_on_linux_and_the_same_target_on_windows()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        const string manifest = """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""";
        var previous = new State { Targets = { ["file:~/A.md"] = new TargetState { Kind = "file" } } };

        Plan linux = PlanFor(box, manifest, previous, box.Host("linux"));
        Plan windows = PlanFor(box, manifest, previous, box.Host("windows"));

        Assert.Equal(["file:~/A.md"], linux.Removals.Select(r => r.Id));
        Assert.Empty(windows.Removals);
    }

    [Fact]
    public void Same_dest_twice_is_fine_when_only_one_applies()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        Plan p = PlanFor(box, """
            { "agent": {}, "files": [
              { "src": "a.md", "dest": "~/x", "when": { "os": ["linux"] } },
              { "src": "a.md", "dest": "~/x", "when": { "os": ["windows"] } } ] }
            """);
        Assert.Single(p.Targets, t => t.Applies);
    }

    [Fact]
    public void Skill_meta_naming_an_unknown_destination_is_an_error()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/a/SKILL.md", "x");
        box.RepoFile("skills/a/fleetcfg.skill.json", """{ "to": ["cursor"] }""");
        var e = Assert.Throws<CommitInvalidException>(() =>
            PlanFor(box, """{ "agent": {}, "skills": { "src": "skills", "to": { "claude": "~/.claude/skills" } } }"""));
        Assert.Contains(e.Errors, err => err.Contains("\"cursor\""));
    }

    [Fact]
    public void A_file_inside_a_skill_folder_is_an_error()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        box.RepoFile("skills/alpha/SKILL.md", "a");

        var e = Assert.Throws<CommitInvalidException>(() => PlanFor(box, """
            { "agent": {}, "files": [ { "src": "a.md", "dest": "~/.claude/skills/alpha/extra.md" } ],
              "skills": { "src": "skills", "to": { "claude": "~/.claude/skills" } } }
            """));

        Assert.Contains(e.Errors, err => err.Contains("overlaps ~/.claude/skills/alpha/extra.md"));
    }

    [Fact]
    public void A_target_overlapping_a_retained_record_is_refused()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        box.RepoFile("skills/alpha/SKILL.md", "a");
        var previous = new State { Targets = { ["file:~/.claude/skills/alpha/extra.md"] = new TargetState { Kind = "file" } } };

        Plan p = PlanFor(box, """
            { "agent": {}, "files": [ { "src": "a.md", "dest": "~/.claude/skills/alpha/extra.md", "when": { "tools": ["codex"] } } ],
              "skills": { "src": "skills", "to": { "claude": "~/.claude/skills" } } }
            """, previous);

        TargetPlan skill = p.Targets.Single(t => t.Id == "skill:~/.claude/skills/alpha");
        Assert.Contains("file:~/.claude/skills/alpha/extra.md", skill.Refusal);
        Assert.Empty(p.Removals);
    }
}
