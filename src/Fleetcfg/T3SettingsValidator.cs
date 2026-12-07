using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fleetcfg;

/// <summary>Consumer check for ~/.t3/userdata/settings.json. T3 silently runs on defaults if this file is bad.</summary>
public static partial class T3SettingsValidator
{
    public const string Name = "t3-settings";

    /// <summary>T3's settings file. Any write that changes it needs a T3 restart, whatever kind of target made it.</summary>
    public const string SettingsFile = "~/.t3/userdata/settings.json";

    private static readonly string[] Reserved = ["t3-code", "t3-code-direct"];

    /// <summary>
    /// Checks only the mcpServers entries fleetcfg owns (the names in the fragment). Entries T3 or the user
    /// added, including redacted ones, are left alone. Returns an empty list when valid.
    /// </summary>
    public static List<string> Validate(JsonObject settings, IEnumerable<string> ownedServers)
    {
        var errors = new List<string>();
        JsonObject? servers = settings["mcpServers"] as JsonObject;
        foreach (string name in ownedServers)
        {
            string at = $"mcpServers.{name}";
            if (!ServerNameRx().IsMatch(name) || name.Length > 48 || Reserved.Contains(name))
                errors.Add($"{at}: name must match ^[a-z][a-z0-9_-]*$, be at most 48 characters and not be t3-code or t3-code-direct");
            if (servers?[name] is not JsonObject server)
            {
                errors.Add($"{at}: must be an object");
                continue;
            }
            if (server["transport"] is not JsonObject t)
            {
                errors.Add($"{at}.transport: must be an object");
                continue;
            }
            switch (Str(t["type"]))
            {
                case "stdio":
                    if (string.IsNullOrEmpty(Str(t["command"]))) errors.Add($"{at}.transport.command: required for stdio");
                    if (t["args"] is not null and not JsonArray) errors.Add($"{at}.transport.args: must be an array");
                    else if (t["args"] is JsonArray args && args.Any(a => a is not JsonValue v || v.GetValueKind() != JsonValueKind.String))
                        errors.Add($"{at}.transport.args: every arg must be a string");
                    CheckEntries(t["env"], $"{at}.transport.env", errors);
                    break;
                case "http":
                    if (string.IsNullOrEmpty(Str(t["url"]))) errors.Add($"{at}.transport.url: required for http");
                    CheckEntries(t["headers"], $"{at}.transport.headers", errors);
                    break;
                default:
                    errors.Add($"{at}.transport.type: must be \"stdio\" or \"http\"");
                    break;
            }
            // Present means checked, including an explicit null.
            if (t["oauth"] is JsonObject oauth && oauth.TryGetPropertyValue("clientSecret", out JsonNode? secret) && !IsWholeReference(Str(secret)))
                errors.Add($"{at}.transport.oauth.clientSecret: must be exactly one ${{NAME}} reference, with no other text (R1)");
        }
        return errors;
    }

    /// <summary>True if the value contains at least one ${NAME}, ${env:NAME} or ${NAME:-default} reference.</summary>
    public static bool IsReference(string? value) => value is not null && SecretScan.ReferenceRx().IsMatch(value);

    /// <summary>True if the whole value is one reference: "${NAME}" passes, "x${NAME}" and "${A}${B}" don't.</summary>
    private static bool IsWholeReference(string? value) =>
        value is not null && SecretScan.ReferenceRx().Match(value) is { Success: true } m && m.Index == 0 && m.Length == value.Length;

    private static void CheckEntries(JsonNode? node, string at, List<string> errors)
    {
        if (node is null) return;
        if (node is not JsonArray items)
        {
            errors.Add($"{at}: must be an array of {{name, value, sensitive}} (the map shape is not allowed)");
            return;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            string item = $"{at}[{i}]";
            if (items[i] is not JsonObject e)
            {
                errors.Add($"{item}: must be an object");
                continue;
            }
            string? name = Str(e["name"]);
            if (string.IsNullOrEmpty(name)) errors.Add($"{item}.name: required");
            else if (!seen.Add(name)) errors.Add($"{item}.name: duplicate \"{name}\"");
            // A ${NAME} reference, or a plain literal such as NODE_ENV=production; never a secret-looking literal.
            string? value = Str(e["value"]);
            if (value is null)
                errors.Add($"{item}.value: must be a string");
            else if (!IsReference(value) && SecretScan.LooksLikeSecret(value))
                errors.Add($"{item}.value: looks like a literal secret; use a ${{NAME}} reference");
            if (e["sensitive"] is not JsonValue s || s.GetValueKind() != JsonValueKind.False)
                errors.Add($"{item}.sensitive: must be false (true makes T3 move the reference into its secret store)");
        }
    }

    private static string? Str(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    [GeneratedRegex("^[a-z][a-z0-9_-]*$")]
    private static partial Regex ServerNameRx();
}
