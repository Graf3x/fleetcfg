namespace Fleetcfg.Tests;

public class EngineTests
{
    private static Engine MakeEngine(Sandbox box) =>
        new(box.Host(), new FixedClock(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)), new FakeProbe());

    [Fact]
    public void Apply_writes_targets_saves_state_and_records_commit()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");
        box.RepoFile("a.md", "x");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false, commit: "c0ffee");

        Assert.True(report.Ok);
        Assert.Equal(TargetStatus.Created, report.Results.Single().Status);
        State saved = StateStore.Load(box.Host());
        Assert.Equal("c0ffee", saved.Commit);
        Assert.Contains("file:~/a.md", saved.Targets.Keys);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), saved.AppliedAt);
    }

    [Fact]
    public void Dry_run_saves_no_state_and_writes_no_targets()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");
        box.RepoFile("a.md", "x");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: true);

        Assert.True(report.DryRun);
        Assert.Equal(TargetStatus.Created, report.Results.Single().Status);
        Assert.Empty(Directory.GetFileSystemEntries(box.Home));
    }

    [Fact]
    public void Not_applicable_targets_are_skipped_and_keep_their_ownership_record()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md", "when": { "tools": ["codex"] } } ] }""");
        box.RepoFile("a.md", "x");
        StateStore.Save(box.Host(), new State { Targets = { ["file:~/a.md"] = new TargetState { Kind = "file" } } });
        box.HomeFile("a.md", "x");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal(TargetStatus.Skipped, report.Results.Single().Status);
        Assert.Contains("file:~/a.md", StateStore.Load(box.Host()).Targets.Keys);
        Assert.True(File.Exists(box.HomePath("a.md")));
    }

    [Fact]
    public void Changed_t3_settings_adds_restart_pending()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "t3.json", "validate": "t3-settings" } ] }""");
        box.RepoFile("t3.json", """{ "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x" } } } }""");

        ApplyReport first = MakeEngine(box).Apply(box.Repo, dryRun: false);
        ApplyReport second = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal([Engine.T3RestartPending], first.Pending);
        Assert.Empty(second.Pending);
    }

    [Fact]
    public void A_failing_target_does_not_stop_the_others()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """
            { "agent": {}, "files": [ { "src": "a.md", "dest": "~/blocked" }, { "src": "a.md", "dest": "~/ok.md" } ] }
            """);
        box.RepoFile("a.md", "x");
        Directory.CreateDirectory(box.HomePath("blocked")); // a folder where a file should go

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.False(report.Ok);
        Assert.Equal(TargetStatus.Failed, report.Results[0].Status);
        Assert.Equal(TargetStatus.Created, report.Results[1].Status);
    }

    [Fact]
    public void Invalid_commit_throws_before_anything_is_written()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """
            { "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ],
              "merges": [ { "file": "~/c.json", "fragment": "c.json" } ] }
            """);
        box.RepoFile("a.md", "x");
        box.RepoFile("c.json", """{ "token": "ghp_abcdefghijklmnopqrstuvwxyz0123456789" }""");

        Assert.Throws<CommitInvalidException>(() => MakeEngine(box).Apply(box.Repo, dryRun: false));
        Assert.Empty(Directory.GetFileSystemEntries(box.Home));
    }

    [Fact]
    public void Apply_without_a_commit_keeps_the_previous_commit_and_pending_is_recomputed()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {} }""");
        StateStore.Save(box.Host(), new State { Commit = "old", Pending = ["stale note"] });

        MakeEngine(box).Apply(box.Repo, dryRun: false);

        State saved = StateStore.Load(box.Host());
        Assert.Equal("old", saved.Commit);
        Assert.Empty(saved.Pending);
    }

    [Fact]
    public void Switching_a_destination_from_file_to_merge_keeps_the_new_content()
    {
        using var box = new Sandbox();
        box.RepoFile("c.json", """{ "a": 1 }""");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "c.json", "dest": "~/c.json" } ] }""");
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "c.json" } ] }""");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.True(report.Ok);
        Assert.Equal(1, JsonMerge.ParseObject(box.ReadHome("c.json"), "t")["a"]!.GetValue<int>());
        Assert.Equal(["merge:~/c.json"], StateStore.Load(box.Host()).Targets.Keys);
    }

    [Fact]
    public void Removing_a_t3_merge_adds_restart_pending_only_when_the_file_changed()
    {
        using var box = new Sandbox();
        box.RepoFile("t3.json", """{ "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x" } } } }""");
        const string withMerge = """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "t3.json", "validate": "t3-settings" } ] }""";
        box.RepoFile("fleetcfg.jsonc", withMerge);
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {} }""");

        ApplyReport removed = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal([Engine.T3RestartPending], removed.Pending);

        // The same removal after the owner already deleted the server by hand changes nothing, so no restart.
        box.RepoFile("fleetcfg.jsonc", withMerge);
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.HomeFile(".t3/userdata/settings.json", "{}");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {} }""");

        ApplyReport noop = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Empty(noop.Pending);
    }

    [Fact]
    public void On_a_windows_host_a_case_only_rename_keeps_one_record()
    {
        using var box = new Sandbox();
        HostContext windows = box.Host("windows");
        var engine = new Engine(windows, new FixedClock(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)), new FakeProbe());
        box.RepoFile("a.md", "x");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/A.md" } ] }""");
        engine.Apply(box.Repo, dryRun: false);
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");

        ApplyReport report = engine.Apply(box.Repo, dryRun: false);

        Assert.DoesNotContain(report.Results, r => r.Status == TargetStatus.Removed);
        Assert.Equal(["file:~/a.md"], StateStore.Load(windows).Targets.Keys);
    }

    [Fact]
    public void A_refused_replacement_keeps_the_old_file_and_its_owner_and_dry_run_agrees()
    {
        using var box = new Sandbox();
        box.RepoFile("settings.json", """{ "theme": "dark" }""");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "settings.json", "dest": "~/.t3/userdata/settings.json" } ] }""");
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        byte[] before = box.ReadHomeBytes(".t3/userdata/settings.json");
        box.RepoFile("t3.json", """{ "mcpServers": { "Bad Name": { "transport": { "type": "stdio", "command": "x" } } } }""");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "t3.json", "validate": "t3-settings" } ] }""");

        ApplyReport dry = MakeEngine(box).Apply(box.Repo, dryRun: true);
        ApplyReport real = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal(dry.Results.Select(r => (r.Id, r.Status)), real.Results.Select(r => (r.Id, r.Status)));
        Assert.Equal(TargetStatus.Refused, real.Results.Single(r => r.Id.StartsWith("merge:")).Status);
        Assert.DoesNotContain(real.Results, r => r.Status == TargetStatus.Removed);
        Assert.Equal(before, box.ReadHomeBytes(".t3/userdata/settings.json"));
        Assert.Equal(["file:~/.t3/userdata/settings.json"], StateStore.Load(box.Host()).Targets.Keys);
    }

    [Fact]
    public void A_new_owner_of_a_retained_path_is_refused_until_the_old_declaration_is_gone()
    {
        using var box = new Sandbox();
        box.RepoFile("c.json", """{ "whole": true }""");
        box.RepoFile("frag.json", """{ "a": 1 }""");
        box.HomeFile("c.json", """{ "whole": true }""");
        StateStore.Save(box.Host(), new State { Targets = { ["file:~/c.json"] = new TargetState { Kind = "file" } } });
        const string merge = """{ "file": "~/c.json", "fragment": "frag.json" }""";
        box.RepoFile("fleetcfg.jsonc", $$"""{ "agent": {}, "files": [ { "src": "c.json", "dest": "~/c.json", "when": { "tools": ["codex"] } } ], "merges": [ {{merge}} ] }""");

        ApplyReport refused = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal(TargetStatus.Refused, refused.Results.Single(r => r.Id == "merge:~/c.json").Status);
        Assert.Equal("""{ "whole": true }""", box.ReadHome("c.json"));
        Assert.Equal(["file:~/c.json"], StateStore.Load(box.Host()).Targets.Keys);

        box.RepoFile("fleetcfg.jsonc", $$"""{ "agent": {}, "merges": [ {{merge}} ] }""");
        ApplyReport handedOver = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.True(handedOver.Ok);
        Assert.Equal(1, JsonMerge.ParseObject(box.ReadHome("c.json"), "t")["a"]!.GetValue<int>());
        Assert.Equal(["merge:~/c.json"], StateStore.Load(box.Host()).Targets.Keys);
    }

    [Fact]
    public void Per_os_declarations_of_one_path_keep_updating_it()
    {
        using var box = new Sandbox();
        box.RepoFile("win.md", "windows");
        box.RepoFile("linux.md", "v1");
        box.RepoFile("fleetcfg.jsonc", """
            { "agent": {}, "files": [
                { "src": "win.md", "dest": "~/x.md", "when": { "os": ["windows"] } },
                { "src": "linux.md", "dest": "~/x.md", "when": { "os": ["linux"] } } ] }
            """);
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.RepoFile("linux.md", "v2");

        ApplyReport second = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.True(second.Ok);
        Assert.Contains(second.Results, r => r.Id == "file:~/x.md" && r.Status == TargetStatus.Updated);
        Assert.Equal("v2", box.ReadHome("x.md"));
    }

    [Fact]
    public void Only_the_applying_declaration_can_hand_over_and_only_when_it_succeeds()
    {
        using var box = new Sandbox();
        box.RepoFile("settings.json", """{ "theme": "dark" }""");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "settings.json", "dest": "~/.t3/userdata/settings.json" } ] }""");
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        byte[] before = box.ReadHomeBytes(".t3/userdata/settings.json");
        box.RepoFile("bad.json", """{ "mcpServers": { "Bad Name": { "transport": { "type": "stdio", "command": "x" } } } }""");
        box.RepoFile("ok.json", """{ "theme": "light" }""");
        box.RepoFile("fleetcfg.jsonc", """
            { "agent": {}, "merges": [
                { "file": "~/.t3/userdata/settings.json", "fragment": "bad.json", "validate": "t3-settings" },
                { "file": "~/.t3/userdata/settings.json", "fragment": "ok.json", "when": { "tools": ["codex"] } } ] }
            """);

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.DoesNotContain(report.Results, r => r.Status == TargetStatus.Removed);
        Assert.Equal(before, box.ReadHomeBytes(".t3/userdata/settings.json"));
        Assert.Equal(["file:~/.t3/userdata/settings.json"], StateStore.Load(box.Host()).Targets.Keys);
    }

    [Fact]
    public void Any_write_that_changes_t3_settings_adds_restart_pending()
    {
        using var box = new Sandbox();
        box.RepoFile("dark.json", """{ "theme": "dark" }""");
        box.RepoFile("light.json", """{ "theme": "light" }""");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "dark.json", "validate": "t3-settings" } ] }""");
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "light.json", "dest": "~/.t3/userdata/settings.json" } ] }""");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal("""{ "theme": "light" }""", box.ReadHome(".t3/userdata/settings.json"));
        Assert.Equal([Engine.T3RestartPending], report.Pending);
        Assert.Equal([Engine.T3RestartPending], StateStore.Load(box.Host()).Pending);
    }
}
