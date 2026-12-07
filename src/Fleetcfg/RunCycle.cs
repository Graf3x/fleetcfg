namespace Fleetcfg;

internal static class RunCycle
{
    private static readonly HttpClient Http = new();
    private const int FetchFailed = 6;

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        if (args.Length != 0) { stderr.WriteLine(Cli.Usage); return ExitCodes.Invalid; }
        var host = services.DetectHost(null);
        using var held = RunLock.TryAcquire(host);
        if (held is null) { stdout.WriteLine("run skipped: another run holds the lock"); return ExitCodes.Ok; }

        var repo = services.Repository;
        if (repo is null && (!Uri.TryCreate(Environment.GetEnvironmentVariable("FCFG_REPO") ?? SnapshotCache.DefaultRepository,
                UriKind.Absolute, out repo) || repo.Scheme is not ("https" or "http")))
        {
            stderr.WriteLine("FCFG_REPO must be an HTTP or HTTPS repository URL");
            return ExitCodes.Invalid;
        }
        var cache = new SnapshotCache(Http, repo, Path.Combine(host.StateDir, "repo"));
        var state = StateStore.Load(host);
        state.AttemptedSha = null;
        int code;
        try
        {
            var snapshot = cache.FetchAsync(state.LastGoodSha).GetAwaiter().GetResult();
            state.AttemptedSha = snapshot.Sha;
            var engine = new Engine(host, services.Clock, services.Probe);
            var plan = engine.Plan(snapshot.Directory, state);
            var report = engine.Apply(plan, state, dryRun: false, commit: snapshot.Sha);
            state = StateStore.Load(host);
            if (report.Ok && snapshot.Sha != state.LastGoodSha)
            {
                state.PreviousGoodSha = state.LastGoodSha;
                state.LastGoodSha = snapshot.Sha;
            }
            state.RunNote = snapshot.Stale ? "stale: using last-good snapshot" : report.Ok ? "applied" : "target errors";
            cache.Prune(snapshot.Sha, report.Ok ? state.PreviousGoodSha : state.LastGoodSha);
            Cli.Print(report, host, stdout);
            code = report.Ok ? ExitCodes.Ok : ExitCodes.TargetErrors;
        }
        catch (SnapshotException e) { state.RunNote = e.Message; code = FetchFailed; }
        catch (SchemaTooNewException e) { state.RunNote = e.Message; code = ExitCodes.NeedsUpgrade; }
        catch (ManifestException e) { state.RunNote = e.Message; code = ExitCodes.Invalid; }

        StateStore.Save(host, state);
        string summary = $"{services.Clock.GetUtcNow():O} run exit={code} attempted={state.AttemptedSha ?? "-"} applied={state.LastGoodSha ?? "-"}";
        (code == 0 ? stdout : stderr).WriteLine($"{summary} {state.RunNote}");
        string log = Path.Combine(host.StateDir, "log.txt");
        if (File.Exists(log) && new FileInfo(log).Length + summary.Length + 2 > 1024 * 1024)
            File.Move(log, log + ".1", overwrite: true);
        File.AppendAllText(log, summary + Environment.NewLine);
        return code;
    }

    public static int Status(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        if (args.Length != 0) { stderr.WriteLine(Cli.Usage); return ExitCodes.Invalid; }
        string path = StateStore.PathFor(services.DetectHost(null));
        stdout.WriteLine(File.Exists(path) ? File.ReadAllText(path) : "never applied");
        return ExitCodes.Ok;
    }
}
