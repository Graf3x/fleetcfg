namespace Fleetcfg.Tests;

public class StateStoreTests
{
    [Fact]
    public void Missing_state_is_empty()
    {
        using var box = new Sandbox();
        State s = StateStore.Load(box.Host());
        Assert.Empty(s.Targets);
        Assert.Null(s.Commit);
    }

    [Fact]
    public void Round_trips_targets_leaves_results_and_pending()
    {
        using var box = new Sandbox();
        var host = box.Host();
        var state = new State
        {
            Commit = "abc123",
            AppliedAt = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero),
            Targets =
            {
                ["merge:~/.claude/settings.json"] = new TargetState { Kind = "merge", Leaves = ["/a", "/b/c"] },
                ["skill:~/.claude/skills/x"] = new TargetState { Kind = "skill" },
            },
            Results = [new TargetResult("skill:~/.claude/skills/x", TargetStatus.Created)],
            Pending = ["t3: restart pending"],
        };

        StateStore.Save(host, state);
        State back = StateStore.Load(host);

        Assert.Equal("abc123", back.Commit);
        Assert.Equal(["/a", "/b/c"], back.Targets["merge:~/.claude/settings.json"].Leaves);
        Assert.Equal("skill", back.Targets["skill:~/.claude/skills/x"].Kind);
        Assert.Equal(TargetStatus.Created, back.Results.Single().Status);
        Assert.Equal(["t3: restart pending"], back.Pending);
        Assert.Contains("\"status\": \"created\"", File.ReadAllText(StateStore.PathFor(host)));
    }

    [Fact]
    public void Corrupt_state_loads_as_empty()
    {
        using var box = new Sandbox();
        box.HomeFile(".fleetcfg/state.json", "{ not json");
        Assert.Empty(StateStore.Load(box.Host()).Targets);
    }

    [Fact]
    public void Clone_is_deep()
    {
        var a = new State { Commit = "x", Targets = { ["file:~/a"] = new TargetState { Kind = "file" } } };

        State b = StateStore.Clone(a);
        b.Targets["file:~/a"].Kind = "changed";
        b.Targets["file:~/b"] = new TargetState { Kind = "file" };

        Assert.Equal("x", b.Commit);
        Assert.Equal("file", a.Targets["file:~/a"].Kind);
        Assert.Single(a.Targets);
    }

    [Fact]
    public void Invalid_records_are_dropped_on_load_and_noted()
    {
        using var box = new Sandbox();
        box.HomeFile(".fleetcfg/state.json", """
            { "targets": {
                "merge:~/ok.json":     { "kind": "merge", "leaves": ["/a"] },
                "merge:~/null.json":   { "kind": "merge", "leaves": ["/a", null] },
                "merge:~/root.json":   { "kind": "merge", "leaves": ["/"] },
                "file:~/kind.json":    { "kind": "merge" },
                "dir:~/x":             { "kind": "dir" },
                "nonsense":            { "kind": "file" },
                "file:~/../escape.md": { "kind": "file" },
                "file:/etc/passwd":    { "kind": "file" } } }
            """);

        State s = StateStore.Load(box.Host());

        Assert.Equal(["merge:~/ok.json"], s.Targets.Keys);
        Assert.Equal(7, s.Dropped.Count);
        Assert.Contains(s.Dropped, d => d.Id == "merge:~/null.json" && d.Status == TargetStatus.Skipped);
    }

    [Fact]
    public void A_record_that_does_not_deserialize_is_dropped_alone()
    {
        using var box = new Sandbox();
        box.HomeFile(".fleetcfg/state.json", """
            { "commit": "abc123", "targets": {
                "file:~/a.md":     { "kind": "file" },
                "merge:~/b.json":  { "kind": "merge", "leaves": [42] },
                "merge:~/c.json":  { "kind": "merge", "leaves": ["/x"] } } }
            """);

        State s = StateStore.Load(box.Host());

        Assert.Equal("abc123", s.Commit);
        Assert.Equal(["file:~/a.md", "merge:~/c.json"], s.Targets.Keys);
        Assert.Contains(s.Dropped, d => d.Id == "merge:~/b.json" && d.Status == TargetStatus.Skipped);
    }
}
