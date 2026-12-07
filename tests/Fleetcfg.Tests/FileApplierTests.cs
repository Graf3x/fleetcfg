namespace Fleetcfg.Tests;

public class FileApplierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    private static (FileTarget Target, ApplyContext Ctx) Setup(Sandbox box, string content, State? state = null, bool dryRun = false)
    {
        string src = box.RepoFile("instructions/AGENTS.md", content);
        var t = new FileTarget("file:~/.codex/AGENTS.md", null, src, box.HomePath(".codex/AGENTS.md"));
        var ctx = new ApplyContext(box.Host(), new Backups(box.Host(), Now), state ?? new State(), dryRun);
        return (t, ctx);
    }

    [Fact]
    public void Creates_a_missing_file_and_records_ownership()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "shared rules");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Created, r.Status);
        Assert.Equal("shared rules", box.ReadHome(".codex/AGENTS.md"));
        Assert.Equal("file", ctx.Next.Targets[t.Id].Kind);
    }

    [Fact]
    public void Identical_file_is_unchanged_and_not_rewritten()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "same");
        box.HomeFile(".codex/AGENTS.md", "same");
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(t.Dest, stamp);

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Unchanged, r.Status);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(t.Dest));
        Assert.False(Directory.Exists(ctx.Backups.Root));
    }

    [Fact]
    public void First_takeover_of_a_different_file_backs_it_up_then_replaces_it()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "from repo");
        box.HomeFile(".codex/AGENTS.md", "user's own notes");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("from repo", box.ReadHome(".codex/AGENTS.md"));
        string backup = Path.Combine(ctx.Backups.Root, ".codex", "AGENTS.md");
        Assert.Equal("user's own notes", File.ReadAllText(backup));
        Assert.Contains(backup, r.Message);
    }

    [Fact]
    public void Drift_on_an_owned_file_is_repaired_without_a_backup()
    {
        using var box = new Sandbox();
        var state = new State { Targets = { ["file:~/.codex/AGENTS.md"] = new TargetState { Kind = "file" } } };
        var (t, ctx) = Setup(box, "from repo", state);
        box.HomeFile(".codex/AGENTS.md", "hand edit");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Null(r.Message);
        Assert.False(Directory.Exists(ctx.Backups.Root));
    }

    [Fact]
    public void Dry_run_reports_but_writes_nothing()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "from repo", dryRun: true);
        box.HomeFile(".codex/AGENTS.md", "mine");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("mine", box.ReadHome(".codex/AGENTS.md"));
        Assert.False(Directory.Exists(ctx.Backups.Root));
    }

    [Fact]
    public void Remove_deletes_the_file_and_the_record()
    {
        using var box = new Sandbox();
        string dest = box.HomeFile("old.md", "x");
        var state = new State { Targets = { ["file:~/old.md"] = new TargetState { Kind = "file" } } };
        var ctx = new ApplyContext(box.Host(), new Backups(box.Host(), Now), state, dryRun: false);

        TargetResult r = FileApplier.Remove(new Removal("file:~/old.md", "file", dest, state.Targets["file:~/old.md"]), ctx);

        Assert.Equal(TargetStatus.Removed, r.Status);
        Assert.False(File.Exists(dest));
        Assert.Empty(ctx.Next.Targets);
    }
}
