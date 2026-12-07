using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;

namespace Fleetcfg;

internal sealed record Snapshot(string Sha, string Directory, bool Stale = false, SnapshotException? Rejection = null);
internal sealed class SnapshotException(string message, Exception cause, string? rejectedSha = null) : Exception(message, cause)
{
    internal string? RejectedSha { get; } = rejectedSha;
}

internal sealed class SnapshotCache(HttpClient http, Uri repository, string root)
{
    public const string DefaultRepository = "https://git.int.graf3x.com/grafex/agent-config";
    internal static bool IsSha(string? s) => s is { Length: 40 or 64 } && s.All(char.IsAsciiHexDigit);

    internal bool IsCached(string? sha) => IsSha(sha) && File.Exists(Path.Combine(root, sha!, ManifestLoader.FileName));

    public async Task<Snapshot> FetchAsync(string? fallback, CancellationToken ct = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        try
        {
            var branch = new Uri(repository, "/api/v1/repos" + repository.AbsolutePath.TrimEnd('/') + "/branches/main");
            using var head = JsonDocument.Parse(await http.GetByteArrayAsync(branch, deadline.Token));
            if (head.RootElement.ValueKind != JsonValueKind.Object ||
                !head.RootElement.TryGetProperty("commit", out var commit) || commit.ValueKind != JsonValueKind.Object ||
                !commit.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || !IsSha(id.GetString()))
                throw new InvalidDataException("Forgejo returned an invalid commit ID");
            string sha = id.GetString()!.ToLowerInvariant();
            string dest = Path.Combine(root, sha);
            if (!File.Exists(Path.Combine(dest, ManifestLoader.FileName)))
            {
                Directory.CreateDirectory(root);
                string stage = Directory.CreateDirectory(Path.Combine(root, ".stage-" + Guid.NewGuid().ToString("N"))).FullName;
                try
                {
                    var archive = new Uri(repository, repository.AbsolutePath.TrimEnd('/') + "/archive/" + sha + ".tar.gz");
                    byte[] data = await http.GetByteArrayAsync(archive, deadline.Token);
                    try { await Extract(data, stage, deadline.Token); }
                    catch (Exception e) when (e is InvalidDataException or IOException or FormatException or
                        OverflowException or ArgumentException or UnauthorizedAccessException)
                    {
                        throw new SnapshotException($"Archive for {sha} rejected: {e.Message}", e, sha);
                    }
                    Directory.Move(stage, dest);
                }
                finally
                {
                    if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
                }
            }
            return new Snapshot(sha, dest);
        }
        catch (SnapshotException rejection) when (IsCached(fallback) && !ct.IsCancellationRequested)
        {
            return new Snapshot(fallback!, Path.Combine(root, fallback!), Stale: true, Rejection: rejection);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            if (IsCached(fallback))
                return new Snapshot(fallback!, Path.Combine(root, fallback!), Stale: true);
            throw new SnapshotException("Config snapshot unavailable: " + ex.Message, ex);
        }
    }

    private static async Task Extract(byte[] bytes, string stage, CancellationToken ct)
    {
        if (bytes.Length < 18) throw new InvalidDataException("Incomplete gzip archive");
        using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        // GZipStream can accept a truncated trailer. Verify ISIZE before publishing the snapshot.
        using var tar = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
            FileShare.None, 81920, FileOptions.DeleteOnClose);
        await gzip.CopyToAsync(tar, ct);
        if (unchecked((uint)tar.Length) != BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4)))
            throw new InvalidDataException("Incomplete gzip trailer");
        tar.Position = 0;
        using var reader = new TarReader(tar);
        string? wrapper = null;
        while (await reader.GetNextEntryAsync(cancellationToken: ct) is { } entry)
        {
            if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
            if (entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                throw new InvalidDataException("Unsupported archive entry type");
            var parts = entry.Name.TrimEnd('/').Split('/');
            if (parts.Any(s => s.Length == 0 || s is "." or ".." || s.IndexOfAny([':', '\\', '\0']) >= 0 ||
                (OperatingSystem.IsWindows() && (s.EndsWith('.') || s.EndsWith(' ') || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))))
                throw new InvalidDataException("Invalid archive member path");
            wrapper ??= parts[0];
            if (parts[0] != wrapper || (parts.Length == 1 && entry.EntryType != TarEntryType.Directory))
                throw new InvalidDataException("Archive must have a single enclosing directory");
            string dest = Path.Combine(stage, Path.Combine(parts[1..]));
            if (entry.EntryType == TarEntryType.Directory) Directory.CreateDirectory(dest);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var file = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                if (entry.DataStream is not null) await entry.DataStream.CopyToAsync(file, ct);
                file.Flush(flushToDisk: true);
                if (!OperatingSystem.IsWindows() && entry.Mode.HasFlag(UnixFileMode.UserExecute))
                    File.SetUnixFileMode(dest, File.GetUnixFileMode(dest) | UnixFileMode.UserExecute);
            }
        }
        if (!File.Exists(Path.Combine(stage, ManifestLoader.FileName)))
            throw new InvalidDataException("Archive lacks " + ManifestLoader.FileName);
    }

    // Called under the run lock, including on offline runs that never obtain a snapshot.
    internal static void PruneAbandonedWork(HostContext host, DateTimeOffset now)
    {
        DateTime cutoff = now.UtcDateTime.AddHours(-1);
        foreach (var (folder, pattern) in new[] { ("repo", ".stage-*"), ("bin", ".install-*") })
        {
            var root = new DirectoryInfo(Path.Combine(host.StateDir, folder));
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var dir in root.EnumerateDirectories(pattern))
            {
                if (dir.LastWriteTimeUtc >= cutoff || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                try { dir.Delete(recursive: true); }
                catch (IOException) { } // Retry a busy scratch directory on a later run.
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static void Prune(string root, string current, string? previous)
    {
        foreach (string path in Directory.EnumerateDirectories(root))
        {
            string name = Path.GetFileName(path);
            if (IsSha(name) && name != current && name != previous)
                Directory.Delete(path, recursive: true);
        }
    }
}
