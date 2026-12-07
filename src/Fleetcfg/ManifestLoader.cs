using System.Text.Json;

namespace Fleetcfg;

/// <summary>agent.schema is newer than this binary understands. The caller should self-update to Agent.Version (M3).</summary>
public sealed class SchemaTooNewException(AgentSection agent)
    : ManifestException($"needs-upgrade: manifest schema {agent.Schema} is newer than supported {ManifestLoader.SupportedSchema} (agent.version {agent.Version ?? "unset"})")
{
    public AgentSection Agent { get; } = agent;
}

public static class ManifestLoader
{
    public const string FileName = "fleetcfg.jsonc";
    public const int SupportedSchema = 1;

    private static readonly JsonDocumentOptions Lenient = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads only the "agent" object. Works even when the rest of the manifest is invalid or newer.</summary>
    public static AgentSection ReadAgent(string repoDir)
    {
        string text = ReadText(repoDir);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text, Lenient);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("agent", out JsonElement a)
                || a.ValueKind != JsonValueKind.Object)
                throw new ManifestException($"{FileName}: missing \"agent\" object");
            var agent = new AgentSection();
            if (a.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.String)
                agent.Version = v.GetString();
            if (a.TryGetProperty("schema", out JsonElement s))
            {
                if (s.ValueKind != JsonValueKind.Number || !s.TryGetInt32(out int n) || n < 1)
                    throw new ManifestException($"{FileName}: agent.schema must be a positive integer");
                agent.Schema = n;
            }
            return agent;
        }
        catch (JsonException e)
        {
            throw new ManifestException($"{FileName}: {e.Message}");
        }
    }

    /// <summary>Schema gate first, then the full strict parse. Throws SchemaTooNewException or ManifestException.</summary>
    public static Manifest Load(string repoDir)
    {
        AgentSection agent = ReadAgent(repoDir);
        if (agent.Schema > SupportedSchema) throw new SchemaTooNewException(agent);

        Manifest? m;
        try
        {
            m = JsonSerializer.Deserialize(ReadText(repoDir), ManifestJsonContext.Default.Manifest);
        }
        catch (JsonException e)
        {
            throw new ManifestException($"{FileName}: {e.Message}");
        }
        if (m is null) throw new ManifestException($"{FileName}: empty manifest");
        Validate(m);
        return m;
    }

    internal static SkillMeta ReadSkillMeta(string path)
    {
        try
        {
            SkillMeta meta = JsonSerializer.Deserialize(File.ReadAllText(path), ManifestJsonContext.Default.SkillMeta) ?? new SkillMeta();
            var errors = new List<string>();
            NoNulls(meta.To, "to", errors);
            NoNulls(meta.Roles, "roles", errors);
            if (errors.Count > 0) throw new ManifestException($"{path}: {string.Join("; ", errors)}");
            return meta;
        }
        catch (JsonException e)
        {
            throw new ManifestException($"{path}: {e.Message}");
        }
    }

    private static string ReadText(string repoDir)
    {
        string path = Path.Combine(repoDir, FileName);
        if (!File.Exists(path)) throw new ManifestException($"{FileName} not found in {repoDir}");
        return File.ReadAllText(path);
    }

    private static void Validate(Manifest m)
    {
        // Typed properties can't be null (RespectNullableAnnotations); array items and dictionary values can.
        var errors = new List<string>();
        foreach ((string host, string[]? roles) in m.Hosts)
        {
            if (roles is null) errors.Add($"hosts.{host} must be an array of roles");
            else NoNulls(roles, $"hosts.{host}", errors);
        }
        foreach ((string name, ToolSpec? tool) in m.Tools)
        {
            if (tool is null) errors.Add($"tools.{name} must be an object");
            else NoNulls(tool.Candidates, $"tools.{name}.candidates", errors);
        }
        for (int i = 0; i < m.Files.Count; i++)
        {
            if (m.Files[i] is not { } f)
            {
                errors.Add($"files[{i}] must be an object");
                continue;
            }
            if (f.Src.Length == 0) errors.Add($"files[{i}].src is required");
            if (f.Dest.Length == 0) errors.Add($"files[{i}].dest is required");
            CheckWhen(f.When, $"files[{i}]", errors);
        }
        for (int i = 0; i < m.Merges.Count; i++)
        {
            if (m.Merges[i] is not { } mg)
            {
                errors.Add($"merges[{i}] must be an object");
                continue;
            }
            if (mg.File.Length == 0) errors.Add($"merges[{i}].file is required");
            if (mg.Fragment.Length == 0) errors.Add($"merges[{i}].fragment is required");
            if (mg.Validate is not null && mg.Validate != T3SettingsValidator.Name)
                errors.Add($"merges[{i}].validate must be \"{T3SettingsValidator.Name}\" or absent");
            CheckWhen(mg.When, $"merges[{i}]", errors);
        }
        for (int i = 0; i < m.Ensures.Count; i++)
        {
            if (m.Ensures[i] is not { } e)
            {
                errors.Add($"ensures[{i}] must be an object");
                continue;
            }
            NoNulls(e.Check, $"ensures[{i}].check", errors);
            NoNulls(e.Run, $"ensures[{i}].run", errors);
            if (e.Check.Length == 0 || string.IsNullOrWhiteSpace(e.Check[0]))
                errors.Add($"ensures[{i}].check must start with a program");
            if (e.Run.Length > 0 && string.IsNullOrWhiteSpace(e.Run[0]))
                errors.Add($"ensures[{i}].run must start with a program");
            if (!EnsureRunner.TryTimeout(e.Timeout, out _))
                errors.Add($"ensures[{i}].timeout must be a duration from 1s to 1h, such as \"2m\"");
            CheckWhen(e.When, $"ensures[{i}]", errors);
        }
        if (m.Skills is { } skills)
            foreach ((string key, string? to) in skills.To)
                if (to is null) errors.Add($"skills.to.{key} must be a ~/ path");
        if (m.Skills is { To.Count: 0 }) errors.Add("skills.to must name at least one destination");
        // The manifest's hub is authoritative (moving the hub is a push), so a typo must not reach the hosts.
        if (m.Hub is not null
            && !(Uri.TryCreate(m.Hub, UriKind.Absolute, out Uri? hub) && (hub.Scheme == Uri.UriSchemeHttps || hub.Scheme == Uri.UriSchemeHttp)))
            errors.Add("hub must be an absolute http or https URL");
        if (errors.Count > 0) throw new CommitInvalidException(errors);
    }

    private static void CheckWhen(WhenSpec? when, string where, List<string> errors)
    {
        if (when is null) return;
        NoNulls(when.Os, $"{where}.when.os", errors);
        NoNulls(when.Roles, $"{where}.when.roles", errors);
        NoNulls(when.Hosts, $"{where}.when.hosts", errors);
        NoNulls(when.Tools, $"{where}.when.tools", errors);
    }

    private static void NoNulls(IEnumerable<string?>? items, string where, List<string> errors)
    {
        if (items is not null && items.Any(x => x is null)) errors.Add($"{where} must not contain null");
    }
}
