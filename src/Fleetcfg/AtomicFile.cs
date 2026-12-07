namespace Fleetcfg;

public static class AtomicFile
{
    /// <summary>
    /// Writes a temp file next to <paramref name="path"/>, flushes it to disk, then renames it over the target.
    /// On any failure the temp file is deleted, the target is left exactly as it was, and the exception propagates.
    /// </summary>
    public static void Write(string path, byte[] bytes)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, $"{Path.GetFileName(path)}.fleetcfg-{Environment.ProcessId}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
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
