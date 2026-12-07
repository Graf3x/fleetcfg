namespace Fleetcfg;

internal static class RunCycle
{
    private static readonly HttpClient Http = new();
    private const int FetchFailed = 6;
    private const int UpdateFailed = 7;

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        var started = services.Clock.GetUtcNow();
        var host = services.DetectHost(null);
        if (args is ["--trial", "--from-dir", var directory])
            return Trial(host, directory, stdout, stderr, services);
        if (args.Length != 0) { stderr.WriteLine(Cli.Usage); return ExitCodes.Invalid; }
        using var held = RunLock.TryAcquire(host);
        if (held is null) { stdout.WriteLine("run skipped: another run holds the lock"); return ExitCodes.Ok; }

        var state = StateStore.Load(host);
        if (!ReleaseTrial.BeginAttempt(host, state))
        {
            stderr.WriteLine(state.RunNote);
            return ExitCodes.Internal;
        }

        bool tracked = state.TrialVersion == BuildInfo.Version;
        int code = ExitCodes.Internal;
        try
        {
            code = Scheduled(host, state, started, stdout, stderr, services);
            return code;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            code = ExitCodes.HostIo;
            throw; // Cli reports the failure.
        }
        finally
        {
            if (tracked) ReleaseTrial.FinishAttempt(host, code);
        }
    }

    /// <summary>
    /// R12d: the trial (an apply that includes ensures) gets up to 10 minutes, but always ends with 2 minutes of the
    /// scheduler's 15-minute limit to spare for the revert and the state save. Never less than 1 minute.
    /// </summary>
    internal static TimeSpan TrialLimit(TimeSpan elapsed)
    {
        var left = TimeSpan.FromMinutes(15) - elapsed - TimeSpan.FromMinutes(2);
        return left > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : left < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : left;
    }

    private static int Scheduled(HostContext host, State state, DateTimeOffset started, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        SnapshotCache.PruneAbandonedWork(host, services.Clock.GetUtcNow());
        if (Cache(host, services, stderr) is not { } cache) return ExitCodes.Invalid;
        state.AttemptedSha = null;
        string? updateError = null;
        int code;
        try
        {
            string? fallback = cache.IsCached(state.Commit) ? state.Commit : state.LastGoodSha;
            var snapshot = cache.FetchAsync(fallback).GetAwaiter().GetResult();
            state.AttemptedSha = snapshot.Rejection?.RejectedSha ?? snapshot.Sha;
            var update = new ReleaseUpdate(Http, services.ReleaseBase);
            int? trialResult = null;
            try
            {
                var staged = update.Prepare(host, snapshot, state, BuildInfo.Version).GetAwaiter().GetResult();
                if (staged is not null)
                    trialResult = ReleaseTrial.Activate(host, state, staged, snapshot,
                        services.TrialTimeout ?? TrialLimit(services.Clock.GetUtcNow() - started));
            }
            catch (ReleaseException e) { updateError = e.Message; }
            if (trialResult is null)
            {
                code = ApplySnapshot(host, ref state, snapshot, stdout, services, out _);
                if (updateError is not null)
                {
                    state.RunNote = $"{updateError}; {state.RunNote}";
                    code = UpdateFailed;
                }
            }
            else
            {
                code = trialResult.Value;
                state = StateStore.Load(host);
            }
            if (snapshot.Rejection is { } rejection)
            {
                state.RunNote = $"{rejection.Message}; {state.RunNote}";
                code = FetchFailed;
            }
        }

        catch (SnapshotException e) { state.AttemptedSha = e.RejectedSha; state.RunNote = e.Message; code = FetchFailed; }
        catch (ManifestException e) { state.RunNote = e.Message; code = ExitCodes.Invalid; }

        StateStore.Save(host, state);
        string summary = $"{services.Clock.GetUtcNow():O} run exit={code} attempted={state.AttemptedSha ?? "-"} applied={state.Commit ?? "-"}";
        (code == 0 ? stdout : stderr).WriteLine($"{summary} {state.RunNote}");
        if (updateError is not null) summary += " " + updateError;
        string log = Path.Combine(host.StateDir, "log.txt");
        if (File.Exists(log) && new FileInfo(log).Length + summary.Length + 2 > 1024 * 1024)
            File.Move(log, log + ".1", overwrite: true);
        File.AppendAllText(log, summary + Environment.NewLine);
        return code;
    }

    private static SnapshotCache? Cache(HostContext host, CliServices services, TextWriter stderr)
    {
        var repo = services.Repository;
        if (repo is null && (!Uri.TryCreate(Environment.GetEnvironmentVariable("FCFG_REPO") ?? SnapshotCache.DefaultRepository,
                UriKind.Absolute, out repo) || repo.Scheme is not ("https" or "http")))
        {
            stderr.WriteLine("FCFG_REPO must be an HTTP or HTTPS repository URL");
            return null;
        }
        return new SnapshotCache(Http, repo, Path.Combine(host.StateDir, "repo"));
    }

    /// <summary>
    /// exec's half of a run: the same snapshot selection, sync and apply, but no release check or download, because a
    /// container follows its image (A4). All output goes to <paramref name="output"/> (stderr: R15-4). Returns the
    /// secrets to hand to the workload, or null if the sync never happened. A stop throws OperationCanceledException.
    /// </summary>
    internal static int PrepareWorkload(HostContext host, CliServices services, TextWriter output, CancellationToken stop, out SecretDelivery? delivery)
    {
        delivery = null;
        if (Cache(host, services, output) is not { } cache) return ExitCodes.Invalid;
        var state = StateStore.Load(host);
        var warnings = new List<string>();
        int code;
        try
        {
            var snapshot = cache.FetchAsync(cache.IsCached(state.Commit) ? state.Commit : state.LastGoodSha, stop).GetAwaiter().GetResult();
            stop.ThrowIfCancellationRequested();
            state.AttemptedSha = snapshot.Rejection?.RejectedSha ?? snapshot.Sha;
            code = ApplySnapshot(host, ref state, snapshot, output, services, out var applied, stop);
            stop.ThrowIfCancellationRequested();
            if (applied is not null) services.Broker.Report(host, applied.Plan, state, snapshot, stop).GetAwaiter().GetResult();
            if (snapshot.Rejection is { } rejection)
            {
                state.RunNote = $"{rejection.Message}; {state.RunNote}";
                warnings.Add(rejection.Message);
            }
            if (applied?.Plan.Manifest.Agent.Version is { } pin && pin != BuildInfo.Version)
            {
                string note = $"pin mismatch: this image has fleetcfg {BuildInfo.Version}, the config pins {pin}";
                state.RunNote = $"{note}; {state.RunNote}";
                warnings.Add(note);
            }
            if (applied is not null)
            {
                delivery = applied.Delivery;
                if (delivery.Problem is { } problem && applied.Plan.SecretNames.Count > 0)
                    warnings.Add($"{problem}; starting without requested secrets");
            }
        }
        catch (SnapshotException e) { state.AttemptedSha = e.RejectedSha; state.RunNote = e.Message; code = FetchFailed; }
        catch (ManifestException e) { state.RunNote = e.Message; code = ExitCodes.Invalid; }
        StateStore.Save(host, state);
        stop.ThrowIfCancellationRequested();
        foreach (string warning in warnings) output.WriteLine($"fleetcfg: {warning}");
        if (code != ExitCodes.Ok)
        {
            // One line, even when the note lists several manifest errors.
            string note = string.Join(" ", (state.RunNote ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            output.WriteLine($"fleetcfg: exit {code}: {note}; starting the command anyway");
        }
        return code;
    }

    private static int Trial(HostContext host, string directory, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        var state = StateStore.Load(host);
        var sha = state.AttemptedSha;
        if (!state.TrialPending || !SnapshotCache.IsSha(sha) ||
            !host.PathComparer.Equals(Path.GetFullPath(directory), Path.Combine(host.StateDir, "repo", sha!)))
        {
            stderr.WriteLine("No pending trial for this snapshot");
            return ExitCodes.Invalid;
        }
        if (state.TrialVersion != BuildInfo.Version)
        {
            stderr.WriteLine($"Expected trial version {state.TrialVersion}, running {BuildInfo.Version}");
            return ExitCodes.Internal;
        }

        // The supervising process owns the lock and has already fetched and verified this snapshot.
        int code = ApplySnapshot(host, ref state, new Snapshot(sha!, directory), stdout, services, out _);
        StateStore.Save(host, state);
        return code;
    }

    private sealed record Applied(Plan Plan, SecretDelivery Delivery);

    private static int ApplySnapshot(HostContext host, ref State state, Snapshot snapshot, TextWriter stdout, CliServices services,
        out Applied? applied, CancellationToken stop = default)
    {
        applied = null;
        var engine = new Engine(host, services.Clock, services.Probe);
        try
        {
            var plan = engine.Plan(snapshot.Directory, state);
            var delivery = services.Broker.Sync(host, plan, state, snapshot, stop).GetAwaiter().GetResult();
            applied = new Applied(plan, delivery);
            var report = engine.Apply(plan, state, dryRun: false, commit: snapshot.Sha);
            state = StateStore.Load(host);
            var ensured = new EnsureRunner(host, services.Commands, services.Clock, stop: stop).Run(plan, state, snapshot.Sha);
            state.Results.AddRange(ensured);
            report = report with { Results = [.. report.Results, .. ensured] };
            if (report.Ok && snapshot.Sha != state.LastGoodSha)
            {
                state.PreviousGoodSha = state.LastGoodSha;
                state.LastGoodSha = snapshot.Sha;
            }
            state.RunNote = snapshot.Stale ? "stale: using cached snapshot" : report.Ok ? "applied" : "target errors";
            SnapshotCache.Prune(Path.Combine(host.StateDir, "repo"), snapshot.Sha, report.Ok ? state.PreviousGoodSha : state.LastGoodSha);
            string? issue = delivery.Problem;
            bool t3Refused = report.Results.Any(r => r.Status is TargetStatus.Failed or TargetStatus.Refused &&
                host.PathComparer.Equals(r.Id.Split(':', 2).Last(), T3SettingsValidator.SettingsFile));
            string[] missing = delivery.Values is null ? [] : plan.SecretNames.Except(delivery.Values.Keys, StringComparer.Ordinal).ToArray();
            foreach (string name in missing)
            {
                var note = Wire.SyncFields.MissingSecretPrefix + name;
                state.Pending.Add(note);
                state.RunNote += "; " + note;
            }
            if (t3Refused) issue = "T3 settings unavailable";
            else if (delivery.Values is { } values)
            {
                try { ServiceEnvironment.Merge(host, state, values, missing); }
                catch (DeliveryException e) { issue = e.Message; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { issue = "service.env unavailable"; }
            }
            var now = services.Clock.GetUtcNow();
            DateTimeOffset? changed = report.Pending.Contains(Engine.T3RestartPending) ? now : null;
            string envPath = host.Expand("~/.t3/service.env");
            if (File.Exists(envPath))
            {
                DateTimeOffset written = File.GetLastWriteTimeUtc(envPath);
                if (written != state.ObservedEnvWrite && (changed is null || written > changed)) changed = written;
                state.ObservedEnvWrite = written;
            }
            ServiceEnvironment.RestartPending(state, changed, now,
                changed is not null || state.RestartInputChangedAt is not null ? services.LauncherStart(host) : null);
            if (issue is not null)
            {
                state.Pending.Add(issue == "hub unavailable" ? issue : "secret delivery failed");
                state.RunNote += "; " + issue;
            }
            Cli.Print(report with { Pending = state.Pending }, host, stdout);
            return report.Ok ? ExitCodes.Ok : ExitCodes.TargetErrors;
        }
        catch (SchemaTooNewException e) { state.RunNote = e.Message; return ExitCodes.NeedsUpgrade; }
        catch (ManifestException e) { state.RunNote = e.Message; return ExitCodes.Invalid; }
    }

    public static int Status(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        if (args.Length != 0) { stderr.WriteLine(Cli.Usage); return ExitCodes.Invalid; }
        string path = StateStore.PathFor(services.DetectHost(null));
        stdout.WriteLine(File.Exists(path) ? File.ReadAllText(path) : "never applied");
        return ExitCodes.Ok;
    }
}
