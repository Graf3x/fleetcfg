using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Fleetcfg.Tests;

// Real loopback HTTP, no external services or HTTP.sys URL reservation.
internal sealed class FixtureForge : IDisposable
{
    private readonly TcpListener _server = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serve;
    public string Sha { get; set; } = new('a', 40);
    public byte[] Archive { get; set; } = Pack(("snapshot/fleetcfg.jsonc", """{"agent":{"schema":1}}"""));
    public bool Offline { get; set; }
    public int ArchiveRequests { get; private set; }
    public Uri Repo { get; }
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Assets = new();
    public int AssetRequests { get; private set; }
    public Uri Releases => new(Repo, "/releases/download/");

    public FixtureForge()
    {
        _server.Start();
        Repo = new Uri($"http://{_server.LocalEndpoint}/fixture/settings");
        _serve = Serve();
    }

    private async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            using var client = await _server.AcceptTcpClientAsync(_stop.Token);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            string? request = await reader.ReadLineAsync();
            while (await reader.ReadLineAsync() is { Length: > 0 }) { }
            byte[]? body = null;
            string? path = request?.Split(' ').ElementAtOrDefault(1);
            if (path?.StartsWith("/releases/download/", StringComparison.Ordinal) == true)
            {
                AssetRequests++;
                if (!Offline) Assets.TryGetValue(path, out body);
            }
            if (!Offline && request == "GET /api/v1/repos/fixture/settings/branches/main HTTP/1.1")
                body = Encoding.UTF8.GetBytes("{\"commit\":{\"id\":\"" + Sha + "\"}}");
            if (!Offline && request == $"GET /fixture/settings/archive/{Sha}.tar.gz HTTP/1.1")
            {
                ArchiveRequests++;
                body = Archive;
            }
            var headers = $"HTTP/1.1 {(body is null ? "503 Unavailable" : "200 OK")}\r\nContent-Length: {body?.Length ?? 0}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
            if (body is not null) await stream.WriteAsync(body);
        }
    }

    public static byte[] Pack(params (string Name, string Value)[] files)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzip))
        {
            writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry([new("comment", "pax_global_header")]));
            foreach (var (name, value) in files)
            {
                using var data = new MemoryStream(Encoding.UTF8.GetBytes(value));
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = data });
            }
        }
        return output.ToArray();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _server.Stop();
        try { _serve.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
