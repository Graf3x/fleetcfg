using System.Text.Json.Nodes;

namespace Fleetcfg.Tests;

public class SecretScanTests
{
    private static JsonObject Obj(string json) => JsonMerge.ParseObject(json, "f");

    [Fact]
    public void References_outside_the_t3_fragment_are_errors()
    {
        var errors = SecretScan.Check(Obj("""{ "env": { "TOKEN": "${GITHUB_PAT}" } }"""), "fragments/claude.json", allowReferences: false);
        Assert.Equal(["fragments/claude.json.env.TOKEN: ${...} references are only allowed in a fragment with \"validate\": \"t3-settings\""], errors);
    }

    [Fact]
    public void References_inside_the_t3_fragment_are_fine()
    {
        Assert.Empty(SecretScan.Check(Obj("""{ "a": ["${X}"] }"""), "t3.json", allowReferences: true));
    }

    [Theory]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("github_pat_11ABCDEFG0123456789_abcdefghijklmnop")]
    [InlineData("sk-ant-api03-abcdefghijklmnopqrstuvwx")]
    [InlineData("xoxb-1234567890-abcdef")]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----")]
    public void Literal_secrets_are_errors_everywhere(string secret)
    {
        var errors = SecretScan.Check(Obj($$"""{ "x": { "y": "{{secret}}" } }"""), "t3.json", allowReferences: true);
        Assert.Contains(errors, e => e.Contains("looks like a literal secret"));
    }

    [Fact]
    public void Ordinary_values_pass()
    {
        Assert.Empty(SecretScan.Check(Obj("""{ "model": "opus", "skills": ["sk-learn"], "n": 3 }"""), "c.json", allowReferences: false));
    }

    [Fact]
    public void Referenced_names_cover_all_reference_forms_sorted_and_distinct()
    {
        var frag = Obj("""{ "a": "Bearer ${GITHUB_PAT}", "b": ["${env:MCBOX_TOKEN}", "${MODE:-ro}", "${GITHUB_PAT}"] }""");
        Assert.Equal(["GITHUB_PAT", "MCBOX_TOKEN", "MODE"], SecretScan.ReferencedNames(frag));
    }
}
