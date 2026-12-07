namespace Fleetcfg;

/// <summary>Shared by the appliers for one run. Appliers record ownership in Next.Targets.</summary>
public sealed class ApplyContext(HostContext host, Backups backups, State next, bool dryRun)
{
    public HostContext Host { get; } = host;
    public Backups Backups { get; } = backups;
    public State Next { get; } = next;
    public bool DryRun { get; } = dryRun;

    /// <summary>Records ownership under exactly this id (re-keys a record whose id differed only by case on Windows).</summary>
    public void Own(string id, TargetState state)
    {
        Next.Targets.Remove(id);
        Next.Targets[id] = state;
    }

    /// <summary>Forgets ownership. Call only once the target is really gone, so a failed delete is retried next run.</summary>
    public void Disown(string id) => Next.Targets.Remove(id);

    /// <summary>Backs up an existing, not-yet-owned target and returns the note for the result.</summary>
    public string TakeOver(string path) =>
        DryRun ? "would back up the existing copy first" : "backed up to " + Backups.Save(path);
}
