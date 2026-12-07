using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Fleetcfg;

/// <summary>Runs "&lt;path&gt; --version". Injected so tests never start processes.</summary>
public interface IToolProbe
{
    /// <summary>stdout + stderr of "&lt;path&gt; --version", or null if it could not run within 10 s.</summary>
    string? VersionOutput(string path);
}

public sealed class ProcessToolProbe : IToolProbe
{
    public string? VersionOutput(string path)
    {
        try
        {
            var psi = new ProcessStartInfo(path, "--version")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process? p = Process.Start(psi);
            if (p is null) return null;
            // R15-3: the probe must never read the input that belongs to an exec workload.
            p.StandardInput.Close();
            Task<string> stdout = p.StandardOutput.ReadToEndAsync();
            Task<string> stderr = p.StandardError.ReadToEndAsync();
            // DECISIONS R7: every child has its own limit and is killed with its whole tree. The second wait covers a
            // grandchild that inherited the output pipes and keeps them open after the tool itself has exited.
            if (!p.WaitForExit(TimeSpan.FromSeconds(10)) || !Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(2)))
            {
                p.Kill(entireProcessTree: true);
                return null;
            }
            return stdout.Result + stderr.Result;
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Result of resolving a tool to a binary. SkipReason explains a null Path ("tool not found", "tool too old: ...").</summary>
public sealed record ToolResolution(string Name, string? Path, Version? Version, string? SkipReason)
{
    public bool IsResolved => Path is not null;
}

public sealed partial class ToolResolver(HostContext host, IReadOnlyDictionary<string, ToolSpec> specs, IToolProbe probe)
{
    private readonly Dictionary<string, ToolResolution> _resolved = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Version?> _versions = new(StringComparer.Ordinal);

    /// <summary>
    /// Candidates are tried in order. Within one candidate every match is probed and the highest version that meets
    /// minVersion wins. A tool with no tools.&lt;name&gt; entry uses the single candidate "PATH:&lt;name&gt;".
    /// Used by ensures (M5), which need a runnable binary.
    /// </summary>
    public ToolResolution Resolve(string tool)
    {
        if (_resolved.TryGetValue(tool, out ToolResolution? hit)) return hit;

        ToolSpec spec = specs.TryGetValue(tool, out ToolSpec? s) ? s : new ToolSpec { Candidates = [$"PATH:{tool}"] };
        Version? min = null;
        if (spec.MinVersion is not null)
            min = ParseVersion(spec.MinVersion)
                  ?? throw new ManifestException($"tools.{tool}.minVersion is not a version: {spec.MinVersion}");

        string? tooOld = null;
        foreach (string candidate in spec.Candidates)
        {
            ToolResolution? best = null;
            foreach (string path in Expand(candidate))
            {
                Version? v = VersionOf(path);
                if (min is not null && (v is null || v < min))
                {
                    tooOld ??= $"tool too old: {v?.ToString() ?? "unknown version"} at {path}";
                    continue;
                }
                if (best is null || (v ?? Zero) > (best.Version ?? Zero))
                    best = new ToolResolution(tool, path, v, null);
            }
            if (best is not null) return _resolved[tool] = best;
        }
        return _resolved[tool] = new ToolResolution(tool, null, null, tooOld ?? "tool not found");
    }

    /// <summary>
    /// What "when": {"tools": [...]} asks: the CLI is on PATH, or its config folder ~/.&lt;name&gt; exists.
    /// Never runs the tool. Ensures (M5) use the stricter <see cref="Resolve"/> on purpose.
    /// </summary>
    public bool IsPresent(string tool) =>
        FindOnPath(tool) is not null
        || Directory.Exists(Path.Combine(host.Home, "." + tool));

    /// <summary>"a{,.exe}" becomes "a" and "a.exe". Several groups multiply. No nesting.</summary>
    public static IEnumerable<string> ExpandBraces(string s)
    {
        int open = s.IndexOf('{');
        if (open < 0)
        {
            yield return s;
            yield break;
        }
        int close = s.IndexOf('}', open);
        if (close < 0) throw new ManifestException($"unclosed {{ in {s}");
        string head = s[..open];
        string tail = s[(close + 1)..];
        foreach (string alt in s[(open + 1)..close].Split(','))
            foreach (string rest in ExpandBraces(tail))
                yield return head + alt + rest;
    }

    public static Version? ParseVersion(string text)
    {
        Match m = VersionRx().Match(text);
        if (!m.Success) return null;
        int patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), patch);
    }

    private static readonly Version Zero = new(0, 0, 0);

    private IEnumerable<string> Expand(string candidate)
    {
        if (candidate.StartsWith("PATH:", StringComparison.Ordinal))
        {
            string? found = FindOnPath(candidate[5..]);
            if (found is not null) yield return found;
            yield break;
        }
        foreach (string pattern in ExpandBraces(candidate))
            foreach (string match in Glob(pattern))
                yield return match;
    }

    private IEnumerable<string> Glob(string pattern)
    {
        string root;
        string rest;
        if (pattern.StartsWith("~/", StringComparison.Ordinal))
        {
            root = host.Home;
            rest = pattern[2..];
        }
        else if (Path.IsPathRooted(pattern))
        {
            root = Path.GetPathRoot(pattern)!;
            rest = pattern[root.Length..];
        }
        else
        {
            throw new ManifestException($"tool candidate must start with ~/, PATH: or be absolute: {pattern}");
        }
        string[] segs = rest.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return Walk(root, segs, 0);
    }

    private static IEnumerable<string> Walk(string dir, string[] segs, int i)
    {
        if (i == segs.Length)
        {
            if (File.Exists(dir)) yield return dir;
            yield break;
        }
        string seg = segs[i];
        if (seg.Contains('*') || seg.Contains('?'))
        {
            if (!Directory.Exists(dir)) yield break;
            foreach (string entry in Directory.EnumerateFileSystemEntries(dir, seg))
                foreach (string hit in Walk(entry, segs, i + 1))
                    yield return hit;
        }
        else
        {
            foreach (string hit in Walk(Path.Combine(dir, seg), segs, i + 1))
                yield return hit;
        }
    }

    private string? FindOnPath(string name)
    {
        string[] exts = host.IsWindows ? [".exe", ".cmd", ".bat"] : [""];
        foreach (string dir in host.PathDirs)
            foreach (string ext in exts)
            {
                string p = Path.Combine(dir, name + ext);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    private Version? VersionOf(string path)
    {
        if (_versions.TryGetValue(path, out Version? v)) return v;
        string? output = probe.VersionOutput(path);
        return _versions[path] = output is null ? null : ParseVersion(output);
    }

    [GeneratedRegex(@"(\d+)\.(\d+)(?:\.(\d+))?")]
    private static partial Regex VersionRx();
}
