using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Fleetcfg;

internal sealed class ProcessLaunchException(Win32Exception cause) : IOException("Candidate process did not start", cause);

/// <summary>Exit code and the two output streams of a finished command, kept apart.</summary>
internal sealed record CommandResult(int ExitCode, string Stdout, string Stderr = "");

/// <summary>Runs one command to completion. Injected so tests replay transcripts instead of starting processes.</summary>
internal interface ICommandRunner
{
    /// <summary>Throws <see cref="ProcessLaunchException"/> if it can't start, and <see cref="TimeoutException"/> or
    /// <see cref="OperationCanceledException"/> after killing the command's tree at the deadline or on a stop.</summary>
    CommandResult Run(string program, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken stop = default);
}

internal sealed class BoundedCommands : ICommandRunner
{
    public static readonly BoundedCommands Instance = new();
    public CommandResult Run(string program, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken stop = default) =>
        BoundedProcess.Capture(program, args, timeout, stop);
}

internal static class BoundedProcess
{
    internal const int TextFileBusy = 26; // ETXTBSY on Linux and macOS

    /// <summary>
    /// Starts a process, retrying briefly while its image is busy. Another thread's fork keeps a copy of any file
    /// this process just wrote until that child execs, and exec of the image fails with ETXTBSY until then.
    /// A busy image is not a bad image, so only a launch that stays busy becomes a launch failure.
    /// </summary>
    internal static T RetryBusyImage<T>(Func<T> start)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return start(); }
            catch (Win32Exception e) when (attempt < 10 && !OperatingSystem.IsWindows() && e.NativeErrorCode == TextFileBusy)
            {
                Thread.Sleep(10 * attempt);
            }
            catch (Win32Exception e) { throw new ProcessLaunchException(e); }
        }
    }

    private static Process Launch(ProcessStartInfo info) => RetryBusyImage(() =>
    {
        var child = new Process { StartInfo = info };
        try { child.Start(); }
        catch { child.Dispose(); throw; }
        return child;
    });

    // The old agent judges both candidates. Keep argv boundaries and inherit diagnostics.
    internal static int Run(string executable, string[] args, TimeSpan deadline)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = Launch(info);
        if (child.WaitForExit(deadline)) return child.ExitCode;

        try { child.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (child.HasExited) { }
        catch (Exception e) when (e is Win32Exception or AggregateException)
        {
            throw new IOException("Could not terminate the timed-out candidate", e);
        }
        if (!child.WaitForExit(TimeSpan.FromSeconds(10)))
            throw new IOException("Timed-out candidate is still running");
        return ExitCodes.Internal;
    }

    /// <summary>
    /// Runs a tool command with stdin closed and both output streams read from the start. The deadline covers the
    /// whole operation, including a grandchild that keeps the pipes open. At the deadline the tree is killed (R7).
    /// </summary>
    internal static CommandResult Capture(string executable, IReadOnlyList<string> args, TimeSpan deadline, CancellationToken stop = default)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = Launch(info);
        child.StandardInput.Close();
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        try
        {
            Task.WhenAll(child.WaitForExitAsync(), stdout, stderr).WaitAsync(deadline, stop).GetAwaiter().GetResult();
            return new CommandResult(child.ExitCode, stdout.Result, stderr.Result);
        }
        catch (Exception ended) when (ended is TimeoutException or OperationCanceledException)
        {
            try { child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (child.HasExited) { }
            catch (Exception e) when (e is Win32Exception or AggregateException)
            {
                throw new IOException("Could not terminate the timed-out command", e);
            }
            if (!child.WaitForExit(TimeSpan.FromSeconds(10)))
                throw new IOException("Timed-out command is still running");
            throw;
        }
    }
}
