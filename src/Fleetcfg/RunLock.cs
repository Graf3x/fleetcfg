using System.Diagnostics;

namespace Fleetcfg;

/// <summary>
/// ~/.fleetcfg/run.lock, held open with FileShare.None while a run mutates the home. Every mutating entry point
/// (apply now; run, exec and install from M2) takes it. The engine itself never locks, so a parent that already
/// holds the lock can call it. The file is never deleted.
/// </summary>
public sealed class RunLock : IDisposable
{
    private readonly FileStream _stream;

    private RunLock(FileStream stream) => _stream = stream;

    public static string PathFor(HostContext host) => Path.Combine(host.StateDir, "run.lock");

    /// <summary>The lock, or null if another fleetcfg process holds it. Other I/O errors propagate.</summary>
    public static RunLock? TryAcquire(HostContext host)
    {
        Directory.CreateDirectory(host.StateDir);
        try
        {
            return new RunLock(new FileStream(PathFor(host), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException e) when ((e.HResult & 0xffff) is 11 or 32 or 33) // EAGAIN or Win32 sharing/lock violation
        {
            return null;
        }
    }

    internal static RunLock? WaitFor(HostContext host, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            var held = TryAcquire(host);
            var remaining = timeout - elapsed.Elapsed;
            if (held is not null || remaining <= TimeSpan.Zero) return held;
            Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(200, remaining.TotalMilliseconds)));
        }
    }

    public void Dispose() => _stream.Dispose();
}
