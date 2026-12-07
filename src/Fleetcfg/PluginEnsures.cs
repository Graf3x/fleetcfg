using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fleetcfg;

// ==== UNVERIFIED INSTALL SEAM (spike S5) ==========================================================================
// The only place that knows how to install a Claude plugin or add its marketplace. S5 has confirmed only the list
// forms (`claude plugin list --json`, `claude plugin marketplace list`) with stdin closed, run interactively. No
// install form has been run from a scheduled task, so production reports "unsupported (unverified)" and runs nothing.
// When S5 confirms the forms, return their argv here (after the program) and nothing else changes.

/// <summary>Argv (after the program) for the commands that change a host's plugins. Null means "not verified".</summary>
internal interface IInstallForms
{
    string[]? MarketplaceAdd(string source);
    string[]? PluginInstall(string id);
}

internal sealed class UnverifiedInstallForms : IInstallForms
{
    public static readonly UnverifiedInstallForms Instance = new();
    public string[]? MarketplaceAdd(string source) => null;
    public string[]? PluginInstall(string id) => null;
}
// ==================================================================================================================

/// <summary>An enabled plugin from the Claude fragment the repo owns, with its marketplace's declared source.
/// ConfigError is set when the fragment declares that marketplace with the wrong JSON shape.</summary>
internal sealed record ClaudePlugin(string Id, string Market, string? Source, string? ConfigError = null);

internal sealed partial class EnsureRunner
{
    public const string PluginKind = "ensure:claude-plugin:";
    private const string ClaudeSettings = "~/.claude/settings.json";

    /// <summary>
    /// Plugins set to true in <c>enabledPlugins</c> of an applied fragment for ~/.claude/settings.json. Keys the user
    /// added to the live file are not the repo's, and are never read.
    /// </summary>
    internal IEnumerable<ClaudePlugin> DeclaredPlugins(Plan plan)
    {
        string dest = host.Expand(ClaudeSettings);
        foreach (MergeTarget t in plan.Targets.OfType<MergeTarget>())
        {
            if (!t.Applies || t.Refusal is not null || !host.PathComparer.Equals(t.Dest, dest)) continue;
            if (t.Fragment["enabledPlugins"] is not JsonObject enabled) continue;
            JsonNode? markets = t.Fragment["extraKnownMarketplaces"];
            foreach ((string id, JsonNode? on) in enabled)
            {
                if (on is not JsonValue v || !v.TryGetValue(out bool yes) || !yes) continue;
                int at = id.LastIndexOf('@');
                string market = at > 0 ? id[(at + 1)..] : "";
                if (markets is not (null or JsonObject))
                    yield return new ClaudePlugin(id, market, null, "config error: extraKnownMarketplaces must be an object");
                else if (market.Length > 0 && markets?[market] is { } entry && !(entry is JsonObject o && o["source"] is JsonObject))
                    yield return new ClaudePlugin(id, market, null,
                        $"config error: extraKnownMarketplaces.{market} must be an object with a \"source\" object");
                else
                    yield return new ClaudePlugin(id, market, market.Length == 0 ? null : SourceOf(markets?[market]));
            }
        }
    }

    /// <summary>The argument `marketplace add` takes for a declared source: a GitHub repo, a git URL or a path.</summary>
    private static string? SourceOf(JsonNode? entry) =>
        entry?["source"] is JsonObject s
            ? Text(s["source"]) == "github" ? Text(s["repo"]) : Text(s["url"]) ?? Text(s["path"])
            : null;

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private TargetResult Plugin(ClaudePlugin plugin, string id, ToolResolver tools, PluginLists lists)
    {
        ToolResolution claude = tools.Resolve("claude");
        if (!claude.IsResolved) return new TargetResult(id, TargetStatus.Skipped, claude.SkipReason);
        string version = $"claude {claude.Version?.ToString() ?? "(unknown version)"}";

        (bool? installed, string? error) = lists.Installed(claude, plugin.Id, refresh: false);
        if (installed is null) return new TargetResult(id, error!.StartsWith("unsupported") ? TargetStatus.Skipped : TargetStatus.Failed, error);
        if (installed == true) return new TargetResult(id, TargetStatus.Unchanged);

        if (plugin.Market.Length == 0) return new TargetResult(id, TargetStatus.Failed, "plugin id has no @marketplace");
        (bool? known, error) = lists.MarketKnown(claude, plugin.Market);
        if (known is null) return new TargetResult(id, TargetStatus.Failed, error);
        if (known == false && plugin.Source is null)
            return new TargetResult(id, TargetStatus.Failed, $"marketplace {plugin.Market} has no source in extraKnownMarketplaces");

        string[]? add = known == false ? forms.MarketplaceAdd(plugin.Source!) : [];
        string[]? install = forms.PluginInstall(plugin.Id);
        if (add is null || install is null)
            return new TargetResult(id, TargetStatus.Skipped, $"unsupported (unverified): plugin install with {version}");

        var steps = new List<(string Label, string[] Args)>();
        if (add.Length > 0) steps.Add(("marketplace add", add));
        steps.Add(("install", install));
        foreach ((string label, string[] args) in steps)
        {
            (CommandResult? ran, string? runError) = Invoke(["{claude}", .. args], claude, DefaultTimeout);
            if (ran is null) return new TargetResult(id, TargetStatus.Failed, $"{label} {runError}");
            if (ran.ExitCode != 0) return new TargetResult(id, TargetStatus.Failed, $"{label} {Diagnostic(ran)}");
        }
        lists.MarketAdded(plugin.Market);
        (installed, error) = lists.Installed(claude, plugin.Id, refresh: true);
        if (installed != true) return new TargetResult(id, TargetStatus.Failed, error ?? "still not listed after install");
        return new TargetResult(id, TargetStatus.Updated, "installed; Claude loads it in the next session");
    }

    /// <summary>The two list commands, run at most once per run unless an install changed them.</summary>
    private sealed class PluginLists(EnsureRunner runner)
    {
        private (HashSet<string>? Ids, string? Error)? _installed;
        private (string? Text, string? Error)? _markets;
        private readonly HashSet<string> _added = new(StringComparer.Ordinal);

        public (bool?, string?) Installed(ToolResolution claude, string id, bool refresh)
        {
            if (refresh || _installed is null) _installed = runner.ListPlugins(claude);
            return _installed.Value.Ids is { } ids ? (ids.Contains(id), null) : (null, _installed.Value.Error);
        }

        public (bool?, string?) MarketKnown(ToolResolution claude, string market)
        {
            if (_added.Contains(market)) return (true, null);
            _markets ??= runner.ListMarkets(claude);
            return _markets.Value.Text is { } text
                ? (Regex.IsMatch(text, $@"(^|\s){Regex.Escape(market)}(\s|$)", RegexOptions.Multiline), null)
                : (null, _markets.Value.Error);
        }

        public void MarketAdded(string market) => _added.Add(market);
    }

    private (HashSet<string>?, string?) ListPlugins(ToolResolution claude)
    {
        (CommandResult? r, string? error) = Invoke(["{claude}", "plugin", "list", "--json"], claude, DefaultTimeout);
        if (r is null) return (null, "plugin list " + error);
        if (r.ExitCode != 0)
            return (null, UsageErrorRx().IsMatch(r.Stderr + r.Stdout)
                ? $"unsupported by claude {claude.Version?.ToString() ?? "(unknown version)"} at {claude.Path}"
                : "plugin list " + Diagnostic(r));
        try
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            using var doc = JsonDocument.Parse(r.Stdout);
            CollectIds(doc.RootElement, ids);
            return (ids, null);
        }
        catch (JsonException) { return (null, "plugin list did not print JSON"); }
    }

    /// <summary>Every "id" string, and every "name"@"marketplace" pair, anywhere in the list output.</summary>
    private static void CollectIds(JsonElement e, HashSet<string> ids)
    {
        if (e.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in e.EnumerateArray()) CollectIds(item, ids);
        if (e.ValueKind != JsonValueKind.Object) return;
        if (e.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String) ids.Add(id.GetString()!);
        if (e.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String &&
            e.TryGetProperty("marketplace", out JsonElement m) && m.ValueKind == JsonValueKind.String)
            ids.Add($"{n.GetString()}@{m.GetString()}");
        foreach (JsonProperty p in e.EnumerateObject())
            if (p.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) CollectIds(p.Value, ids);
    }

    private (string?, string?) ListMarkets(ToolResolution claude)
    {
        (CommandResult? r, string? error) = Invoke(["{claude}", "plugin", "marketplace", "list"], claude, DefaultTimeout);
        if (r is null) return (null, "marketplace list " + error);
        return r.ExitCode == 0 ? (r.Stdout, null) : (null, "marketplace list " + Diagnostic(r));
    }
}
