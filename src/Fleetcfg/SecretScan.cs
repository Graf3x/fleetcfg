using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fleetcfg;

/// <summary>Commit-level checks that keep secrets out of the (public) config repo.</summary>
public static partial class SecretScan
{
    /// <summary>
    /// Errors for one fragment. ${...} is allowed only when allowReferences is true (the T3 fragment).
    /// Any string that looks like a real token fails everywhere.
    /// </summary>
    public static List<string> Check(JsonNode fragment, string fragmentName, bool allowReferences)
    {
        var errors = new List<string>();
        foreach ((string path, string value) in Strings(fragment, ""))
        {
            if (!allowReferences && value.Contains("${", StringComparison.Ordinal))
                errors.Add($"{fragmentName}{path}: ${{...}} references are only allowed in a fragment with \"validate\": \"t3-settings\"");
            if (LooksLikeSecret(value))
                errors.Add($"{fragmentName}{path}: looks like a literal secret; reference it as ${{NAME}} in the T3 fragment instead");
        }
        return errors;
    }

    /// <summary>True if the string contains something shaped like a real token or private key.</summary>
    public static bool LooksLikeSecret(string value) => SecretLikeRx().IsMatch(value);

    /// <summary>Distinct secret names referenced by ${NAME}, ${env:NAME} or ${NAME:-default}, sorted.</summary>
    public static SortedSet<string> ReferencedNames(JsonNode fragment)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach ((_, string value) in Strings(fragment, ""))
            foreach (Match m in ReferenceRx().Matches(value))
                names.Add(m.Groups["name"].Value);
        return names;
    }

    private static IEnumerable<(string Path, string Value)> Strings(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject o:
                foreach ((string k, JsonNode? v) in o)
                    foreach (var s in Strings(v, $"{path}.{k}"))
                        yield return s;
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                    foreach (var s in Strings(a[i], $"{path}[{i}]"))
                        yield return s;
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                yield return (path, v.GetValue<string>());
                break;
        }
    }

    [GeneratedRegex(@"\$\{(?:env:)?(?<name>[A-Za-z_][A-Za-z0-9_]*)(?::-[^}]*)?\}")]
    internal static partial Regex ReferenceRx();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|sk-[A-Za-z0-9_-]{20,}|xox[abposr]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16}|glpat-[A-Za-z0-9_-]{20,})|-----BEGIN [A-Z ]*PRIVATE KEY-----")]
    private static partial Regex SecretLikeRx();
}
