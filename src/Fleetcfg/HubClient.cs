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

    internal async Task<SecretDelivery> Sync(HostContext host, Plan plan, State state, Snapshot snapshot)
    {
        var names = plan.SecretNames;
        try
        {
            if (!plan.SecretDeliveryReady) return new(names, null, "invalid T3 settings");
            string? endpoint = Environment.GetEnvironmentVariable("FCFG_HUB") ?? plan.Manifest.Hub;
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var hub) || hub.Scheme is not ("http" or "https"))
                return new(names, null, "hub unavailable");
            var pending = state.Pending.Where(SyncFields.IsPending).ToList();
            if (snapshot.Stale) pending.Add("stale");
            var results = state.Results.Select(r => new SyncResult(r.Id.Split(':', 2)[0] switch
            {
                "file" => "file", "skill" => "skill", "merge" => "merge", _ => "target"
            }, JsonNamingPolicy.CamelCase.ConvertName(r.Status.ToString()))).ToArray();
            var body = new SyncRequest(host.Hostname, host.Os, BuildInfo.Version, state.Commit, results,
                pending.Distinct().ToArray(), names.ToArray(), snapshot.Stale ? null : snapshot.Sha, plan.Manifest.Agent.Version);
            foreach (var name in names) ServiceEnvironment.CheckName(name);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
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
