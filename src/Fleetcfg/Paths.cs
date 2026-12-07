namespace Fleetcfg;

/// <summary>Paths in the manifest that point into the user's home: always "~/...".</summary>
public static class TildePath
{
    /// <summary>Returns the part after "~/" using the OS separator. Rejects anything outside home.</summary>
    public static string Relative(string tildePath)
    {
        string p = tildePath.Replace('\\', '/');
        if (!p.StartsWith("~/", StringComparison.Ordinal))
            throw new ManifestException($"path must start with ~/: {tildePath}");
        string[] segs = p[2..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0)
            throw new ManifestException($"path must name something under ~/: {tildePath}");
        if (segs.Any(s => s is "." or ".."))
            throw new ManifestException($"path must not contain . or .. segments: {tildePath}");
        if (segs.Any(s => s.Contains(':')))
            throw new ManifestException($"path must not contain ':' (a Windows drive or stream would leave home): {tildePath}");
        return Path.Combine(segs);
    }

    /// <summary>Canonical spelling used in target ids: "~/" plus forward slashes, no doubled or trailing slash.</summary>
    public static string Normalize(string tildePath) =>
        "~/" + Relative(tildePath).Replace(Path.DirectorySeparatorChar, '/');
}

/// <summary>Paths in the manifest that point into the config repo snapshot.</summary>
public static class RepoPath
{
    public static string Resolve(string repoDir, string relative)
    {
        string p = relative.Replace('\\', '/');
        if (p.Length == 0 || p.StartsWith('/') || Path.IsPathRooted(relative))
            throw new ManifestException($"repo path must be relative: {relative}");
        string[] segs = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Any(s => s is "." or ".."))
            throw new ManifestException($"repo path must not contain . or .. segments: {relative}");
        if (segs.Any(s => s.Contains(':')))
            throw new ManifestException($"repo path must not contain ':': {relative}");
        return Contained(repoDir, Path.Combine([repoDir, .. segs]), relative);
    }

    /// <summary>Final check on the combined path: after normalization it must still be under root.</summary>
    internal static string Contained(string root, string combined, string original)
    {
        string full = Path.GetFullPath(combined);
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(prefix, cmp))
            throw new ManifestException($"path leaves its root folder: {original}");
        return combined;
    }
}
