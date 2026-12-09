using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Fleetcfg;

internal sealed record StagedRelease(string Version, string Path);
internal sealed class ReleaseException(string message) : Exception(message);

internal sealed partial class ReleaseUpdate(HttpClient http, Uri origin)
{
    internal static readonly Uri GitHub = new("https://github.com/Graf3x/fleetcfg/releases/download/");
    private static readonly TimeSpan PreflightLimit = TimeSpan.FromMinutes(2);

    // Only the scheduled run calls this, under its existing lock. A stale checkout is
    // suitable for drift repair but cannot tell us whether the owner changed the pin.
    internal async Task<StagedRelease?> Prepare(HostContext host, Snapshot snapshot, State state, string runningVersion)
    {
        if (snapshot.Stale) return null;
        string? pin = ManifestLoader.ReadAgent(snapshot.Directory).Version;
        if (state.FailedPin != pin) state.FailedPin = null;
        if (pin is null || pin == runningVersion) return null;
        if (!ExactVersion().IsMatch(pin))
            throw new ManifestException("agent.version must be an exact release version (x.y.z)");
        if (state.FailedPin == pin)
            throw new ReleaseException($"update-failed:{pin} (waiting for a different pin)");

        string asset = OperatingSystem.IsWindows() ? "fleetcfg-win-x64.exe" : "fleetcfg-linux-x64";
        string bin = Directory.CreateDirectory(Path.Combine(host.StateDir, "bin")).FullName;
        string staged = Path.Combine(bin, "fleetcfg.candidate" + Path.GetExtension(asset));
        var release = new Uri(origin, $"v{pin}/");
        bool ready = false;
        try
        {
            await DownloadVerified(release, asset, staged, state, pin);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            int code = BoundedProcess.Run(staged, ["selftest", "--from-dir", snapshot.Directory], PreflightLimit);
            if (ExitCodes.IsBinaryFailure(code)) throw Reject(state, pin, $"candidate selftest exited {code}");
            if (code != ExitCodes.Ok) throw new ReleaseException($"release {pin} selftest exited {code}; retry next run");
            ready = true;
            return new StagedRelease(pin, staged);
        }
        catch (ProcessLaunchException e)
        {
            throw new ReleaseException($"release {pin} selftest could not start ({e.InnerException?.Message}); retry next run");
        }
        finally
        {
            if (!ready)
            {
                // Keep the original update result if a scanner still holds the partial file.
                try { File.Delete(staged); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private async Task DownloadVerified(Uri release, string asset, string staged, State state, string pin)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            string sums = await http.GetStringAsync(new Uri(release, "SHA256SUMS"), limit.Token);
            var matches = sums.Split('\n').Select(line => line.TrimEnd('\r'))
                .Where(line => line.Length >= 66 && line[64] == ' ' && line[65] is ' ' or '*' && line[66..] == asset)
                .ToArray();
            if (matches.Length != 1 || !matches[0][..64].All(char.IsAsciiHexDigit))
                throw new ReleaseException($"release {pin} has no unique valid asset checksum; retry next run");

            File.Delete(staged); // An interrupted preflight may have left a read-only executable.
            using var body = await http.GetStreamAsync(new Uri(release, asset), limit.Token);
            using (var file = new FileStream(staged, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                await body.CopyToAsync(file, limit.Token);
                file.Flush(flushToDisk: true);
                file.Position = 0;
                string digest = Convert.ToHexString(SHA256.HashData(file));
                if (!digest.Equals(matches[0][..64], StringComparison.OrdinalIgnoreCase))
                    throw Reject(state, pin, "asset checksum mismatch");
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new ReleaseException($"release {pin} unavailable; retry next run");
        }
    }

    private static ReleaseException Reject(State state, string pin, string detail)
    {
        state.FailedPin = pin;
        return new ReleaseException($"update-failed:{pin}: {detail}");
    }

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+\z")]
    private static partial Regex ExactVersion();
}
