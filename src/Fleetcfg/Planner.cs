using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg;

/// <summary>
/// One desired target. NotApplicable is null when "when" matches this host. Refusal is set when the target applies but
/// its destination overlaps a record kept for a target whose "when" is false (DECISIONS O1); the engine reports it as
/// refused and writes nothing.
/// </summary>
public abstract record TargetPlan(string Id, string? NotApplicable)
{
    public bool Applies => NotApplicable is null;
    public string? Refusal { get; init; }
}

public sealed record FileTarget(string Id, string? NotApplicable, string Source, string Dest)
    : TargetPlan(Id, NotApplicable);

public sealed record MergeTarget(string Id, string? NotApplicable, string Dest, JsonObject Fragment, string? Validate)
    : TargetPlan(Id, NotApplicable);

public sealed record SkillTarget(string Id, string? NotApplicable, string Name, string Source, string Dest)
    : TargetPlan(Id, NotApplicable);

/// <summary>An owned target that is no longer declared. Kind is "file", "merge" or "skill".</summary>
public sealed record Removal(string Id, string Kind, string Dest, TargetState Recorded);

/// <summary>
/// Everything a run needs, computed without writing. Tools is the resolver used while planning (versions are cached),
/// so M5 ensures reuse it: new WhenEvaluator(host, plan.Roles, plan.Tools).
/// </summary>
public sealed record Plan(
    string RepoDir,
    Manifest Manifest,
    IReadOnlyList<string> Roles,
    IReadOnlyList<TargetPlan> Targets,
    IReadOnlyList<Removal> Removals,
    IReadOnlyList<string> SecretNames,
    ToolResolver Tools)
{
    internal bool SecretDeliveryReady { get; init; } = true;
}

public static class TargetIds
{
    public const string File = "file";
    public const string Merge = "merge";
    public const string Skill = "skill";

    public static string Make(string kind, string normalizedTilde) => $"{kind}:{normalizedTilde}";

    public static (string Kind, string TildePath) Parse(string id)
    {
        int colon = id.IndexOf(':');
        if (colon <= 0) throw new ArgumentException($"bad target id: {id}", nameof(id));
        return (id[..colon], id[(colon + 1)..]);
    }
}

/// <summary>
/// Turns a manifest into targets. Reads the repo and the host's tool/role facts but writes nothing.
/// Pruning rules: a file or merge whose "when" is false is left alone (tool detection can flicker);
/// one that is gone from the manifest is removed. A skill that is gone from the repo, or no longer
/// selected for this host by its roles/to, is removed.
/// </summary>
public static class Planner
{
    public static Plan Build(string repoDir, Manifest m, HostContext host, State previous, ToolResolver tools)
    {
        IReadOnlyList<string> roles = WhenEvaluator.RolesFor(m, host);
        var when = new WhenEvaluator(host, roles, tools);
        var errors = new List<string>();
        var targets = new List<TargetPlan>();
        // One comparison policy for ids, destinations and state keys: ignore case on Windows, exact on Linux.
        StringComparer paths = host.PathComparer;
        var declared = new HashSet<string>(paths);


        void AddTarget(TargetPlan t, string where)
        {
            string dest = TargetIds.Parse(t.Id).TildePath;
            TargetPlan? other = targets.FirstOrDefault(x => x.Applies && Overlap(TargetIds.Parse(x.Id).TildePath, dest, paths));
            if (t.Applies && other is not null)
            {
                string otherDest = TargetIds.Parse(other.Id).TildePath;
                errors.Add(paths.Equals(otherDest, dest)
                    ? $"{where}: {dest} is already a target of this host ({other.Id})"
                    : $"{where}: {dest} overlaps {otherDest} ({other.Id}); one target can't be inside another");
            }
            declared.Add(t.Id);
            targets.Add(t);
        }

        for (int i = 0; i < m.Files.Count; i++)
        {
            FileSpec f = m.Files[i];
            string where = $"files[{i}]";
            string? dest = HomeTarget(f.Dest, where, errors);
            string? src = InRepo(repoDir, f.Src, where, errors);
            if (dest is null || src is null) continue;
            if (!File.Exists(src)) errors.Add($"{where}: {f.Src} does not exist in the repo");
            AddTarget(new FileTarget(TargetIds.Make(TargetIds.File, dest), when.WhyNot(f.When), src, host.Expand(dest)), where);
        }

        for (int i = 0; i < m.Merges.Count; i++)
        {
            MergeSpec mg = m.Merges[i];
            string where = $"merges[{i}]";
            string? dest = HomeTarget(mg.File, where, errors);
            string? fragPath = InRepo(repoDir, mg.Fragment, where, errors);
            if (dest is null || fragPath is null) continue;
            JsonObject fragment;
            try
            {
                fragment = JsonMerge.ParseObject(File.ReadAllText(fragPath), mg.Fragment);
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                errors.Add($"{where}: {e.Message}");
                continue;
            }
            try
            {
                JsonMerge.Leaves(fragment); // shape check: a "mcpServers" that is not an object
            }
            catch (JsonException e)
            {
                errors.Add($"{where}: {mg.Fragment}: {e.Message}");
                continue;
            }
            bool isT3 = mg.Validate == T3SettingsValidator.Name;
            errors.AddRange(SecretScan.Check(fragment, mg.Fragment, allowReferences: isT3));
            var target = new MergeTarget(TargetIds.Make(TargetIds.Merge, dest), when.WhyNot(mg.When), host.Expand(dest), fragment, mg.Validate);
            AddTarget(target, where);

        }

        if (m.Skills is { } skills)
            PlanSkills(repoDir, skills, roles, host, errors, AddTarget);

        if (errors.Count > 0) throw new CommitInvalidException(errors);

        // Records kept for targets whose "when" is false still own their paths: a new target there would be deleted
        // or overwritten by them later, so it is refused until the old declaration is gone.
        // An id is retained only if none of its declarations applies here: per-OS declarations of one path share an id.
        var applying = targets.Where(t => t.Applies).Select(t => t.Id).ToHashSet(paths);
        var retained = targets.Where(t => !t.Applies && !applying.Contains(t.Id) && previous.Targets.ContainsKey(t.Id))
            .Select(t => t.Id).Distinct(paths).ToList();
        for (int i = 0; i < targets.Count; i++)
        {
            if (!targets[i].Applies) continue;
            string dest = TargetIds.Parse(targets[i].Id).TildePath;
            string? owner = retained.FirstOrDefault(id => Overlap(TargetIds.Parse(id).TildePath, dest, paths));
            if (owner is not null)
                targets[i] = targets[i] with { Refusal = $"not written: {owner} still owns this path (its \"when\" is false); remove that declaration first" };
        }

        var removals = previous.Targets
            .Where(kv => !declared.Contains(kv.Key))
            .Select(kv =>
            {
                (string kind, string tilde) = TargetIds.Parse(kv.Key);
                return new Removal(kv.Key, kind, host.Expand(tilde), kv.Value);
            })
            .ToList();

        var names = new SortedSet<string>(StringComparer.Ordinal);
        bool deliver = true;
        foreach (var target in targets.OfType<MergeTarget>().Where(t => t.Applies && t.Refusal is null &&
                     t.Validate == T3SettingsValidator.Name && t.Fragment["mcpServers"] is JsonObject))
        {
            var servers = (JsonObject)target.Fragment["mcpServers"]!;
            // Validate the selected declarations before authorizing a broker request.
            var problems = T3SettingsValidator.Validate(target.Fragment, servers.Select(s => s.Key));
            if (problems.Count > 0)
            {
                // M1 reports this target's refusal and continues applying independent targets.
                deliver = false;
                continue;
            }
            foreach (var server in servers)
            {
                var transport = (JsonObject)server.Value!["transport"]!;
                string entries = (string?)transport["type"] == "http" ? "headers" : "env";
                foreach (var entry in transport[entries] as JsonArray ?? [])
                    names.UnionWith(SecretScan.ReferencedNames(entry!["value"]!));
                if (transport["oauth"] is JsonObject oauth && oauth["clientSecret"] is { } secret)
                    names.UnionWith(SecretScan.ReferencedNames(secret));
            }
        }
        return new Plan(repoDir, m, roles, targets, removals, names.ToList(), tools) { SecretDeliveryReady = deliver };
    }

    private static void PlanSkills(string repoDir, SkillsSpec skills, IReadOnlyList<string> roles, HostContext host,
        List<string> errors, Action<TargetPlan, string> add)
    {
        string? root = InRepo(repoDir, skills.Src, "skills.src", errors);
        if (root is null) return;
        if (!Directory.Exists(root))
        {
            errors.Add($"skills.src: {skills.Src} is not a folder in the repo");
            return;
        }
        var destRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string to) in skills.To)
        {
            string? d = HomeTarget(to, $"skills.to.{key}", errors);
            if (d is not null) destRoots[key] = d;
        }

        foreach (string dir in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(dir);
            if (name.StartsWith('.')) continue;
            string where = $"skills/{name}";
            SkillMeta meta;
            string metaPath = Path.Combine(dir, SkillDirs.MetaFile);
            try
            {
                meta = File.Exists(metaPath) ? ManifestLoader.ReadSkillMeta(metaPath) : new SkillMeta();
            }
            catch (ManifestException e)
            {
                errors.Add($"{where}: {e.Message}");
                continue;
            }
            foreach (string key in meta.To ?? [])
                if (!skills.To.ContainsKey(key)) errors.Add($"{where}: to \"{key}\" is not a key of skills.to");
            if (meta.Roles is { } r && !r.Any(x => roles.Contains(x, StringComparer.OrdinalIgnoreCase))) continue;

            foreach ((string key, string destRoot) in destRoots)
            {
                if (meta.To is { } to && !to.Contains(key, StringComparer.Ordinal)) continue;
                string dest = destRoot + "/" + name;
                add(new SkillTarget(TargetIds.Make(TargetIds.Skill, dest), null, name, dir, host.Expand(dest)), where);
            }
        }
    }

    /// <summary>True if two tilde paths are the same, or one is a folder that contains the other.</summary>
    private static bool Overlap(string a, string b, StringComparer paths) =>
        paths.Equals(a, b) || Contains(a, b, paths) || Contains(b, a, paths);

    private static bool Contains(string folder, string path, StringComparer paths) =>
        path.Length > folder.Length + 1 && path[folder.Length] == '/' && paths.Equals(path[..folder.Length], folder);

    private static string? HomeTarget(string raw, string where, List<string> errors)
    {
        try
        {
            string dest = TildePath.Normalize(raw);
            if (string.Equals(dest, "~/.claude/CLAUDE.md", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{where}: ~/.claude/CLAUDE.md is the user's own file and is never a target");
                return null;
            }
            return dest;
        }
        catch (ManifestException e)
        {
            errors.Add($"{where}: {e.Message}");
            return null;
        }
    }

    private static string? InRepo(string repoDir, string raw, string where, List<string> errors)
    {
        try
        {
            return RepoPath.Resolve(repoDir, raw);
        }
        catch (ManifestException e)
        {
            errors.Add($"{where}: {e.Message}");
            return null;
        }
    }
}
