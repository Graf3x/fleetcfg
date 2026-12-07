using System.Text;

namespace Fleetcfg.Tests;

/// <summary>A throwaway folder with a fake home and a fake config repo. Deleted on Dispose.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "fleetcfg-tests", Guid.NewGuid().ToString("N"));
    public string Home => Path.Combine(Root, "home");
    public string Repo => Path.Combine(Root, "repo");

    public Sandbox()
    {
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Repo);
    }

    public HostContext Host(string os = "linux", string hostname = "testhost", params string[] pathDirs) =>
        new(Home, os, hostname, pathDirs);

    /// <summary>Writes a file under the repo ("fleetcfg.jsonc", "skills/a/SKILL.md", ...).</summary>
    public string RepoFile(string rel, string content) => Write(Path.Combine(Repo, Native(rel)), content);

    /// <summary>Writes a file under the fake home ("~/.claude/settings.json" or ".claude/settings.json").</summary>
    public string HomeFile(string rel, string content) => Write(HomePath(rel), content);

    public string HomePath(string rel) => Path.Combine(Home, Native(rel.StartsWith("~/") ? rel[2..] : rel));

    /// <summary>Test paths are written with "/"; the code under test returns OS separators.</summary>
    private static string Native(string rel) => rel.Replace('/', Path.DirectorySeparatorChar);

    public string ReadHome(string rel) => File.ReadAllText(HomePath(rel));

    public byte[] ReadHomeBytes(string rel) => File.ReadAllBytes(HomePath(rel));

    private static string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    public void Dispose()
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // best effort; temp folder
        }
    }
}

public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
