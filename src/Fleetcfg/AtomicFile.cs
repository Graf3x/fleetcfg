namespace Fleetcfg;

public static class AtomicFile
{
    /// <summary>
    /// Writes a temp file next to <paramref name="path"/>, flushes it to disk, then renames it over the target.
    /// On any failure the temp file is deleted, the target is left exactly as it was, and the exception propagates.
    /// Off Windows, the temp file gets the target's mode, or 0600 for a new file, so a rename never loosens permissions
    /// on a file that may hold secrets. Windows keeps the profile's inherited ACLs.
    /// </summary>
    public static void Write(string path, byte[] bytes)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, $"{Path.GetFileName(path)}.fleetcfg-{Environment.ProcessId}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            UnixFileMode mode = default;
            if (!OperatingSystem.IsWindows())
            {
                mode = File.Exists(path) ? File.GetUnixFileMode(path) : UnixFileMode.UserRead | UnixFileMode.UserWrite;
                options.UnixCreateMode = mode; // the umask can only narrow this
            }
            using (var fs = new FileStream(tmp, options))
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(fs.SafeFileHandle, mode); // exact, and covers a stale temp file
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
