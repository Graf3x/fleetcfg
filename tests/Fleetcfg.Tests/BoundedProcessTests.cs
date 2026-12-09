using System.ComponentModel;
using System.Diagnostics;

namespace Fleetcfg.Tests;

public class BoundedProcessTests
{
    [Fact]
    public void BusyImageIsRetriedUntilItStarts()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "ETXTBSY is a POSIX exec error");
        int calls = 0;
        int started = BoundedProcess.RetryBusyImage(() => ++calls < 3 ? throw new Win32Exception(BoundedProcess.TextFileBusy) : calls);
        Assert.Equal(3, started);
    }

    [Fact]
    public void ImageThatStaysBusyIsALaunchFailure()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "ETXTBSY is a POSIX exec error");
        int calls = 0;
        var e = Assert.Throws<ProcessLaunchException>(() =>
            BoundedProcess.RetryBusyImage<int>(() => { calls++; throw new Win32Exception(BoundedProcess.TextFileBusy); }));
        Assert.Equal(BoundedProcess.TextFileBusy, ((Win32Exception)e.InnerException!).NativeErrorCode);
        Assert.True(calls > 1);
    }

    [Fact]
    public void OtherLaunchErrorsAreNotRetried()
    {
        int calls = 0;
        Assert.Throws<ProcessLaunchException>(() =>
            BoundedProcess.RetryBusyImage<int>(() => { calls++; throw new Win32Exception(2); }));
        Assert.Equal(1, calls);
    }

    // Another thread's fork can briefly hold a just-written image open for writing until its child execs.
    [Fact]
    public async Task FreshImageStartsWhileOtherThreadsFork()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "ETXTBSY is a Linux exec race");
        using var box = new Sandbox();
        byte[] image = File.ReadAllBytes(TestHelperTests.Binary);
        await using var forks = new ForkPressure();
        var failures = new List<string>();
        var until = Stopwatch.StartNew();
        for (int i = 0; until.Elapsed < TimeSpan.FromSeconds(3); i++)
        {
            string path = box.HomePath($"candidate-{i}");
            using (var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                file.Write(image);
                file.Flush(true);
            }
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try { Assert.Equal(0, BoundedProcess.Run(path, ["exit", "0"], TimeSpan.FromSeconds(30))); }
            catch (ProcessLaunchException e)
            {
                failures.Add($"{i}: {((Win32Exception)e.InnerException!).NativeErrorCode} {e.InnerException.Message}");
            }
            File.Delete(path);
        }
        Assert.Empty(failures);
    }
}

/// <summary>Threads that fork and reap /bin/true until disposed, so each fork holds this process's open files.</summary>
internal sealed class ForkPressure : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _forkers;

    public ForkPressure() => _forkers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
    {
        while (!_stop.IsCancellationRequested)
            using (var p = Process.Start(new ProcessStartInfo("/bin/true") { UseShellExecute = false })!) p.WaitForExit();
    })).ToArray();

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await Task.WhenAll(_forkers);
        _stop.Dispose();
    }
}
