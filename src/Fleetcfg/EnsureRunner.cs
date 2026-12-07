using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Fleetcfg;

/// <summary>
/// Runs the manifest's ensures after the targets are applied. Each ensure is checked when the commit changes and once
/// a day; <c>run</c> happens only when <c>check</c> fails, and is confirmed by checking again. A tool that doesn't
/// resolve, or a check that fails with a usage error, is skipped. Anything else that goes wrong fails that ensure only.
/// </summary>
internal sealed partial class EnsureRunner(HostContext host, ICommandRunner commands, TimeProvider clock, IInstallForms? installForms = null,
    CancellationToken stop = default)
{
    private readonly IInstallForms forms = installForms ?? UnverifiedInstallForms.Instance;
    public const string Kind = "ensure";
    private static readonly TimeSpan Recheck = TimeSpan.FromDays(1);
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    private enum Outcome { Satisfied, Missing, Unsupported, Error }

    public IReadOnlyList<TargetResult> Run(Plan plan, State state, string sha)
    {
        var when = new WhenEvaluator(host, plan.Roles, plan.Tools);
        var results = new List<TargetResult>();
        var declared = new HashSet<string>(StringComparer.Ordinal);
        // `when` first, then deduplicate (as R9a for targets): a twin that doesn't apply must not hide one that does.
        var ensures = plan.Manifest.Ensures.Select(e => (Spec: e, Id: IdOf(e), WhyNot: when.WhyNot(e.When))).ToList();
        var applicable = ensures.Where(x => x.WhyNot is null).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        foreach ((EnsureSpec e, string id, string? why) in ensures)
        {
            if ((why is not null && applicable.Contains(id)) || !declared.Add(id)) continue;
            results.Add(why is not null
                ? new TargetResult(id, TargetStatus.Skipped, why)
                : Verified(id, state, sha, () => One(e, id, plan.Tools)));
        }
        var lists = new PluginLists(this);
        foreach (ClaudePlugin plugin in DeclaredPlugins(plan))
        {
            string id = PluginKind + plugin.Id;
            if (!declared.Add(id)) continue;
            results.Add(plugin.ConfigError is { } error
                ? new TargetResult(id, TargetStatus.Failed, error)
                : Verified(id, state, sha, () => Plugin(plugin, id, plan.Tools, lists)));
        }
        foreach (string gone in state.Ensures.Keys.Where(k => !declared.Contains(k)).ToList())
            state.Ensures.Remove(gone);
        return results;
    }

    /// <summary>"ensure:&lt;tool&gt;:&lt;hash of check, match and run&gt;": stable across reordering, new when the ensure changes.</summary>
    public static string IdOf(EnsureSpec e)
    {
        string text = string.Join('\u0001', [.. e.Check, "\u0002", e.Match ?? "", "\u0002", .. e.Run]);
        return $"{Kind}:{e.Tool}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12]}";
    }

    /// <summary>Skips an ensure verified at this commit in the last day. Records only a successful verification.</summary>
    private TargetResult Verified(string id, State state, string sha, Func<TargetResult> check)
    {
        DateTimeOffset now = clock.GetUtcNow();
        if (state.Ensures.TryGetValue(id, out EnsureState? last) && last.Sha == sha && now - last.VerifiedAt < Recheck)
            return new TargetResult(id, TargetStatus.Unchanged);
        state.Ensures.Remove(id);
        TargetResult result = check();
        if (result.Status is TargetStatus.Unchanged or TargetStatus.Updated)
            state.Ensures[id] = new EnsureState { Sha = sha, VerifiedAt = now };
        return result;
    }

    private TargetResult One(EnsureSpec e, string id, ToolResolver tools)
    {
        if (e.Check.Length == 0) return new TargetResult(id, TargetStatus.Failed, "ensure has no check");
        if (!TryTimeout(e.Timeout, out TimeSpan timeout))
            return new TargetResult(id, TargetStatus.Failed, $"timeout is not a duration: {e.Timeout}");
        ToolResolution tool;
        try { tool = tools.Resolve(e.Tool); }
        catch (ManifestException ex) { return new TargetResult(id, TargetStatus.Failed, ex.Message); }
        if (!tool.IsResolved) return new TargetResult(id, TargetStatus.Skipped, tool.SkipReason);

        (Outcome outcome, string? error) = Check(e, tool, timeout);
        TargetStatus status = TargetStatus.Unchanged;
        if (outcome == Outcome.Missing)
        {
            if (e.Run.Length == 0) return new TargetResult(id, TargetStatus.Failed, "check failed and the ensure has no run");
            (CommandResult? ran, string? runError) = Invoke(e.Run, tool, timeout);
            if (ran is null) return new TargetResult(id, TargetStatus.Failed, "run " + runError);
            if (ran.ExitCode != 0) return new TargetResult(id, TargetStatus.Failed, "run " + Diagnostic(ran));
            (outcome, error) = Check(e, tool, timeout);
            if (outcome == Outcome.Missing) return new TargetResult(id, TargetStatus.Failed, "check still fails after run");
            status = TargetStatus.Updated;
        }
        switch (outcome)
        {
            case Outcome.Unsupported:
                return new TargetResult(id, TargetStatus.Skipped,
                    $"unsupported by {tool.Name} {tool.Version?.ToString() ?? "(unknown version)"} at {tool.Path}");
            case Outcome.Error:
                return new TargetResult(id, TargetStatus.Failed, "check " + error);
        }
        return new TargetResult(id, status);
    }

    private (Outcome, string?) Check(EnsureSpec e, ToolResolution tool, TimeSpan timeout)
    {
        (CommandResult? result, string? error) = Invoke(e.Check, tool, timeout);
        if (result is null) return (Outcome.Error, error);
        if (result.ExitCode == 0)
            return e.Match is null || result.Stdout.Contains(e.Match, StringComparison.Ordinal) ? (Outcome.Satisfied, null) : (Outcome.Missing, null);
        if (UsageErrorRx().IsMatch(result.Stderr + result.Stdout)) return (Outcome.Unsupported, null);
        // Without a match, a failing check is the declared way of saying "absent". With one, the list itself failed.
        return e.Match is null ? (Outcome.Missing, null) : (Outcome.Error, Diagnostic(result));
    }

    /// <summary>{tool} is expanded only as the program token. Every other element is passed as one literal argument.</summary>
    private (CommandResult?, string?) Invoke(string[] argv, ToolResolution tool, TimeSpan timeout)
    {
        string program = argv[0] == "{" + tool.Name + "}" ? tool.Path! : argv[0];
        stop.ThrowIfCancellationRequested();
        try { return (commands.Run(program, argv[1..], timeout, stop), null); }
        catch (ProcessLaunchException ex) { return (null, $"could not start {tool.Name}: {ex.InnerException?.Message}"); }
        catch (TimeoutException) { return (null, $"timed out after {timeout.TotalSeconds:0}s"); }
        catch (IOException ex) { return (null, ex.Message); }
    }

    /// <summary>The exit code and the first output line, cut short and with secret-looking words removed.</summary>
    private static string Diagnostic(CommandResult result)
    {
        string text = result.Stderr.Trim().Length > 0 ? result.Stderr : result.Stdout;
        string line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        line = string.Join(' ', line.Split(' ').Select(w => SecretScan.LooksLikeSecret(w) ? "[redacted]" : w));
        if (line.Length > 160) line = line[..160] + "…";
        return line.Length == 0 ? $"failed (exit {result.ExitCode})" : $"failed (exit {result.ExitCode}): {line}";
    }

    /// <summary>"30s", "2m" or "1h": at least one second and at most an hour (R15-11). Null means the 2-minute default.</summary>
    internal static bool TryTimeout(string? text, out TimeSpan timeout)
    {
        timeout = DefaultTimeout;
        if (text is null) return true;
        Match m = DurationRx().Match(text);
        if (!m.Success) return false;
        int n = int.Parse(m.Groups[1].Value);
        timeout = m.Groups[2].Value switch { "s" => TimeSpan.FromSeconds(n), "m" => TimeSpan.FromMinutes(n), _ => TimeSpan.FromHours(n) };
        return n > 0 && timeout <= TimeSpan.FromHours(1);
    }

    [GeneratedRegex(@"^([0-9]{1,5})(s|m|h)$")]
    private static partial Regex DurationRx();

    // clap (Rust, Codex) and commander (Node, Claude) diagnostics for a subcommand or flag the installed version lacks.
    [GeneratedRegex(@"unrecognized subcommand|unknown (sub)?command|unexpected argument|unrecognized (option|argument)|unknown option",
        RegexOptions.IgnoreCase)]
    private static partial Regex UsageErrorRx();
}
