using System.Text.Json;
using Fleetcfg.Wire;

namespace Fleetcfg.Hub;

public static class HubApp
{
    public static WebApplication Build(WebApplicationBuilder builder, TimeProvider clock, string statusPath)
    {
        var edge = EdgeFence.Parse(builder.Configuration["FCFG_EDGE_ADDR"]);
        var store = new StatusStore(statusPath, clock);
        // This service authorizes the TCP peer. Never substitute a proxy-supplied client address.
        builder.Services.PostConfigure<ForwardedHeadersOptions>(o =>
            o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.None);
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/v1"))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (!EdgeFence.Allows(context.Connection.RemoteIpAddress, edge))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }
            await next(context);
        });

        app.MapPost("/v1/sync", async (HttpContext context) =>
        {
            SyncRequest? request;
            try { request = await JsonSerializer.DeserializeAsync(context.Request.Body, SyncJson.Default.SyncRequest, context.RequestAborted); }
            catch (JsonException) { return Results.BadRequest(); }
            if (request is null || string.IsNullOrWhiteSpace(request.Host) || request.Host.Length > 255 ||
                string.IsNullOrWhiteSpace(request.Os) || string.IsNullOrWhiteSpace(request.Version) ||
                request.Results.Any(r => r is null || !SyncFields.IsOutcome(r.Outcome) || string.IsNullOrEmpty(r.Target)) ||
                request.Names.Any(n => !SyncFields.IsName(n))) return Results.BadRequest();


            var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in request.Names)
            {
                if (builder.Configuration["FCFG_SECRET_" + name] is { Length: > 0 } value) secrets[name] = value;
            }
            store.Receive(request, request.Names.Except(secrets.Keys, StringComparer.Ordinal));
            return Results.Json(new SyncReply(secrets), SyncJson.Default.SyncReply);
        });
        app.MapGet("/", () => Results.Content(store.Page(), "text/html; charset=utf-8"));
        app.MapGet("/healthz", () => Results.Text("""{"status":"ok"}""", "application/json"));
        return app;
    }
}
