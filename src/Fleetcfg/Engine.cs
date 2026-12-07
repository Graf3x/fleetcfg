namespace Fleetcfg;

public sealed record ApplyReport(
    bool DryRun,
    IReadOnlyList<TargetResult> Results,
    IReadOnlyList<string> Pending,
    IReadOnlyList<string> SecretNames)
{
    /// <summary>False if any target was refused or failed.</summary>
    public bool Ok => Results.All(r => r.Status is not (TargetStatus.Refused or TargetStatus.Failed));
}

/// <summary>
/// The M1 engine: manifest + repo snapshot + home folder in, files out. No network, no lock.
/// The caller (M2 "run") holds ~/.fleetcfg/run.lock around Apply.
/// </summary>
public sealed class Engine(HostContext host, TimeProvider clock, IToolProbe probe)
{
    public const string T3RestartPending = "t3: restart pending";

    public HostContext Host => host;

    /// <summary>Loads and validates the manifest, then plans. Throws ManifestException (incl. SchemaTooNew, CommitInvalid). Writes nothing.</summary>
    public Plan Plan(string repoDir, State previous)
    {
        Manifest m = ManifestLoader.Load(repoDir);
        var tools = new ToolResolver(host, m.Tools, probe);
        return Planner.Build(repoDir, m, host, previous, tools);
    }

    /// <summary>Load state, plan, apply, and save state unless dryRun. commit is recorded in state.json (M2 passes the SHA).</summary>
    public ApplyReport Apply(string repoDir, bool dryRun, string? commit = null)
    {
        State previous = StateStore.Load(host);
        Plan plan = Plan(repoDir, previous);
        return Apply(plan, previous, dryRun, commit);
    }

    public ApplyReport Apply(Plan plan, State previous, bool dryRun, string? commit = null)
    {
        DateTimeOffset now = clock.GetUtcNow();
        // Start from a copy of the previous state so fields owned by M2-M5 survive this run untouched.
        State next = StateStore.ForHost(StateStore.Clone(previous), host);
        next.Commit = commit ?? previous.Commit;
        next.AppliedAt = now;
        var ctx = new ApplyContext(host, new Backups(host, now), next, dryRun);
        var results = new List<TargetResult>(previous.Dropped);
        var pending = new List<string>();

        // A removed file or merge whose destination a new file or merge target takes over is a handover: the old record
        // is released only once the new target has been written, so a refused replacement deletes nothing.
        // Keyed by the declaration itself: two declarations can share an id, and only the one that applies hands over.
        var handovers = new Dictionary<TargetPlan, Removal>(ReferenceEqualityComparer.Instance);
        foreach (Removal rm in plan.Removals)
        {
            TargetPlan? heir = rm.Kind is TargetIds.File or TargetIds.Merge
                ? plan.Targets.FirstOrDefault(t => t.Applies && DestOf(t) is { } d && host.PathComparer.Equals(d, rm.Dest))
                : null;
            if (heir is not null) handovers[heir] = rm;
        }

        // Other removals first: a skill folder that is gone lets go before anything else is written.
        foreach (Removal rm in plan.Removals.Where(rm => !handovers.ContainsValue(rm)))
        {
            TargetResult r = Guard(rm.Id, () => rm.Kind switch
            {
                TargetIds.File => FileApplier.Remove(rm, ctx),
                TargetIds.Merge => MergeApplier.Remove(rm, ctx),
                TargetIds.Skill => SkillApplier.Remove(rm, ctx),
                _ => new TargetResult(rm.Id, TargetStatus.Skipped, $"unknown kind {rm.Kind}"),
            });
            results.Add(r);
            bool changed = r.Message == MergeApplier.KeysRemoved || (rm.Kind == TargetIds.File && r is { Status: TargetStatus.Removed, Message: null });
            if (changed && (rm.Recorded.Validate == T3SettingsValidator.Name || IsT3Settings(rm.Dest)))
                AddPending(pending, T3RestartPending);
        }

        foreach (TargetPlan t in plan.Targets)
        {
            handovers.TryGetValue(t, out Removal? old);
            TargetResult r = t.Refusal is { } refusal
                ? new TargetResult(t.Id, TargetStatus.Refused, refusal)
                : t.Applies
                ? Guard(t.Id, () => t switch
                {
                    FileTarget f => FileApplier.Apply(f, ctx),
                    MergeTarget mg => MergeApplier.Apply(mg, ctx, replacesOwnedFile: old?.Kind == TargetIds.File),
                    SkillTarget s => SkillApplier.Apply(s, ctx),
                    _ => throw new InvalidOperationException($"unknown target type {t.GetType().Name}"),
                })
                : new TargetResult(t.Id, TargetStatus.Skipped, t.NotApplicable);
            results.Add(r);
            if ((t is MergeTarget { Validate: T3SettingsValidator.Name } || IsT3Settings(DestOf(t)))
                && r.Status is TargetStatus.Created or TargetStatus.Updated)
                AddPending(pending, T3RestartPending);
            if (old is not null)
            {
                bool replaced = r.Status is TargetStatus.Created or TargetStatus.Updated or TargetStatus.Unchanged;
                if (replaced) ctx.Disown(old.Id);
                results.Add(replaced
                    ? new TargetResult(old.Id, TargetStatus.Removed, $"replaced by {t.Id}")
                    : new TargetResult(old.Id, TargetStatus.Skipped, $"kept: {t.Id} was not applied"));
            }
        }


        next.Results = results;
        next.Pending = pending;
        if (!dryRun) StateStore.Save(host, next);
        return new ApplyReport(dryRun, results, pending, plan.SecretNames);
    }

    private bool IsT3Settings(string? dest) =>
        dest is not null && host.PathComparer.Equals(dest, host.Expand(T3SettingsValidator.SettingsFile));

    private static string? DestOf(TargetPlan t) => t switch
    {
        FileTarget f => f.Dest,
        MergeTarget m => m.Dest,
        _ => null,
    };

    private static void AddPending(List<string> pending, string note)
    {
        if (!pending.Contains(note)) pending.Add(note);
    }

    /// <summary>An I/O failure on one target (locked file, permissions) never stops the others.</summary>
    private static TargetResult Guard(string id, Func<TargetResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new TargetResult(id, TargetStatus.Failed, e.Message);
        }
    }
}
