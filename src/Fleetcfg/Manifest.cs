using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fleetcfg;

public sealed class Manifest
{
    public AgentSection Agent { get; set; } = new();
    public string? Hub { get; set; }

    /// <summary>hostname to extra roles. Every host also has the "default" role.</summary>
    public Dictionary<string, string[]> Hosts { get; set; } = new();

    public Dictionary<string, ToolSpec> Tools { get; set; } = new();
    public List<FileSpec> Files { get; set; } = [];
    public SkillsSpec? Skills { get; set; }
    public List<MergeSpec> Merges { get; set; } = [];

    /// <summary>Parsed in M1 so the manifest validates; executed in M5.</summary>
    public List<EnsureSpec> Ensures { get; set; } = [];
}

/// <summary>Frozen bootstrap object. Keys are only ever added; unknown keys here are tolerated.</summary>
public sealed class AgentSection
{
    public string? Version { get; set; }
    public int Schema { get; set; } = 1;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class WhenSpec
{
    public string[]? Os { get; set; }
    public string[]? Roles { get; set; }
    public string[]? Hosts { get; set; }
    public string[]? Tools { get; set; }
}

public sealed class ToolSpec
{
    public string[] Candidates { get; set; } = [];
    public string? MinVersion { get; set; }
}

public sealed class FileSpec
{
    public string Src { get; set; } = "";
    public string Dest { get; set; } = "";
    public WhenSpec? When { get; set; }
}

public sealed class MergeSpec
{
    public string File { get; set; } = "";
    public string Fragment { get; set; } = "";
    public string? Validate { get; set; }
    public WhenSpec? When { get; set; }
}

public sealed class SkillsSpec
{
    public string Src { get; set; } = "skills";

    /// <summary>destination key (e.g. "claude") to a "~/..." folder.</summary>
    public Dictionary<string, string> To { get; set; } = new();
}

/// <summary>Optional skills/&lt;name&gt;/fleetcfg.skill.json.</summary>
public sealed class SkillMeta
{
    public string[]? To { get; set; }
    public string[]? Roles { get; set; }
}

public sealed class EnsureSpec
{
    public string Tool { get; set; } = "";
    public string[] Check { get; set; } = [];
    public string? Match { get; set; }
    public string[] Run { get; set; } = [];
    public string? Timeout { get; set; }
    public WhenSpec? When { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true)] // "files": null is a parse error, not a NullReferenceException later
[JsonSerializable(typeof(Manifest))]
[JsonSerializable(typeof(SkillMeta))]
internal sealed partial class ManifestJsonContext : JsonSerializerContext;
