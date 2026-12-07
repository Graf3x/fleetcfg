namespace Fleetcfg;

/// <summary>
/// Evaluates "when". Every field that is present must match; within a field any listed value matches (any-of).
/// An empty list matches nothing. A missing "when" always matches.
/// </summary>
public sealed class WhenEvaluator(HostContext host, IReadOnlyList<string> roles, ToolResolver tools)
{
    /// <summary>Null when the target applies to this host; otherwise a short reason it doesn't.</summary>
    public string? WhyNot(WhenSpec? when)
    {
        if (when is null) return null;
        if (when.Os is { } os && !os.Contains(host.Os, StringComparer.OrdinalIgnoreCase))
            return $"when.os: this host is {host.Os}";
        if (when.Hosts is { } hosts && !hosts.Contains(host.Hostname, StringComparer.OrdinalIgnoreCase))
            return $"when.hosts: this host is {host.Hostname}";
        if (when.Roles is { } rs && !rs.Any(r => roles.Contains(r, StringComparer.OrdinalIgnoreCase)))
            return $"when.roles: this host has {string.Join(",", roles)}";
        if (when.Tools is { } ts && !ts.Any(tools.IsPresent))
            return $"when.tools: none of {string.Join(",", ts)} found";
        return null;
    }

    /// <summary>"default" plus the manifest's hosts entry for this hostname (case-insensitive).</summary>
    public static IReadOnlyList<string> RolesFor(Manifest m, HostContext host)
    {
        var roles = new List<string> { "default" };
        foreach ((string name, string[] extra) in m.Hosts)
            if (string.Equals(name, host.Hostname, StringComparison.OrdinalIgnoreCase))
                roles.AddRange(extra.Where(r => !roles.Contains(r, StringComparer.OrdinalIgnoreCase)));
        return roles;
    }
}
