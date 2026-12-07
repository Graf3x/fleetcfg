using System.ComponentModel;
using System.Diagnostics;

namespace Fleetcfg;

internal sealed class ProcessLaunchException(Win32Exception cause) : IOException("Candidate process did not start", cause);

internal static class BoundedProcess
{
    // The old agent judges both candidates. Keep argv boundaries and inherit diagnostics.
    internal static int Run(string executable, string[] args, TimeSpan deadline)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = new Process { StartInfo = info };
        try { child.Start(); }
        catch (Win32Exception e) { throw new ProcessLaunchException(e); }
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
}
