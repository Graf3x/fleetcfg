namespace Fleetcfg.Tests;

public class SkillDirsTests
{
    [Fact]
    public void Replace_into_empty_place_copies_content_and_adds_marker_but_not_meta()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "# alpha");
        box.RepoFile("skills/alpha/scripts/run.sh", "echo hi");
        box.RepoFile("skills/alpha/fleetcfg.skill.json", "{}");
        string dest = box.HomePath(".claude/skills/alpha");

        SkillDirs.Replace(Path.Combine(box.Repo, "skills", "alpha"), dest);

        Assert.Equal("# alpha", File.ReadAllText(Path.Combine(dest, "SKILL.md")));
        Assert.Equal("echo hi", File.ReadAllText(Path.Combine(dest, "scripts", "run.sh")));
        Assert.True(SkillDirs.IsManaged(dest));
        Assert.False(File.Exists(Path.Combine(dest, "fleetcfg.skill.json")));
        Assert.True(SkillDirs.SameContent(Path.Combine(box.Repo, "skills", "alpha"), dest));
    }

    [Fact]
    public void Replace_over_existing_folder_drops_stray_files_and_leaves_no_temp_folders()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "v2");
        box.HomeFile(".claude/skills/alpha/SKILL.md", "v1");
        box.HomeFile(".claude/skills/alpha/stray.txt", "x");
        string dest = box.HomePath(".claude/skills/alpha");

        SkillDirs.Replace(Path.Combine(box.Repo, "skills", "alpha"), dest);

        Assert.Equal("v2", File.ReadAllText(Path.Combine(dest, "SKILL.md")));
        Assert.False(File.Exists(Path.Combine(dest, "stray.txt")));
        Assert.Equal(["alpha"], Directory.GetDirectories(box.HomePath(".claude/skills")).Select(Path.GetFileName));
    }

    [Fact]
    public void SameContent_notices_changed_added_and_removed_files()
    {
        using var box = new Sandbox();
        string src = Path.GetDirectoryName(box.RepoFile("s/a/SKILL.md", "x"))!;
        string dest = box.HomePath("d/a");
        SkillDirs.Replace(src, dest);
        Assert.True(SkillDirs.SameContent(src, dest));

        File.WriteAllText(Path.Combine(dest, "SKILL.md"), "edited");
        Assert.False(SkillDirs.SameContent(src, dest));

        SkillDirs.Replace(src, dest);
        File.WriteAllText(Path.Combine(dest, "extra.md"), "x");
        Assert.False(SkillDirs.SameContent(src, dest));
    }

    [Fact]
    public void Backups_copy_files_and_move_folders_under_a_timestamped_root()
    {
        using var box = new Sandbox();
        string file = box.HomeFile(".codex/AGENTS.md", "mine");
        box.HomeFile(".claude/skills/x/SKILL.md", "theirs");
        var backups = new Backups(box.Host(), new DateTimeOffset(2026, 12, 6, 14, 30, 5, TimeSpan.Zero));

        string f = backups.Save(file);
        string d = backups.Save(box.HomePath(".claude/skills/x"));

        Assert.Equal(Path.Combine(box.Home, ".fleetcfg", "backups", "20261206-143005", ".codex", "AGENTS.md"), f);
        Assert.Equal("mine", File.ReadAllText(f));
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(d, "SKILL.md")));
    }

    [Fact]
    public void Links_are_neither_copied_nor_followed_when_deleting()
    {
        using var box = new Sandbox();
        string outside = Path.GetDirectoryName(box.RepoFile("outside/keep.md", "keep"))!;
        box.RepoFile("skills/alpha/SKILL.md", "a");
        string dest = box.HomePath(".claude/skills/alpha");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(box.Repo, "skills", "alpha", "linked"), outside);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip("creating symbolic links needs Developer Mode or admin on Windows");
        }

        SkillDirs.Replace(Path.Combine(box.Repo, "skills", "alpha"), dest);
        Assert.False(Path.Exists(Path.Combine(dest, "linked")));

        Directory.CreateSymbolicLink(Path.Combine(dest, "linked"), outside);
        SkillDirs.DeleteTree(dest);

        Assert.False(Directory.Exists(dest));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "keep.md")));
    }
}
