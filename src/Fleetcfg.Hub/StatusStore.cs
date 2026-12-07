using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fleetcfg.Wire;

namespace Fleetcfg.Hub;

internal sealed record StatusRow(DateTimeOffset Seen, string Os, string Version, string? Commit,
    string? DesiredCommit, string? DesiredVersion, int Errors, int Total, string[] Pending, bool Repeated);

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Dictionary<string, StatusRow>))]
internal partial class StatusJson : JsonSerializerContext;

internal sealed class StatusStore
{
    private readonly string path;
    private readonly TimeProvider clock;
    private readonly object gate = new();
    private Dictionary<string, StatusRow> rows;

    public StatusStore(string path, TimeProvider clock)
    {
        this.path = Path.GetFullPath(path);
        this.clock = clock;
        rows = Load(this.path);
        DropExpired(rows, clock.GetUtcNow());
        Save(rows); // Verify the bind mount supports atomic replacement before reporting healthy.
    }

    private static Dictionary<string, StatusRow> Load(string path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            var loaded = JsonSerializer.Deserialize(File.ReadAllBytes(path), StatusJson.Default.DictionaryStringStatusRow);
            if (loaded is null || loaded.Values.Any(row => row is null || row.Pending.Any(note => note is null)))
                throw new JsonException("Invalid hub status file");
            return loaded;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            File.Move(path, path + ".bad", overwrite: true);
            return [];
        }
    }

    public void Receive(SyncRequest request, IEnumerable<string> missingNames)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var updated = new Dictionary<string, StatusRow>(rows);
            DropExpired(updated, now);
            updated.TryGetValue(request.Host, out var prior);
            bool repeated = prior is not null && (
                UnmetTwice(request.Commit, request.DesiredCommit, prior.Commit, prior.DesiredCommit) ||
                UnmetTwice(request.Version, request.DesiredVersion, prior.Version, prior.DesiredVersion));
            updated[request.Host] = new StatusRow(now, request.Os, request.Version, request.Commit,
                request.DesiredCommit, request.DesiredVersion, request.Results.Count(r => r.Outcome is "refused" or "failed"),
                request.Results.Length, request.Pending.Where(SyncFields.IsPending)
                    .Concat(missingNames.Select(n => SyncFields.MissingSecretPrefix + n)).Distinct().ToArray(), repeated);
            Save(updated);
            rows = updated;
        }
    }

    private static void DropExpired(Dictionary<string, StatusRow> snapshot, DateTimeOffset now)
    {
        var cutoff = now.AddDays(-7);
        foreach (var (host, row) in snapshot)
            if (row.Seen <= cutoff) snapshot.Remove(host);
    }

    private void Save(Dictionary<string, StatusRow> snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, snapshot, StatusJson.Default.DictionaryStringStatusRow);
            stream.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static bool UnmetTwice(string? actual, string? desired, string? priorActual, string? priorDesired) =>
        desired is not null && desired == priorDesired && actual != desired && priorActual != desired;

    public string Page()
    {
        var html = new StringBuilder("""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><meta http-equiv="refresh" content="60">
            <title>Fleet status</title><style>body{font:1rem system-ui;margin:2rem}table{border-collapse:collapse}td,th{padding:.5rem;text-align:left;border-bottom:1px solid #ccc}.error{background:#ffe3e3;color:#811}</style></head>
            <body><h1>Fleet status</h1><table><thead><tr><th>Host</th><th>OS</th><th>Last seen (UTC)</th><th>Version</th><th>Commit</th><th>Status</th></tr></thead><tbody>
            """);
        lock (gate)
        {
            foreach (var (host, r) in rows.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var overdue = clock.GetUtcNow() - r.Seen > TimeSpan.FromMinutes(30);
                bool mismatch = r.DesiredCommit is not null && r.DesiredCommit != r.Commit ||
                    r.DesiredVersion is not null && r.DesiredVersion != r.Version;
                var notes = new List<string>(r.Pending);
                if (overdue) notes.Add("last seen over 30 min ago");
                if (r.DesiredCommit is null) notes.Add("desired commit unknown");
                if (r.DesiredVersion is null) notes.Add("desired version unknown");
                if (mismatch) notes.Add(r.Repeated ? "still out of date" : "update pending");
                notes.Add($"{r.Errors} errors / {r.Total} targets");
                bool error = overdue || r.Repeated || r.Errors > 0 || r.Pending.Any(s =>
                    s is "secret delivery failed" or "hub unavailable" || s.StartsWith(SyncFields.MissingSecretPrefix, StringComparison.Ordinal));
                html.Append(error ? "<tr class=\"error\">" : "<tr>");
                foreach (string cell in new[] { host, r.Os, r.Seen.UtcDateTime.ToString("u"), r.Version,
                             r.Commit ?? "unknown", string.Join(", ", notes) })
                    html.Append("<td>").Append(WebUtility.HtmlEncode(cell)).Append("</td>");
                html.Append("</tr>");
            }
        }
        return html.Append("</tbody></table></body></html>").ToString();
    }
}
