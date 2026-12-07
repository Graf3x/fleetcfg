namespace Fleetcfg;

/// <summary>
/// Exit codes shared by every command. Below 70: the binary worked and something about the config, the host, the
/// network or the hub didn't. 70 and above: the binary itself failed. M2's revert counter counts only those (R3).
/// M2–M5 add their own codes in 6–69.
/// </summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int TargetErrors = 1;   // some target refused or failed; the others were applied
    public const int Invalid = 2;        // usage error or invalid commit; nothing written
    public const int NeedsUpgrade = 3;   // agent.schema newer than this binary; nothing written
    public const int Busy = 4;           // another fleetcfg run holds ~/.fleetcfg/run.lock; nothing written
    public const int HostIo = 5;         // an I/O or permission error outside any one target (state.json, the lock)
    public const int Internal = 70;      // unhandled exception: a bug in this binary

    /// <summary>
    /// True for a binary failure: 70 or above (incl. Task Scheduler's time-limit result and Linux's 128+signal),
    /// or negative (a Windows crash status such as 0xC0000005 read as a signed int).
    /// </summary>
    public static bool IsBinaryFailure(int code) => code >= Internal || code < 0;
}

/// <summary>Services a command needs. Tests replace all of them; Program uses Default.</summary>
public sealed record CliServices(
    Func<string?, HostContext> DetectHost,
    TimeProvider Clock,
    IToolProbe Probe)
{
    public Uri? Repository { get; init; }
    internal HubClient Broker { get; init; } = HubClient.Default;
    internal Func<HostContext, DateTimeOffset?> LauncherStart { get; init; } = LauncherClock.Start;
    internal Uri ReleaseBase { get; init; } = ReleaseUpdate.GitHub;
    /// <summary>Null: the trial gets what the outer 15-minute run has left (<see cref="RunCycle.TrialLimit"/>).</summary>
    internal TimeSpan? TrialTimeout { get; init; }
    internal ICommandRunner Commands { get; init; } = BoundedCommands.Instance;
    internal WorkloadLauncher Launch { get; init; } = Workload.Start;
    public static CliServices Default { get; } = new(HostContext.Detect, TimeProvider.System, new ProcessToolProbe());
}

public static class Cli
{
    /// <summary>M2-M5 add their commands here ("run", "status", "exec", "selftest", "install", "uninstall").</summary>
    private static readonly Dictionary<string, Func<string[], TextWriter, TextWriter, CliServices, int>> Commands = new()
    {
        ["apply"] = Apply,
        ["selftest"] = Selftest,
        ["run"] = RunCycle.Run,
        ["status"] = RunCycle.Status,
        ["exec"] = ExecCommand.Run,
        ["install"] = (args, o, e, s) => Schedule.Configure(true, args, o, e, s),
        ["uninstall"] = (args, o, e, s) => Schedule.Configure(false, args, o, e, s),
    };

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, CliServices? services = null)
    {
        services ??= CliServices.Default;
        if (args is ["--version"])
        {
            stdout.WriteLine(BuildInfo.Version);
            return ExitCodes.Ok;
        }
        if (args.Length == 0 || !Commands.TryGetValue(args[0], out var command))
        {
            stderr.WriteLine(Usage);
            return ExitCodes.Invalid;
        }
        try
        {
            return command(args[1..], stdout, stderr, services);
        }
        catch (SchemaTooNewException e) { stderr.WriteLine(e.Message); return ExitCodes.NeedsUpgrade; }
        catch (ManifestException e) { stderr.WriteLine(e.Message); return ExitCodes.Invalid; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"fleetcfg: {e.Message}");
            return ExitCodes.HostIo;
        }
        catch (Exception e)
        {
            stderr.WriteLine($"fleetcfg: internal error: {e}");
            return ExitCodes.Internal;
        }
    }

    public const string Usage = """
        usage:
          fleetcfg --version
          fleetcfg run | status | install | uninstall
          fleetcfg selftest --from-dir <repo>
          fleetcfg apply --from-dir <repo> [--home <dir>] [--dry-run]
          fleetcfg exec -- <command> [args...]
        """;

    private static int Selftest(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        if (args is not ["--from-dir", var repo]) { stderr.WriteLine(Usage); return ExitCodes.Invalid; }
        var host = services.DetectHost(null);
        var engine = new Engine(host, services.Clock, services.Probe);
        var plan = engine.Plan(Path.GetFullPath(repo), StateStore.Load(host));
        stdout.WriteLine($"selftest: planned {plan.Targets.Count} targets");
        return ExitCodes.Ok;
    }

    private static int Apply(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        string? fromDir = null;
        string? home = null;
        bool dryRun = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--from-dir" when i + 1 < args.Length:
                    fromDir = args[++i];
                    break;
                case "--home" when i + 1 < args.Length:
                    home = args[++i];
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                default:
                    stderr.WriteLine($"apply: unexpected argument '{args[i]}'");
                    stderr.WriteLine(Usage);
                    return ExitCodes.Invalid;
            }
        }
        if (fromDir is null)
        {
            stderr.WriteLine("apply: --from-dir is required");
            stderr.WriteLine(Usage);
            return ExitCodes.Invalid;
        }

        HostContext host = services.DetectHost(home);
        var engine = new Engine(host, services.Clock, services.Probe);
        using RunLock? held = dryRun ? null : RunLock.TryAcquire(host);
        if (!dryRun && held is null)
        {
            stderr.WriteLine($"apply: another fleetcfg run holds {RunLock.PathFor(host)}; nothing written");
            return ExitCodes.Busy;
        }
        var report = engine.Apply(Path.GetFullPath(fromDir), dryRun);

        Print(report, host, stdout);
        return report.Ok ? ExitCodes.Ok : ExitCodes.TargetErrors;
    }

    public static void Print(ApplyReport report, HostContext host, TextWriter w)
    {
        w.WriteLine($"fleetcfg apply{(report.DryRun ? " (dry run, nothing written)" : "")}  home={host.Home}  host={host.Hostname}");
        foreach (TargetResult r in report.Results)
            w.WriteLine($"  {r.Status.ToString().ToLowerInvariant(),-9}  {r.Id}{(r.Message is null ? "" : "  " + r.Message)}");
        foreach (string p in report.Pending)
            w.WriteLine($"  pending    {p}");
        var counts = report.Results.GroupBy(r => r.Status).OrderBy(g => g.Key)
            .Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
        w.WriteLine($"{report.Results.Count} targets: {string.Join(", ", counts)}");
    }
}
