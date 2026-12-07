namespace Fleetcfg;

public static class FileApplier
{
    public static TargetResult Apply(FileTarget t, ApplyContext c)
    {
        byte[] want = File.ReadAllBytes(t.Source);
        bool owned = c.Next.Targets.ContainsKey(t.Id);
        bool exists = File.Exists(t.Dest);
        if (exists && File.ReadAllBytes(t.Dest).AsSpan().SequenceEqual(want))
        {
            c.Own(t.Id, new TargetState { Kind = TargetIds.File });
            return new TargetResult(t.Id, TargetStatus.Unchanged);
        }
        string? note = exists && !owned ? c.TakeOver(t.Dest) : null;
        if (!c.DryRun) AtomicFile.Write(t.Dest, want);
        c.Own(t.Id, new TargetState { Kind = TargetIds.File });
        return new TargetResult(t.Id, exists ? TargetStatus.Updated : TargetStatus.Created, note);
    }

    public static TargetResult Remove(Removal r, ApplyContext c)
    {
        bool exists = File.Exists(r.Dest);
        if (exists && !c.DryRun) File.Delete(r.Dest);
        c.Disown(r.Id);
        return new TargetResult(r.Id, TargetStatus.Removed, exists ? null : "already absent");
    }
}
