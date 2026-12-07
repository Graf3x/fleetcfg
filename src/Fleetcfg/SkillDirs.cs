using System.Globalization;

namespace Fleetcfg;

/// <summary>Whole-folder operations for skills.</summary>
public static class SkillDirs
{
    /// <summary>Marker file in every folder fleetcfg created. Only marked folders are ever deleted.</summary>
    public const string Marker = ".fleetcfg";

    /// <summary>Optional per-skill settings in the repo; never copied to the host.</summary>
    public const string MetaFile = "fleetcfg.skill.json";

    private const string MarkerText = "Managed by fleetcfg. Local edits are overwritten; delete this folder from the config repo instead.\n";

    public static bool IsManaged(string dir) => File.Exists(Path.Combine(dir, Marker));

    /// <summary>
    /// Copies every regular file under src into dest (created if needed). Symbolic links and junctions are skipped,
    /// never followed. Files for which include(relPath) is false are skipped.
    /// </summary>
    public static void CopyTree(string src, string dest, Func<string, bool>? include = null)
    {
        Directory.CreateDirectory(dest);
        foreach (string file in RegularFiles(src))
        {
            string rel = Path.GetRelativePath(src, file);
            if (include is not null && !include(rel)) continue;
            string to = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to, overwrite: true);
        }
    }

    /// <summary>True if dest holds exactly the skill's content files, byte for byte (marker and meta file ignored).</summary>
    public static bool SameContent(string src, string dest)
    {
        Dictionary<string, string> a = ContentFiles(src);
        Dictionary<string, string> b = ContentFiles(dest);
        if (a.Count != b.Count) return false;
        foreach ((string rel, string path) in a)
        {
            if (!b.TryGetValue(rel, out string? other)) return false;
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(other))) return false;
        }
        return true;
    }

    /// <summary>
    /// Builds the new folder beside dest, then swaps it in with two renames. If the swap fails, the old folder is
    /// put back and the exception propagates. With backupTo, the old folder is moved there intact (a takeover)
    /// instead of being deleted; nothing is moved until the new folder is fully staged.
    /// </summary>
    public static void Replace(string src, string dest, string? backupTo = null)
    {
        string parent = Path.GetDirectoryName(dest)!;
        string name = Path.GetFileName(dest);
        string pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        string tmp = Path.Combine(parent, $".{name}.fleetcfg-new-{pid}");
        string old = Path.Combine(parent, $".{name}.fleetcfg-old-{pid}");
        Directory.CreateDirectory(parent);
        DeleteTree(tmp);
        DeleteTree(old);
        try
        {
            CopyTree(src, tmp, IsContent);
            File.WriteAllText(Path.Combine(tmp, Marker), MarkerText);
            if (Directory.Exists(dest))
            {
                string aside = backupTo ?? old;
                Directory.Move(dest, aside);
                try
                {
                    Directory.Move(tmp, dest);
                }
                catch
                {
                    Directory.Move(aside, dest);
                    throw;
                }
                if (backupTo is null) DeleteTree(old);
            }
            else
            {
                Directory.Move(tmp, dest);
            }
        }
        finally
        {
            DeleteTree(tmp);
        }
    }

    /// <summary>
    /// Deletes a folder tree. A symbolic link or junction inside it is removed as a link: what it points to is
    /// never entered, and its attributes are never changed. The marker file goes last, so a delete that fails partway
    /// leaves a folder that is still marked, and the next run's removal retries it instead of skipping it as unmanaged.
    /// </summary>
    public static void DeleteTree(string dir)
    {
        var root = new DirectoryInfo(dir);
        if (!root.Exists) return;
        if (root.LinkTarget is not null)
        {
            DeleteLink(root);
            return;
        }
        foreach (FileSystemInfo entry in root.EnumerateFileSystemInfos().OrderBy(e => e.Name == Marker))
        {
            if (entry.LinkTarget is not null)
            {
                DeleteLink(entry);
            }
            else if (entry is DirectoryInfo sub)
            {
                DeleteTree(sub.FullName);
            }
            else
            {
                entry.Attributes = FileAttributes.Normal; // read-only files would refuse deletion
                entry.Delete();
            }
        }
        root.Attributes = FileAttributes.Directory;
        root.Delete();
    }

    private static void DeleteLink(FileSystemInfo link)
    {
        // A link to a folder is a directory entry on Windows and a plain file entry on Linux.
        if (link is DirectoryInfo && OperatingSystem.IsWindows()) Directory.Delete(link.FullName);
        else File.Delete(link.FullName);
    }

    /// <summary>Regular files under dir, recursing only into real folders (links are neither listed nor followed).</summary>
    private static IEnumerable<string> RegularFiles(string dir)
    {
        foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null) continue;
            if (entry is DirectoryInfo sub)
                foreach (string f in RegularFiles(sub.FullName)) yield return f;
            else
                yield return entry.FullName;
        }
    }

    private static bool IsContent(string rel) => rel != Marker && rel != MetaFile;

    private static Dictionary<string, string> ContentFiles(string dir) =>
        RegularFiles(dir)
            .Select(f => (Rel: Path.GetRelativePath(dir, f), Path: f))
            .Where(x => IsContent(x.Rel))
            .ToDictionary(x => x.Rel.Replace('\\', '/'), x => x.Path, StringComparer.Ordinal);
}

/// <summary>One run's backup folder: ~/.fleetcfg/backups/&lt;yyyyMMdd-HHmmss&gt;/&lt;path relative to home&gt;.</summary>
public sealed class Backups(HostContext host, DateTimeOffset now)
{
    public string Root { get; } = Path.Combine(
        host.StateDir, "backups", now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

    /// <summary>
    /// Backs up a file or folder under home and returns where it went. A file is copied (a merge still edits it in
    /// place). A folder is moved intact, links and empty folders included, because the caller replaces it anyway.
    /// </summary>
    public string Save(string absPath)
    {
        string dest = PathFor(absPath);
        if (File.Exists(absPath))
            File.Copy(absPath, dest, overwrite: true);
        else if (Directory.Exists(absPath))
            Directory.Move(absPath, dest);
        return dest;
    }

    /// <summary>Where absPath goes in the backup folder. Creates the parent folder, not the path itself.</summary>
    public string PathFor(string absPath)
    {
        string dest = Path.Combine(Root, Path.GetRelativePath(host.Home, absPath));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        return dest;
    }
}
