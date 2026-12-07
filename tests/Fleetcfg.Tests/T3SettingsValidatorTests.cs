using System.Text.Json.Nodes;

namespace Fleetcfg.Tests;

public class T3SettingsValidatorTests
{
    private static List<string> Check(string settingsJson, params string[] owned) =>
        T3SettingsValidator.Validate(JsonMerge.ParseObject(settingsJson, "t3"), owned);

    private const string GoodHttp = """
        { "mcpServers": { "github": { "transport": {
            "type": "http", "url": "https://api.githubcopilot.com/mcp/",
            "headers": [ { "name": "Authorization", "value": "Bearer ${GITHUB_PAT}", "sensitive": false } ] } } } }
        """;

    private const string GoodStdio = """
        { "mcpServers": { "fs": { "enabled": true, "transport": {
            "type": "stdio", "command": "npx", "args": ["-y", "server"],
            "env": [ { "name": "TOKEN", "value": "${env:FS_TOKEN}", "sensitive": false },
                     { "name": "MODE", "value": "${FS_MODE:-ro}", "sensitive": false } ] } } } }
        """;

    [Fact]
    public void Canonical_http_and_stdio_entries_pass()
    {
        Assert.Empty(Check(GoodHttp, "github"));
        Assert.Empty(Check(GoodStdio, "fs"));
    }

    [Fact]
    public void Sensitive_true_is_rejected()
    {
        var errors = Check(GoodHttp.Replace("\"sensitive\": false", "\"sensitive\": true"), "github");
        Assert.Contains(errors, e => e.Contains("headers[0].sensitive"));
    }

    [Fact]
    public void Plain_literal_value_is_allowed()
    {
        Assert.Empty(Check("""
            { "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x",
              "env": [ { "name": "NODE_ENV", "value": "production", "sensitive": false } ] } } } }
            """, "fs"));
    }

    [Fact]
    public void Secret_like_literal_value_is_rejected()
    {
        var errors = Check(GoodHttp.Replace("Bearer ${GITHUB_PAT}", "Bearer ghp_abcdefghijklmnopqrstuvwxyz0123456789"), "github");
        Assert.Contains(errors, e => e.Contains("headers[0].value: looks like a literal secret"));
    }

    [Fact]
    public void Map_shaped_env_is_rejected()
    {
        var errors = Check("""{ "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x", "env": { "A": "${A}" } } } } }""", "fs");
        Assert.Contains(errors, e => e.Contains("map shape"));
    }

    [Fact]
    public void Missing_type_and_duplicate_names_are_rejected()
    {
        Assert.Contains(Check("""{ "mcpServers": { "a": { "transport": { "url": "x" } } } }""", "a"),
            e => e.Contains("transport.type"));

        var dup = """
            { "mcpServers": { "a": { "transport": { "type": "stdio", "command": "x", "env": [
              { "name": "A", "value": "${A}", "sensitive": false }, { "name": "A", "value": "${B}", "sensitive": false } ] } } } }
            """;
        Assert.Contains(Check(dup, "a"), e => e.Contains("duplicate \"A\""));
    }

    [Theory]
    [InlineData("1github")]
    [InlineData("_x")]
    [InlineData("GitHub")]
    [InlineData("t3-code")]
    [InlineData("t3-code-direct")]
    public void Bad_server_names_are_rejected(string name)
    {
        string json = GoodHttp.Replace("\"github\"", $"\"{name}\"");
        Assert.Contains(Check(json, name), e => e.Contains("name must match"));
    }

    [Fact]
    public void Name_longer_than_48_is_rejected()
    {
        string name = new('a', 49);
        Assert.Contains(Check(GoodHttp.Replace("\"github\"", $"\"{name}\""), name), e => e.Contains("48"));
    }

    [Fact]
    public void Entries_fleetcfg_does_not_own_are_ignored_even_if_redacted()
    {
        string json = """
            { "mcpServers": {
                "github": { "transport": { "type": "http", "url": "u", "headers": [] } },
                "users-own": { "transport": { "type": "http", "url": "u",
                  "headers": [ { "name": "X", "value": "", "valueRedacted": true, "sensitive": true } ] } } } }
            """;
        Assert.Empty(Check(json, "github"));
    }

    [Fact]
    public void Oauth_client_secret_must_be_a_reference()
    {
        string json = """{ "mcpServers": { "a": { "transport": { "type": "http", "url": "u", "oauth": { "clientSecret": "plain" } } } } }""";
        Assert.Contains(Check(json, "a"), e => e.Contains("clientSecret"));
    }

    [Theory]
    [InlineData("""[42]""")]
    [InlineData("""["-y", null]""")]
    [InlineData("""[["nested"]]""")]
    public void Every_stdio_arg_must_be_a_string(string args)
    {
        string json = GoodStdio.Replace("""["-y", "server"]""", args);
        Assert.Contains(Check(json, "fs"), e => e.Contains("transport.args"));
    }

    [Theory]
    [InlineData("${CLIENT_SECRET}", true)]
    [InlineData("${env:CLIENT_SECRET}", true)]
    [InlineData("x${CLIENT_SECRET}", false)]
    [InlineData("${A}${B}", false)]
    [InlineData("${CLIENT_SECRET} ", false)]
    public void Client_secret_must_be_exactly_one_reference(string secret, bool valid)
    {
        string json = """
            { "mcpServers": { "gh": { "transport": { "type": "http", "url": "https://x/mcp",
              "oauth": { "clientId": "id", "clientSecret": "SECRET" } } } } }
            """.Replace("SECRET", secret);
        Assert.Equal(valid, !Check(json, "gh").Any(e => e.Contains("clientSecret")));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{}")]
    public void A_client_secret_that_is_present_must_be_a_reference(string value)
    {
        string json = """
            { "mcpServers": { "gh": { "transport": { "type": "http", "url": "https://x/mcp",
              "oauth": { "clientId": "id", "clientSecret": VALUE } } } } }
            """.Replace("VALUE", value);
        Assert.Contains(Check(json, "gh"), e => e.Contains("clientSecret"));
    }
}
