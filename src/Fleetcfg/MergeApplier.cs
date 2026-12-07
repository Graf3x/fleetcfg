using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg;

public static class MergeApplier
{
    /// <summary>Message of a removal that changed the file (the engine turns it into "t3: restart pending" for T3).</summary>
    public const string KeysRemoved = "managed keys removed";

    /// <param name="replacesOwnedFile">
    /// The destination is a whole file fleetcfg owned until now: build the result from an empty object instead of its
    /// current content, and replace it in one write.
    /// </param>
    public static TargetResult Apply(MergeTarget t, ApplyContext c, bool replacesOwnedFile = false)
    {
        c.Next.Targets.TryGetValue(t.Id, out TargetState? recorded);
        JsonObject root = new();
        string? text = null;
        if (!replacesOwnedFile && !TryReadTarget(t.Dest, out root, out text, out string? error))
            return new TargetResult(t.Id, TargetStatus.Refused, error);

        JsonNode before = root.DeepClone();
        List<(string Pointer, JsonNode? Value)> leaves = JsonMerge.Leaves(t.Fragment);
        var current = leaves.Select(l => l.Pointer).ToList();
        var pruned = (recorded?.Leaves ?? []).Where(old => !current.Contains(old, StringComparer.Ordinal)).ToList();
        foreach (string old in pruned)
            JsonMerge.Remove(root, old);
        foreach ((string ptr, JsonNode? value) in leaves)
            JsonMerge.Set(root, ptr, value);

        if (t.Validate == T3SettingsValidator.Name)
        {
            IEnumerable<string> owned = (t.Fragment["mcpServers"] as JsonObject)?.Select(kv => kv.Key) ?? [];
            List<string> problems = T3SettingsValidator.Validate(root, owned);
            if (problems.Count > 0)
                return new TargetResult(t.Id, TargetStatus.Refused, "not written: " + string.Join("; ", problems));
        }

        var record = new TargetState { Kind = TargetIds.Merge, Leaves = current, Validate = t.Validate };
        if (JsonNode.DeepEquals(before, root))
        {
            c.Own(t.Id, record);
            return new TargetResult(t.Id, TargetStatus.Unchanged);
        }

        bool exists = text is not null || (replacesOwnedFile && File.Exists(t.Dest));
        var touched = current.Concat(pruned).Select(JsonMerge.TopKey).ToHashSet(StringComparer.Ordinal);
        byte[] bytes = JsonMerge.Serialize(root, text, touched);
        JsonMerge.ParseObject(Encoding.UTF8.GetString(bytes), t.Dest); // the candidate must parse before it replaces anything
        string? note = exists && recorded is null && !replacesOwnedFile ? c.TakeOver(t.Dest) : null;
        if (!c.DryRun) AtomicFile.Write(t.Dest, bytes);
        c.Own(t.Id, record);
        return new TargetResult(t.Id, exists ? TargetStatus.Updated : TargetStatus.Created, note);
    }

    public static TargetResult Remove(Removal r, ApplyContext c)
    {
        if (!TryReadTarget(r.Dest, out JsonObject root, out string? text, out string? error))
            return new TargetResult(r.Id, TargetStatus.Refused, error); // keep the record; retry next run
        string message = "already absent";
        if (text is not null)
        {
            JsonNode before = root.DeepClone();
            List<string> leaves = r.Recorded.Leaves ?? [];
            foreach (string ptr in leaves) JsonMerge.Remove(root, ptr);
            message = "nothing left to remove";
            if (!JsonNode.DeepEquals(before, root))
            {
                var touched = leaves.Select(JsonMerge.TopKey).ToHashSet(StringComparer.Ordinal);
                if (!c.DryRun) AtomicFile.Write(r.Dest, JsonMerge.Serialize(root, text, touched));
                message = KeysRemoved;
            }
        }
        c.Disown(r.Id);
        return new TargetResult(r.Id, TargetStatus.Removed, message);
    }

    /// <summary>text is null when the file doesn't exist.</summary>
    private static bool TryReadTarget(string path, out JsonObject root, out string? text, out string? error)
    {
        text = File.Exists(path) ? File.ReadAllText(path) : null;
        error = null;
        root = new JsonObject();
        if (text is null) return true;
        try
        {
            root = JsonMerge.ParseObject(text, path);
            return true;
        }
        catch (JsonException e)
        {
            error = $"target is not strict JSON, not written: {e.Message}";
            return false;
        }
    }
}
