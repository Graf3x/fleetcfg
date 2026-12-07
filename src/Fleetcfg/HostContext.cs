namespace Fleetcfg;

/// <summary>Everything the engine needs to know about the machine. Tests build one by hand.</summary>
public sealed record HostContext(string Home, string Os, string Hostname, IReadOnlyList<string> PathDirs)
{
    public bool IsWindows => Os == "windows";

    /// <summary>How paths and target ids compare on this host: ignoring case on Windows, exactly on Linux.</summary>
    public StringComparer PathComparer => IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>~/.fleetcfg under this home.</summary>
    public string StateDir => Path.Combine(Home, ".fleetcfg");

    public static HostContext Detect(string? homeOverride = null)
    {
        string home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string os = OperatingSystem.IsWindows() ? "windows" : "linux";
        string host = Environment.MachineName.ToLowerInvariant();
        int dot = host.IndexOf('.');
        if (dot > 0) host = host[..dot];
        string[] path = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return new HostContext(Path.GetFullPath(home), os, host, path);
    }

    /// <summary>"~/a/b" becomes "&lt;Home&gt;/a/b". Throws ManifestException for any other form.</summary>
    public string Expand(string tildePath) =>
        RepoPath.Contained(Home, Path.Combine(Home, TildePath.Relative(tildePath)), tildePath);
}
