using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Fleetcfg;

/// <summary>Written as camelCase strings ("unchanged", "refused") in state.json and in the /v1/sync body.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<TargetStatus>))]
public enum TargetStatus { Unchanged, Created, Updated, Removed, Skipped, Refused, Failed }

/// <summary>AOT-safe string enum converter with camelCase names. Put it on any enum that goes into JSON.</summary>
public sealed class CamelCaseEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase)
    where TEnum : struct, Enum;

/// <summary>What happened to one target in one run.</summary>
public sealed record TargetResult(string Id, TargetStatus Status, string? Message = null);

/// <summary>When an ensure last passed its check, and at which commit.</summary>
public sealed class EnsureState
{
    public string Sha { get; set; } = "";
    public DateTimeOffset VerifiedAt { get; set; }
}

/// <summary>What fleetcfg remembers about a target it owns.</summary>
public sealed class TargetState
{
    /// <summary>"file", "merge" or "skill".</summary>
    public string Kind { get; set; } = "";

    /// <summary>For merges: JSON Pointers of the leaves written last time, used to prune.</summary>
    public List<string>? Leaves { get; set; }

    /// <summary>For merges: the validator ("t3-settings") so a removal can report a pending T3 restart.</summary>
    public string? Validate { get; set; }
}

/// <summary>~/.fleetcfg/state.json. A supervising older agent preserves fields written by the candidate.</summary>
public sealed class State
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalFields { get; set; }

    public string? Commit { get; set; }
    public string? LastGoodSha { get; set; }
    public string? PreviousGoodSha { get; set; }
    public string? AttemptedSha { get; set; }
    public string? RunNote { get; set; }
    public List<string> OwnedEnvNames { get; set; } = [];
    public DateTimeOffset? RestartInputChangedAt { get; set; }
    public DateTimeOffset? ObservedEnvWrite { get; set; }
    public string? FailedPin { get; set; }
    // Only runs of this exact version can consume its previous image for rollback.
    public string? TrialVersion { get; set; }
    public bool TrialPending { get; set; }
    public int BinaryStrikes { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }

    /// <summary>Owned targets, keyed by target id ("file:~/...", "merge:~/...", "skill:~/...").</summary>
    public Dictionary<string, TargetState> Targets { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Last successful verification of each ensure, keyed by ensure id. A failed ensure has no entry, so the
    /// next run tries it again.</summary>
    public Dictionary<string, EnsureState> Ensures { get; set; } = new(StringComparer.Ordinal);

    public List<TargetResult> Results { get; set; } = [];
    public List<string> Pending { get; set; } = [];

    /// <summary>Records Load dropped as invalid, as "skipped" results for the report. Never written.</summary>
    [JsonIgnore]
    public List<TargetResult> Dropped { get; set; } = [];
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(State))]
internal sealed partial class StateJsonContext : JsonSerializerContext;

public static class StateStore
{
    public static string PathFor(HostContext host) => Path.Combine(host.StateDir, "state.json");

    /// <summary>
    /// Missing or unreadable state means "fleetcfg owns nothing yet". Target records are read one at a time, so a
    /// record that doesn't deserialize is dropped (and noted) without losing the rest of the ledger.
    /// </summary>
    public static State Load(HostContext host)
    {
        string path = PathFor(host);
        if (!File.Exists(path)) return new State();
        try
        {
            if (JsonNode.Parse(File.ReadAllBytes(path), documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false })
                is not JsonObject root) return new State();
            JsonNode? records = root["targets"];
            root.Remove("targets");
            State state = root.Deserialize(StateJsonContext.Default.State) ?? new State();
            var unreadable = new List<TargetResult>();
            foreach ((string id, JsonNode? record) in records as JsonObject ?? [])
            {
                try
                {
                    state.Targets[id] = record?.Deserialize(StateJsonContext.Default.TargetState)!; // null: ForHost drops it
                }
                catch (JsonException e)
                {
                    unreadable.Add(new TargetResult(id, TargetStatus.Skipped, $"ignored invalid state.json record: {e.Message}"));
                }
            }
            state = ForHost(state, host);
            state.Dropped.AddRange(unreadable);
            return state;
        }
        catch (JsonException)
        {
            return new State();
        }
    }

    /// <summary>Deep copy through JSON, so properties added by later milestones are carried along automatically.</summary>
    public static State Clone(State state) =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(state, StateJsonContext.Default.State), StateJsonContext.Default.State)!;

    /// <summary>
    /// Re-keys Targets with the host's path comparer (ignoring case on Windows) and drops records a hand-edited or
    /// damaged file may contain: null, a bad id or kind, an unsafe destination, or a leaf that isn't a JSON Pointer.
    /// A dropped record is noted in Dropped and has no authority to prune anything. If two ids differ only by case on
    /// Windows, the first one wins.
    /// </summary>
    internal static State ForHost(State state, HostContext host)
    {
        var targets = new Dictionary<string, TargetState>(host.PathComparer);
        state.Dropped = [];
        foreach ((string id, TargetState? t) in state.Targets)
        {
            if (Invalid(id, t) is { } why)
                state.Dropped.Add(new TargetResult(id, TargetStatus.Skipped, $"ignored invalid state.json record: {why}"));
            else
                targets.TryAdd(id, t!);
        }
        state.Targets = targets;
        state.Results = [.. state.Results.Where(r => r is not null)];
        state.Pending = [.. state.Pending.Where(p => p is not null)];
        return state;
    }

    private static string? Invalid(string id, TargetState? t)
    {
        if (t is null) return "the record is null";
        int colon = id.IndexOf(':');
        if (colon <= 0) return "not a target id";
        string kind = id[..colon], tilde = id[(colon + 1)..];
        if (kind is not (TargetIds.File or TargetIds.Merge or TargetIds.Skill)) return $"unknown kind \"{kind}\"";
        if (t.Kind != kind) return $"kind \"{t.Kind}\" doesn't match the id";
        try
        {
            if (TildePath.Normalize(tilde) != tilde) return "the destination is not a normalized ~/ path";
        }
        catch (ManifestException)
        {
            return "the destination is not a safe ~/ path";
        }
        if (t.Leaves?.Any(l => l is null || l.Length < 2 || l[0] != '/') == true) return "a leaf is null or not a JSON Pointer";
        return null;
    }

    public static void Save(HostContext host, State state) =>
        AtomicFile.Write(PathFor(host), JsonSerializer.SerializeToUtf8Bytes(state, StateJsonContext.Default.State));
}
