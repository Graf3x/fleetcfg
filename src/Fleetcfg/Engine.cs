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
        var results = new List<TargetResult>();
        var pending = new List<string>();

        // Removals first: when a destination changes kind (file -> merge), the old owner lets go before the new one writes.
        foreach (Removal rm in plan.Removals)
        {
            TargetResult r = Guard(rm.Id, () => rm.Kind switch
            {
                TargetIds.File => FileApplier.Remove(rm, ctx),
                TargetIds.Merge => MergeApplier.Remove(rm, ctx),
                TargetIds.Skill => SkillApplier.Remove(rm, ctx),
                _ => new TargetResult(rm.Id, TargetStatus.Skipped, $"unknown kind {rm.Kind}"),
            });
            results.Add(r);
            if (rm.Recorded.Validate == T3SettingsValidator.Name && r.Message == MergeApplier.KeysRemoved)
                AddPending(pending, T3RestartPending);
        }

        foreach (TargetPlan t in plan.Targets)
        {
            TargetResult r = t.Applies
                ? Guard(t.Id, () => t switch
                {
                    FileTarget f => FileApplier.Apply(f, ctx),
                    MergeTarget mg => MergeApplier.Apply(mg, ctx),
                    SkillTarget s => SkillApplier.Apply(s, ctx),
                    _ => throw new InvalidOperationException($"unknown target type {t.GetType().Name}"),
                })
                : new TargetResult(t.Id, TargetStatus.Skipped, t.NotApplicable);
            results.Add(r);
            if (t is MergeTarget { Validate: T3SettingsValidator.Name }
                && r.Status is TargetStatus.Created or TargetStatus.Updated)
                AddPending(pending, T3RestartPending);
        }


        next.Results = results;
        next.Pending = pending;
        if (!dryRun) StateStore.Save(host, next);
        return new ApplyReport(dryRun, results, pending, plan.SecretNames);
    }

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
