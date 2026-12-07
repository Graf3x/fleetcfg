namespace Fleetcfg;

public static class SkillApplier
{
    public static TargetResult Apply(SkillTarget t, ApplyContext c)
    {
        bool exists = Directory.Exists(t.Dest);
        bool managed = exists && SkillDirs.IsManaged(t.Dest);
        if (managed && SkillDirs.SameContent(t.Source, t.Dest))
        {
            c.Own(t.Id, new TargetState { Kind = TargetIds.Skill });
            return new TargetResult(t.Id, TargetStatus.Unchanged);
        }
        // A takeover moves the old folder into the backup only once the new one is staged (SkillDirs.Replace).
        bool takeover = exists && !managed;
        string? backup = takeover && !c.DryRun ? c.Backups.PathFor(t.Dest) : null;
        string? note = !takeover ? null : backup is null ? "would back up the existing copy first" : "backed up to " + backup;
        if (!c.DryRun) SkillDirs.Replace(t.Source, t.Dest, backup);
        c.Own(t.Id, new TargetState { Kind = TargetIds.Skill });
        return new TargetResult(t.Id, exists ? TargetStatus.Updated : TargetStatus.Created, note);
    }

    public static TargetResult Remove(Removal r, ApplyContext c)
    {
        if (!Directory.Exists(r.Dest))
        {
            c.Disown(r.Id);
            return new TargetResult(r.Id, TargetStatus.Removed, "already absent");
        }
        if (!SkillDirs.IsManaged(r.Dest))
        {
            c.Disown(r.Id); // not ours any more: someone replaced it with their own folder
            return new TargetResult(r.Id, TargetStatus.Skipped, $"not deleted: no {SkillDirs.Marker} marker in the folder");
        }
        if (!c.DryRun) SkillDirs.DeleteTree(r.Dest); // throws on failure: the record stays and the next run retries
        c.Disown(r.Id);
        return new TargetResult(r.Id, TargetStatus.Removed);
    }
}
