namespace Fleetcfg.Tests;

public class SkillApplierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    private static SkillTarget Target(Sandbox box, string name = "alpha") =>
        new($"skill:~/.claude/skills/{name}", null, name, Path.Combine(box.Repo, "skills", name), box.HomePath($".claude/skills/{name}"));

    private static ApplyContext Ctx(Sandbox box, State? state = null) =>
        new(box.Host(), new Backups(box.Host(), Now), state ?? new State(), dryRun: false);

    [Fact]
    public void Creates_then_reports_unchanged()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "a");
        var first = Ctx(box);

        Assert.Equal(TargetStatus.Created, SkillApplier.Apply(Target(box), first).Status);
        Assert.Equal(TargetStatus.Unchanged, SkillApplier.Apply(Target(box), Ctx(box, first.Next)).Status);
        Assert.True(SkillDirs.IsManaged(Target(box).Dest));
    }

    [Fact]
    public void Unmarked_existing_folder_is_backed_up_then_taken_over()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "repo");
        box.HomeFile(".claude/skills/alpha/SKILL.md", "hand installed");
        var ctx = Ctx(box);

        var r = SkillApplier.Apply(Target(box), ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("repo", box.ReadHome(".claude/skills/alpha/SKILL.md"));
        Assert.Equal("hand installed", File.ReadAllText(Path.Combine(ctx.Backups.Root, ".claude", "skills", "alpha", "SKILL.md")));
    }

    [Fact]
    public void Edited_managed_skill_is_restored()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "repo");
        var first = Ctx(box);
        SkillApplier.Apply(Target(box), first);
        box.HomeFile(".claude/skills/alpha/SKILL.md", "edited");

        var r = SkillApplier.Apply(Target(box), Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Null(r.Message);
        Assert.Equal("repo", box.ReadHome(".claude/skills/alpha/SKILL.md"));
    }

    [Fact]
    public void Remove_deletes_only_marked_folders()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "a");
        var ctx = Ctx(box);
        SkillApplier.Apply(Target(box), ctx);
        box.HomeFile(".claude/skills/handmade/SKILL.md", "mine");

        var removed = SkillApplier.Remove(new Removal("skill:~/.claude/skills/alpha", "skill", Target(box).Dest, new TargetState { Kind = "skill" }), ctx);
        var kept = SkillApplier.Remove(new Removal("skill:~/.claude/skills/handmade", "skill", box.HomePath(".claude/skills/handmade"), new TargetState { Kind = "skill" }), ctx);

        Assert.Equal(TargetStatus.Removed, removed.Status);
        Assert.False(Directory.Exists(Target(box).Dest));
        Assert.Equal(TargetStatus.Skipped, kept.Status);
        Assert.Equal("mine", box.ReadHome(".claude/skills/handmade/SKILL.md"));
    }

    [Fact]
    public void A_failed_delete_keeps_the_ownership_record()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "needs Windows file locking to make the delete fail");
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "a");
        var ctx = Ctx(box);
        SkillApplier.Apply(Target(box), ctx);
        var removal = new Removal("skill:~/.claude/skills/alpha", "skill", Target(box).Dest, new TargetState { Kind = "skill" });

        using (new FileStream(Path.Combine(Target(box).Dest, "SKILL.md"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => SkillApplier.Remove(removal, ctx));

        Assert.Contains("skill:~/.claude/skills/alpha", ctx.Next.Targets.Keys);

        // Fault cleared: the retry deletes the folder and only then drops the record.
        Assert.Equal(TargetStatus.Removed, SkillApplier.Remove(removal, ctx).Status);
        Assert.False(Directory.Exists(Target(box).Dest));
        Assert.DoesNotContain("skill:~/.claude/skills/alpha", ctx.Next.Targets.Keys);
    }

    [Fact]
    public void Takeover_moves_the_old_folder_into_the_backup_with_links_and_empty_folders()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "repo");
        string outside = Path.GetDirectoryName(box.HomeFile("elsewhere/keep.md", "keep"))!;
        box.HomeFile(".claude/skills/alpha/SKILL.md", "hand installed");
        Directory.CreateDirectory(box.HomePath(".claude/skills/alpha/empty"));
        try
        {
            Directory.CreateSymbolicLink(box.HomePath(".claude/skills/alpha/linked"), outside);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip("creating symbolic links needs Developer Mode or admin on Windows");
        }
        var ctx = Ctx(box);

        SkillApplier.Apply(Target(box), ctx);

        string backup = Path.Combine(ctx.Backups.Root, ".claude", "skills", "alpha");
        Assert.Equal("hand installed", File.ReadAllText(Path.Combine(backup, "SKILL.md")));
        Assert.True(Directory.Exists(Path.Combine(backup, "empty")));
        Assert.NotNull(new DirectoryInfo(Path.Combine(backup, "linked")).LinkTarget);
        Assert.Equal("repo", box.ReadHome(".claude/skills/alpha/SKILL.md"));
        Assert.False(Path.Exists(box.HomePath(".claude/skills/alpha/empty")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "keep.md")));
    }

    [Fact]
    public void A_takeover_that_cannot_stage_the_new_skill_leaves_the_old_folder_live()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "needs Windows file locking to make staging fail");
        using var box = new Sandbox();
        string source = box.RepoFile("skills/alpha/SKILL.md", "repo");
        box.HomeFile(".claude/skills/alpha/SKILL.md", "hand installed");
        var ctx = Ctx(box);

        using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => SkillApplier.Apply(Target(box), ctx));

        Assert.Equal("hand installed", box.ReadHome(".claude/skills/alpha/SKILL.md"));
        Assert.Equal(TargetStatus.Updated, SkillApplier.Apply(Target(box), Ctx(box)).Status);
        Assert.Equal("repo", box.ReadHome(".claude/skills/alpha/SKILL.md"));
    }
}
