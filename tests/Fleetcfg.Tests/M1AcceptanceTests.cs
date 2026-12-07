namespace Fleetcfg.Tests;

/// <summary>
/// The M1 acceptance test from the design, end to end through the CLI, on a fixture repo and a fake home:
/// a second apply writes nothing; dropping one key and one skill removes only those; a hand-added key stays
/// byte-identical; a bad T3 fragment leaves the file byte-identical.
/// </summary>
public class M1AcceptanceTests : IDisposable
{
    private readonly Sandbox _box = new();
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));

    private const string Manifest = """
        {
          "agent": { "version": "0.1.0", "schema": 1 },
          "hosts": { "testhost": ["command-center"] },
          "files": [
            { "src": "instructions/AGENTS.md", "dest": "~/.codex/AGENTS.md", "when": { "tools": ["codex"] } },
            { "src": "instructions/AGENTS.md", "dest": "~/.claude/rules/fleetcfg-agents.md", "when": { "tools": ["claude"] } }
          ],
          "skills": { "src": "skills", "to": { "agents": "~/.agents/skills", "claude": "~/.claude/skills" } },
          "merges": [
            { "file": "~/.claude/settings.json", "fragment": "fragments/claude-settings.json", "when": { "tools": ["claude"] } },
            { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3-settings.json", "validate": "t3-settings" }
          ]
        }
        """;

    private const string ClaudeFragment = """
        {
          "permissions": { "defaultMode": "acceptEdits", "allow": ["Bash(git status:*)"] },
          "enabledPlugins": { "superpowers@claude-plugins-official": true }
        }
        """;

    private const string T3Fragment = """
        {
          "mcpServers": {
            "github": {
              "enabled": true,
              "transport": {
                "type": "http",
                "url": "https://api.githubcopilot.com/mcp/",
                "headers": [ { "name": "Authorization", "value": "Bearer ${GITHUB_PAT}", "sensitive": false } ]
              }
            }
          }
        }
        """;

    // Written by "the user" before fleetcfg ever ran. Its exact text must survive every apply.
    // Hand-written on purpose in a shape fleetcfg's writer would never produce: compact, odd spacing, an escape.
    private const string HandAddedValue = "{\"type\":\"command\",  \"command\": \"~/bin/st\\u00e4tus.sh\"}";

    public M1AcceptanceTests()
    {
        _box.RepoFile("fleetcfg.jsonc", Manifest);
        _box.RepoFile("instructions/AGENTS.md", "# Shared instructions\n");
        _box.RepoFile("skills/alpha/SKILL.md", "---\nname: alpha\n---\nAlpha.\n");
        _box.RepoFile("skills/beta/SKILL.md", "---\nname: beta\n---\nBeta.\n");
        _box.RepoFile("skills/beta/scripts/run.sh", "echo beta\n");
        _box.RepoFile("skills/SOURCES.md", "vendored skill sources\n");
        _box.RepoFile("fragments/claude-settings.json", ClaudeFragment);
        _box.RepoFile("fragments/t3-settings.json", T3Fragment);

        Directory.CreateDirectory(_box.HomePath(".codex"));
        _box.HomeFile(".claude/settings.json", "{\"statusLine\":" + HandAddedValue + "}\n");
        _box.HomeFile(".t3/userdata/settings.json", """
            {
              "mcpServers": {
                "users-own": { "transport": { "type": "http", "url": "https://example.test/mcp" } }
              }
            }
            """);
    }

    public void Dispose() => _box.Dispose();

    private (int Code, string Out, string Err) Apply()
    {
        var services = new CliServices(_ => _box.Host("linux", "testhost"), _clock, new FakeProbe());
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = Cli.Run(["apply", "--from-dir", _box.Repo, "--home", _box.Home], stdout, stderr, services);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>Path relative to home, to bytes, for every file under home except fleetcfg's own state folder.</summary>
    private Dictionary<string, byte[]> Snapshot() =>
        Directory.EnumerateFiles(_box.Home, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(_box.Home, f).StartsWith(".fleetcfg", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetRelativePath(_box.Home, f).Replace('\\', '/'), File.ReadAllBytes);

    private static void AssertSameTree(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after)
    {
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach ((string rel, byte[] bytes) in before)
            Assert.True(bytes.AsSpan().SequenceEqual(after[rel]), $"{rel} changed");
    }

    private string ClaudeSettings => _box.ReadHome(".claude/settings.json");

    [Fact]
    public void First_apply_converges_the_home()
    {
        var (code, output, err) = Apply();

        Assert.True(code == ExitCodes.Ok, output + err);
        Assert.Equal("# Shared instructions\n", _box.ReadHome(".codex/AGENTS.md"));
        Assert.Equal("# Shared instructions\n", _box.ReadHome(".claude/rules/fleetcfg-agents.md"));
        foreach (string root in new[] { ".agents/skills", ".claude/skills" })
        {
            Assert.True(SkillDirs.IsManaged(_box.HomePath($"{root}/alpha")));
            Assert.Equal("echo beta\n", _box.ReadHome($"{root}/beta/scripts/run.sh"));
        }
        Assert.Contains(HandAddedValue, ClaudeSettings); // byte for byte
        Assert.Contains("\"defaultMode\": \"acceptEdits\"", ClaudeSettings);
        string t3 = _box.ReadHome(".t3/userdata/settings.json");
        Assert.Contains("users-own", t3);
        Assert.Contains("Bearer ${GITHUB_PAT}", t3);
        Assert.Contains("pending    t3: restart pending", output);
        // first takeover of the two pre-existing settings files was backed up
        Assert.Equal(2, Directory.EnumerateFiles(_box.HomePath(".fleetcfg/backups"), "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void Second_apply_writes_nothing()
    {
        Apply();
        var before = Snapshot();
        _clock.Now = _clock.Now.AddMinutes(5);
        // Sentinel times tell "not written" apart from "rewritten with the same bytes".
        // (state.json under ~/.fleetcfg is rewritten on every run by design, so it is left out.)
        var sentinel = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (string rel in before.Keys) File.SetLastWriteTimeUtc(_box.HomePath(rel), sentinel);

        var (code, output, _) = Apply();

        Assert.Equal(ExitCodes.Ok, code);
        AssertSameTree(before, Snapshot());
        Assert.All(before.Keys, rel => Assert.Equal(sentinel, File.GetLastWriteTimeUtc(_box.HomePath(rel))));
        Assert.DoesNotContain("created", output);
        Assert.DoesNotContain("updated", output);
        Assert.Contains("8 targets: 8 unchanged", output);
    }

    [Fact]
    public void Dropping_one_key_and_one_skill_removes_only_those()
    {
        Apply();
        _box.RepoFile("fragments/claude-settings.json", """
            {
              "permissions": { "allow": ["Bash(git status:*)"] },
              "enabledPlugins": { "superpowers@claude-plugins-official": true }
            }
            """);
        SkillDirs.DeleteTree(Path.Combine(_box.Repo, "skills", "beta"));
        var before = Snapshot();

        var (code, output, _) = Apply();

        Assert.Equal(ExitCodes.Ok, code);
        Assert.DoesNotContain("defaultMode", ClaudeSettings);
        Assert.Contains("Bash(git status:*)", ClaudeSettings);
        Assert.Contains(HandAddedValue, ClaudeSettings); // byte for byte
        Assert.False(Directory.Exists(_box.HomePath(".agents/skills/beta")));
        Assert.False(Directory.Exists(_box.HomePath(".claude/skills/beta")));
        Assert.True(Directory.Exists(_box.HomePath(".claude/skills/alpha")));
        Assert.Contains("removed    skill:~/.claude/skills/beta", output);

        // everything except the Claude settings file and the beta folders is byte-identical
        var after = Snapshot();
        foreach ((string rel, byte[] bytes) in before)
        {
            if (rel == ".claude/settings.json" || rel.Contains("/beta/")) continue;
            Assert.True(bytes.AsSpan().SequenceEqual(after[rel]), $"{rel} changed");
        }
    }

    [Fact]
    public void Bad_t3_fragment_leaves_the_t3_file_byte_identical_and_still_applies_the_rest()
    {
        Apply();
        byte[] t3Before = _box.ReadHomeBytes(".t3/userdata/settings.json");
        _box.RepoFile("fragments/t3-settings.json", T3Fragment.Replace("\"sensitive\": false", "\"sensitive\": true"));
        _box.RepoFile("instructions/AGENTS.md", "# Shared instructions v2\n");

        var (code, output, _) = Apply();

        Assert.Equal(ExitCodes.TargetErrors, code);
        Assert.Contains("refused    merge:~/.t3/userdata/settings.json", output);
        Assert.True(t3Before.AsSpan().SequenceEqual(_box.ReadHomeBytes(".t3/userdata/settings.json")));
        Assert.Equal("# Shared instructions v2\n", _box.ReadHome(".codex/AGENTS.md"));
    }
}
