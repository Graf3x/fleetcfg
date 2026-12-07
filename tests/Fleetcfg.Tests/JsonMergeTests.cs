using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg.Tests;

public class JsonMergeTests
{
    private static JsonObject Obj(string json) => JsonMerge.ParseObject(json, "test");

    private static string Text(JsonObject o) => Encoding.UTF8.GetString(JsonMerge.Serialize(o));

    [Fact]
    public void Leaves_are_scalars_and_arrays_and_an_empty_object_declares_nothing()
    {
        var frag = Obj("""{ "a": 1, "b": { "c": [1,2], "d": { "e": null } }, "f": {}, "mcpServers": {} }""");

        var ptrs = JsonMerge.Leaves(frag).Select(l => l.Pointer);

        Assert.Equal(["/a", "/b/c", "/b/d/e"], ptrs);
    }

    [Theory]
    [InlineData("""{ "mcpServers": [] }""")]
    [InlineData("""{ "x": { "mcpServers": "none" } }""")]
    public void A_mcpServers_that_is_not_an_object_is_rejected(string fragment) =>
        Assert.Throws<JsonException>(() => JsonMerge.Leaves(Obj(fragment)));

    [Fact]
    public void Untouched_top_level_members_keep_their_original_bytes()
    {
        const string mine = """{"a" :1,"s":"\u00e9"}""";
        string original = "{\"mine\":" + mine + ",\"m\":1}";
        JsonObject root = Obj(original);
        JsonMerge.Set(root, "/m", JsonValue.Create(2));

        string text = Encoding.UTF8.GetString(JsonMerge.Serialize(root, original, new HashSet<string> { "m" }));

        Assert.Contains("\"mine\": " + mine, text);
        Assert.Contains("\"m\": 2", text);
        Assert.True(JsonNode.DeepEquals(root, Obj(text)));
    }

    [Fact]
    public void Each_mcpServers_entry_is_one_leaf()
    {
        var frag = Obj("""{ "mcpServers": { "github": { "transport": { "type": "http" } }, "fs": { "enabled": true } } }""");

        Assert.Equal(["/mcpServers/github", "/mcpServers/fs"], JsonMerge.Leaves(frag).Select(l => l.Pointer));
    }

    [Fact]
    public void Pointer_escapes_slash_and_tilde()
    {
        var frag = Obj("""{ "a/b": { "c~d": 1 } }""");
        Assert.Equal("/a~1b/c~0d", JsonMerge.Leaves(frag).Single().Pointer);

        var target = new JsonObject();
        JsonMerge.Set(target, "/a~1b/c~0d", JsonValue.Create(1));
        Assert.Equal(1, target["a/b"]!["c~d"]!.GetValue<int>());
    }

    [Fact]
    public void Set_creates_parents_and_keeps_siblings()
    {
        var target = Obj("""{ "permissions": { "deny": ["x"] }, "theme": "dark" }""");

        JsonMerge.Set(target, "/permissions/allow", new JsonArray("Bash(git:*)"));

        Assert.Equal("""{"permissions":{"deny":["x"],"allow":["Bash(git:*)"]},"theme":"dark"}""", target.ToJsonString());
    }

    [Fact]
    public void Set_replaces_a_scalar_that_is_in_the_way()
    {
        var target = Obj("""{ "env": "oops" }""");
        JsonMerge.Set(target, "/env/A", JsonValue.Create("1"));
        Assert.Equal("""{"env":{"A":"1"}}""", target.ToJsonString());
    }

    [Fact]
    public void Arrays_are_replaced_whole()
    {
        var target = Obj("""{ "list": [1, 2, 3] }""");
        JsonMerge.Set(target, "/list", new JsonArray(9));
        Assert.Equal("""{"list":[9]}""", target.ToJsonString());
    }

    [Fact]
    public void Remove_drops_the_leaf_and_parents_it_emptied_but_not_others()
    {
        var target = Obj("""{ "a": { "b": { "c": 1 } }, "keep": { "x": 1, "y": 2 } }""");

        JsonMerge.Remove(target, "/a/b/c");
        JsonMerge.Remove(target, "/keep/x");

        Assert.Equal("""{"keep":{"y":2}}""", target.ToJsonString());
    }

    [Fact]
    public void Remove_of_a_missing_path_is_a_no_op()
    {
        var target = Obj("""{ "a": 1 }""");
        JsonMerge.Remove(target, "/b/c");
        JsonMerge.Remove(target, "/a/deeper");
        Assert.Equal("""{"a":1}""", target.ToJsonString());
    }

    [Theory]
    [InlineData("""{ "a": 1, }""")]
    [InlineData("{ // comment\n \"a\": 1 }")]
    [InlineData("[1]")]
    [InlineData("")]
    public void Targets_must_be_strict_json_objects(string text) =>
        Assert.ThrowsAny<JsonException>(() => JsonMerge.ParseObject(text, "target"));

    [Fact]
    public void Serialize_is_indented_with_trailing_newline_and_readable_unicode()
    {
        string text = Text(Obj("""{ "name": "café <b>", "n": 1 }"""));
        Assert.Equal("{\n  \"name\": \"café <b>\",\n  \"n\": 1\n}\n", text.Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_duplicate_property_is_a_json_error() =>
        Assert.Throws<JsonException>(() => JsonMerge.ParseObject("""{ "a": 1, "a": 2 }""", "f.json"));

    [Theory]
    [InlineData("""{ "": 1 }""")]
    [InlineData("""{ "permissions": { "": "x" } }""")]
    [InlineData("""{ "mcpServers": { "": { "transport": {} } } }""")]
    [InlineData("""{ "rows": [ { "": 1 } ] }""")]
    [InlineData("""{ "rows": [ [ { "a": { "": 1 } } ] ] }""")]
    [InlineData("""{ "mcpServers": { "fs": { "transport": { "": "x" } } } }""")]
    public void An_empty_member_name_is_rejected(string fragment) =>
        Assert.Throws<JsonException>(() => JsonMerge.Leaves(Obj(fragment)));
}
