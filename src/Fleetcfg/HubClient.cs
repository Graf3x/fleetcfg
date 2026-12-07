using System.Net.Http.Json;
using System.Text.Json;
using Fleetcfg.Wire;

namespace Fleetcfg;

internal sealed class DeliveryException(string message) : Exception(message);

internal sealed class SecretDelivery(IReadOnlyList<string> requested, Dictionary<string,string>? values, string? problem)
{
    internal Dictionary<string,string>? Values { get; } = values;
    internal string? Problem { get; } = problem;

    // M5 exec uses this same overlay for ProcessStartInfo.Environment and the Linux exec environment.
    internal void SetChildEnvironment(IDictionary<string,string?> environment)
    {
        foreach (var name in requested)
            if (ServiceEnvironment.AllowedName(name)) environment.Remove(name);
        if (Values is not null)
            foreach (var (key, value) in Values) environment[key] = value;
    }
}

internal sealed class HubClient(HttpClient http)
{
    internal static HubClient Default { get; } = new(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }));

    private static Uri? Endpoint(Plan plan) =>
        Uri.TryCreate(Environment.GetEnvironmentVariable("FCFG_HUB") ?? plan.Manifest.Hub, UriKind.Absolute, out var hub)
        && hub.Scheme is "http" or "https" ? hub : null;

    private static SyncRequest Body(HostContext host, Plan plan, State state, Snapshot snapshot, IReadOnlyList<string> names)
    {
        var pending = state.Pending.Where(SyncFields.IsPending).ToList();
        if (snapshot.Stale) pending.Add("stale");
        var results = state.Results.Select(r => new SyncResult(r.Id.Split(':', 2)[0] switch
        {
            "file" => "file", "skill" => "skill", "merge" => "merge", _ => "target"
        }, JsonNamingPolicy.CamelCase.ConvertName(r.Status.ToString()))).ToArray();
        return new SyncRequest(host.Hostname, host.Os, BuildInfo.Version, state.Commit, results,
            pending.Distinct().ToArray(), names.ToArray(), snapshot.Stale ? null : snapshot.Sha, plan.Manifest.Agent.Version);
    }

    /// <summary>
    /// R15-9: exec's status-only post of this run's completed results, just before handoff. It asks for no names, is
    /// capped at 5 seconds, and any failure is ignored: the workload starts either way.
    /// </summary>
    internal async Task Report(HostContext host, Plan plan, State state, Snapshot snapshot, CancellationToken stop = default)
    {
        try
        {
            if (Endpoint(plan) is not { } hub) return;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await http.PostAsJsonAsync(new Uri(hub, "/v1/sync"), Body(host, plan, state, snapshot, []),
                SyncJson.Default.SyncRequest, deadline.Token);
        }
        catch (Exception) { }
    }

    internal async Task<SecretDelivery> Sync(HostContext host, Plan plan, State state, Snapshot snapshot, CancellationToken stop = default)
    {
        var names = plan.SecretNames;
        try
        {
            if (!plan.SecretDeliveryReady) return new(names, null, "invalid T3 settings");
            if (Endpoint(plan) is not { } hub) return new(names, null, "hub unavailable");
            var body = Body(host, plan, state, snapshot, names);
            foreach (var name in names) ServiceEnvironment.CheckName(name);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await http.PostAsJsonAsync(new Uri(hub, "/v1/sync"), body, SyncJson.Default.SyncRequest, deadline.Token);
            response.EnsureSuccessStatusCode();
            var reply = await response.Content.ReadFromJsonAsync(SyncJson.Default.SyncReply, deadline.Token);
            if (reply is null || reply.Secrets.Keys.Any(k => !names.Contains(k, StringComparer.Ordinal)))
                return new(names, null, "invalid broker response");
            ServiceEnvironment.Validate(reply.Secrets);
            return new(names, reply.Secrets, null);
        }
        catch (DeliveryException e) { return new(names, null, e.Message); }
        // Treat failures at the broker boundary as an outage, including unsupported response encodings.
        catch (Exception)
        {
            return new(names, null, "hub unavailable");
        }
    }
}
