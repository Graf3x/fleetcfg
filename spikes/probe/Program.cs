using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Probe;

// Throwaway for spikes S3 and S4. Exercises exactly what the agent's fetch will use:
// HttpClient over HTTPS, System.Text.Json source generation (with comments allowed),
// GZipStream and TarReader. Prints one line per step and exits with the failure count.
//
//   fcfg-probe [repoUrl] [assetUrl] [sha]
//
// Passing a sha skips the branch API call (used to test the tar path against any forge).
internal sealed record BranchInfo([property: JsonPropertyName("commit")] CommitInfo Commit);

internal sealed record CommitInfo([property: JsonPropertyName("id")] string Id);

internal sealed record ManifestHead(
    [property: JsonPropertyName("agent")] AgentHead Agent,
    [property: JsonPropertyName("hub")] string? Hub);

internal sealed record AgentHead(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("schema")] int Schema);

[JsonSourceGenerationOptions(ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(BranchInfo))]
[JsonSerializable(typeof(ManifestHead))]
internal sealed partial class ProbeJson : JsonSerializerContext;

internal static partial class Program
{
    private const string DefaultRepo = "https://git.int.graf3x.com/grafex/agent-config";
    private const string DefaultAsset = "https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/SHA256SUMS";

    private const string InlineJsonc = """
        {
          // a comment, then a trailing comma
          "agent": { "version": "0.0.1", "schema": 1, },
          "hub": "https://example.invalid",
        }
        """;

    [LibraryImport("libc", EntryPoint = "gnu_get_libc_version")]
    private static partial nint GnuGetLibcVersion();

    private static async Task<int> Main(string[] args)
    {
        string repo = (args.Length > 0 ? args[0] : DefaultRepo).TrimEnd('/');
        string asset = args.Length > 1 ? args[1] : DefaultAsset;
        string? sha = args.Length > 2 ? args[2] : null;

        Console.WriteLine($"probe os=\"{RuntimeInformation.OSDescription}\" arch={RuntimeInformation.OSArchitecture} rid={RuntimeInformation.RuntimeIdentifier}");
        if (OperatingSystem.IsLinux())
        {
            Step("glibc", () => Marshal.PtrToStringUTF8(GnuGetLibcVersion()) ?? "?");
        }

        int failures = 0;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("fcfg-probe/0");

        failures += Step("jsonc-inline", () =>
        {
            ManifestHead head = JsonSerializer.Deserialize(InlineJsonc, ProbeJson.Default.ManifestHead)!;
            return $"version={head.Agent.Version} schema={head.Agent.Schema}";
        });

        if (sha is null)
        {
            failures += await StepAsync("branch-api", async () =>
            {
                var uri = new Uri(repo);
                string api = $"{uri.Scheme}://{uri.Authority}/api/v1/repos{uri.AbsolutePath}/branches/main";
                await using Stream body = await http.GetStreamAsync(api);
                BranchInfo branch = (await JsonSerializer.DeserializeAsync(body, ProbeJson.Default.BranchInfo))!;
                sha = branch.Commit.Id;
                return $"sha={sha}";
            });
        }

        string dest = Path.Combine(Path.GetTempPath(), "fcfg-probe-" + Guid.NewGuid().ToString("N"));
        if (sha is not null)
        {
            failures += await StepAsync("tarball", async () =>
            {
                await using Stream body = await http.GetStreamAsync($"{repo}/archive/{sha}.tar.gz");
                await using var gzip = new GZipStream(body, CompressionMode.Decompress);
                return await UnpackAsync(gzip, dest);
            });

            failures += Step("manifest", () =>
            {
                string path = Path.Combine(dest, "fleetcfg.jsonc");
                ManifestHead head = JsonSerializer.Deserialize(File.ReadAllText(path), ProbeJson.Default.ManifestHead)!;
                return $"version={head.Agent.Version} schema={head.Agent.Schema} hub={head.Hub}";
            });
        }
        else
        {
            Console.WriteLine("SKIP tarball: no sha");
            failures++;
        }

        failures += await StepAsync("release-asset", async () =>
        {
            byte[] bytes = await http.GetByteArrayAsync(asset);
            return $"bytes={bytes.Length}";
        });

        try
        {
            Directory.Delete(dest, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        Console.WriteLine(failures == 0 ? "RESULT pass" : $"RESULT fail ({failures})");
        return failures;
    }

    // Unpacks a forge archive. Forgejo and GitHub both wrap every entry in one top-level
    // directory and put a pax global header first; both are stripped here.
    private static async Task<string> UnpackAsync(Stream tarStream, string dest)
    {
        string root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        int files = 0, dirs = 0, other = 0;
        await using var reader = new TarReader(tarStream);
        while (await reader.GetNextEntryAsync() is { } entry)
        {
            int slash = entry.Name.IndexOf('/');
            string relative = slash < 0 ? "" : entry.Name[(slash + 1)..];
            bool isDir = entry.EntryType is TarEntryType.Directory;
            bool isFile = entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;
            // The same containment check for every entry that touches the disk, directories included.
            string target = Path.GetFullPath(Path.Combine(root, relative));
            if ((isDir || isFile) && (Path.IsPathRooted(relative) || !(target + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.Ordinal)))
            {
                throw new InvalidDataException($"unsafe tar entry: {entry.Name}");
            }
            if (isDir)
            {
                dirs++;
                Directory.CreateDirectory(target);
            }
            else if (isFile)
            {
                if (relative.Length == 0)
                {
                    throw new InvalidDataException($"unsafe tar entry: {entry.Name}");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await entry.ExtractToFileAsync(target, overwrite: false);
                files++;
            }
            else
            {
                other++;
                Console.WriteLine($"  note: skipped {entry.EntryType} entry \"{entry.Name}\"");
            }
        }
        return $"files={files} dirs={dirs} skipped={other}";
    }

    private static int Step(string name, Func<string> body)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            Console.WriteLine($"OK   {name}: {body()} ({watch.ElapsedMilliseconds} ms)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL {name}: {Describe(ex)}");
            return 1;
        }
    }

    private static async Task<int> StepAsync(string name, Func<Task<string>> body)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            Console.WriteLine($"OK   {name}: {await body()} ({watch.ElapsedMilliseconds} ms)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL {name}: {Describe(ex)}");
            return 1;
        }
    }

    private static string Describe(Exception ex)
    {
        string text = $"{ex.GetType().Name}: {ex.Message}";
        for (Exception? inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            text += $" <- {inner.GetType().Name}: {inner.Message}";
        }
        return text;
    }
}
