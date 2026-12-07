namespace Fleetcfg.Tests;

public class MergeApplierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private const string Id = "merge:~/.claude/settings.json";

    private static MergeTarget Target(Sandbox box, string fragment, string? validate = null) =>
        new(Id, null, box.HomePath(".claude/settings.json"), JsonMerge.ParseObject(fragment, "frag"), validate);

    private static ApplyContext Ctx(Sandbox box, State? state = null, bool dryRun = false) =>
        new(box.Host(), new Backups(box.Host(), Now), state ?? new State(), dryRun);

    private static string N(string s) => s.Replace("\r\n", "\n");

    [Fact]
    public void Creates_the_file_from_the_fragment_when_missing()
    {
        using var box = new Sandbox();
        var ctx = Ctx(box);

        var r = MergeApplier.Apply(Target(box, """{ "permissions": { "defaultMode": "acceptEdits" } }"""), ctx);

        Assert.Equal(TargetStatus.Created, r.Status);
        Assert.Equal("{\n  \"permissions\": {\n    \"defaultMode\": \"acceptEdits\"\n  }\n}\n", N(box.ReadHome(".claude/settings.json")));
        Assert.Equal(["/permissions/defaultMode"], ctx.Next.Targets[Id].Leaves);
    }

    [Fact]
    public void Merges_into_existing_file_keeping_other_keys_and_backs_up_on_first_takeover()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", "{\n  \"theme\": \"dark\",\n  \"permissions\": { \"deny\": [\"rm\"] }\n}\n");
        var ctx = Ctx(box);

        var r = MergeApplier.Apply(Target(box, """{ "permissions": { "defaultMode": "acceptEdits" } }"""), ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        var doc = JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t");
        Assert.Equal("dark", doc["theme"]!.GetValue<string>());
        Assert.Equal("rm", doc["permissions"]!["deny"]![0]!.GetValue<string>());
        Assert.Equal("acceptEdits", doc["permissions"]!["defaultMode"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(ctx.Backups.Root, ".claude", "settings.json")));
    }

    [Fact]
    public void Second_apply_is_unchanged_and_does_not_touch_the_file()
    {
        using var box = new Sandbox();
        var t = Target(box, """{ "a": 1 }""");
        var first = Ctx(box);
        MergeApplier.Apply(t, first);
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(t.Dest, stamp);

        var r = MergeApplier.Apply(t, Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Unchanged, r.Status);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(t.Dest));
    }

    [Fact]
    public void Key_dropped_from_the_fragment_is_pruned_and_hand_added_key_survives()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", """{ "mine": { "x": 1 } }""");
        var first = Ctx(box);
        MergeApplier.Apply(Target(box, """{ "a": 1, "b": { "c": 2 } }"""), first);

        var r = MergeApplier.Apply(Target(box, """{ "a": 1 }"""), Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("""{"mine":{"x":1},"a":1}""", JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t").ToJsonString());
    }

    [Fact]
    public void Drifted_managed_key_is_restored()
    {
        using var box = new Sandbox();
        var first = Ctx(box);
        MergeApplier.Apply(Target(box, """{ "a": 1 }"""), first);
        box.HomeFile(".claude/settings.json", """{ "a": 2, "z": true }""");

        var r = MergeApplier.Apply(Target(box, """{ "a": 1 }"""), Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("""{"a":1,"z":true}""", JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t").ToJsonString());
    }

    [Fact]
    public void Target_with_comments_is_refused_and_left_byte_identical()
    {
        using var box = new Sandbox();
        string original = "{\n  // mine\n  \"a\": 1\n}\n";
        box.HomeFile(".claude/settings.json", original);

        var r = MergeApplier.Apply(Target(box, """{ "b": 2 }"""), Ctx(box));

        Assert.Equal(TargetStatus.Refused, r.Status);
        Assert.Contains("not strict JSON", r.Message);
        Assert.Equal(original, box.ReadHome(".claude/settings.json"));
    }

    [Fact]
    public void Bad_t3_fragment_is_refused_leaves_file_identical_and_keeps_old_record()
    {
        using var box = new Sandbox();
        string original = """{ "mcpServers": { "theirs": { "enabled": true } } }""";
        box.HomeFile(".claude/settings.json", original);
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/mcpServers/old"] } } };
        var ctx = Ctx(box, state);
        string bad = """
            { "mcpServers": { "github": { "transport": { "type": "http", "url": "u",
              "headers": [ { "name": "Authorization", "value": "${GITHUB_PAT}", "sensitive": true } ] } } } }
            """;

        var r = MergeApplier.Apply(Target(box, bad, "t3-settings"), ctx);

        Assert.Equal(TargetStatus.Refused, r.Status);
        Assert.Contains("sensitive", r.Message);
        Assert.Equal(original, box.ReadHome(".claude/settings.json"));
        Assert.Equal(["/mcpServers/old"], ctx.Next.Targets[Id].Leaves);
    }

    [Fact]
    public void Owned_mcp_server_is_replaced_whole_while_others_stay()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", """
            { "mcpServers": {
                "github": { "transport": { "type": "http", "url": "old", "headers": [ { "name": "X", "value": "${X}", "sensitive": false } ] } },
                "theirs": { "transport": { "type": "http", "url": "keep" } } } }
            """);
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/mcpServers/github"] } } };

        var r = MergeApplier.Apply(Target(box, """{ "mcpServers": { "github": { "transport": { "type": "http", "url": "new" } } } }""", "t3-settings"), Ctx(box, state));

        Assert.Equal(TargetStatus.Updated, r.Status);
        var doc = JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t");
        Assert.Equal("""{"transport":{"type":"http","url":"new"}}""", doc["mcpServers"]!["github"]!.ToJsonString());
        Assert.Equal("keep", doc["mcpServers"]!["theirs"]!["transport"]!["url"]!.GetValue<string>());
    }

    [Fact]
    public void Empty_server_map_prunes_only_the_managed_servers()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", """
            { "mcpServers": {
                "mine": { "transport": { "type": "http", "url": "m" } },
                "theirs": { "transport": { "type": "http", "url": "keep" } } } }
            """);
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/mcpServers/mine"] } } };
        var ctx = Ctx(box, state);

        var r = MergeApplier.Apply(Target(box, """{ "mcpServers": {} }""", "t3-settings"), ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        var doc = JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t");
        Assert.Null(doc["mcpServers"]!["mine"]);
        Assert.Equal("keep", doc["mcpServers"]!["theirs"]!["transport"]!["url"]!.GetValue<string>());
        Assert.Empty(ctx.Next.Targets[Id].Leaves!);
    }

    [Fact]
    public void Hand_written_members_keep_their_bytes_through_update_and_prune()
    {
        using var box = new Sandbox();
        const string statusLine = """{"type":"command",  "command": "st\u00e4tus"}""";
        box.HomeFile(".claude/settings.json", "{\"statusLine\":" + statusLine + ",\"permissions\":{\"defaultMode\":\"x\"},\"old\":1}");
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/permissions/defaultMode", "/old"] } } };

        var r = MergeApplier.Apply(Target(box, """{ "permissions": { "defaultMode": "y" } }"""), Ctx(box, state));

        Assert.Equal(TargetStatus.Updated, r.Status);
        string text = box.ReadHome(".claude/settings.json");
        Assert.Contains("\"statusLine\": " + statusLine, text);
        Assert.DoesNotContain("old", text);
        Assert.Contains("\"defaultMode\": \"y\"", text);
    }

    [Fact]
    public void Remove_prunes_recorded_leaves_and_keeps_the_rest()
    {
        using var box = new Sandbox();
        string dest = box.HomeFile(".claude/settings.json", """{ "a": 1, "mine": 2 }""");
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/a"] } } };
        var ctx = Ctx(box, state);

        var r = MergeApplier.Remove(new Removal(Id, "merge", dest, state.Targets[Id]), ctx);

        Assert.Equal(TargetStatus.Removed, r.Status);
        Assert.Equal(MergeApplier.KeysRemoved, r.Message);
        Assert.Equal("""{"mine":2}""", JsonMerge.ParseObject(File.ReadAllText(dest), "t").ToJsonString());
        Assert.Empty(ctx.Next.Targets);
    }
}
