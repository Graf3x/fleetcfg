namespace Fleetcfg.Tests;

public class PathsTests
{
    [Theory]
    [InlineData("~/.claude/settings.json", "~/.claude/settings.json")]
    [InlineData("~//.claude//skills/", "~/.claude/skills")]
    [InlineData(@"~/.codex\AGENTS.md", "~/.codex/AGENTS.md")]
    public void Normalize_gives_one_spelling(string raw, string expected) =>
        Assert.Equal(expected, TildePath.Normalize(raw));

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/x")]
    [InlineData("~/")]
    [InlineData("~/../outside")]
    [InlineData("~/a/./b")]
    [InlineData(".claude/settings.json")]
    [InlineData("~/C:/Windows/x")]
    public void Tilde_paths_outside_home_are_rejected(string raw) =>
        Assert.Throws<ManifestException>(() => TildePath.Relative(raw));

    [Fact]
    public void Expand_joins_home_and_relative_path()
    {
        var host = new HostContext(Path.Combine("x", "home"), "linux", "h", []);
        Assert.Equal(Path.Combine("x", "home", ".claude", "settings.json"), host.Expand("~/.claude/settings.json"));
    }

    [Theory]
    [InlineData("../secrets")]
    [InlineData("/abs")]
    [InlineData("")]
    [InlineData("a/../../b")]
    [InlineData("a/C:/x")]
    public void Repo_paths_must_stay_inside_the_repo(string raw) =>
        Assert.Throws<ManifestException>(() => RepoPath.Resolve("repo", raw));

    [Fact]
    public void Repo_path_resolves_under_repo() =>
        Assert.Equal(Path.Combine("repo", "skills", "a"), RepoPath.Resolve("repo", "skills/a"));
}
