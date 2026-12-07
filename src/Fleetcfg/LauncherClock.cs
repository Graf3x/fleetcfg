using System.ComponentModel;
using System.Diagnostics;

namespace Fleetcfg;

internal static class LauncherClock
{
    internal static DateTimeOffset? Start(HostContext host)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // Query the current user's T3 service, whose MainPID belongs to the launcher.
                var info = new ProcessStartInfo("systemctl") { UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var arg in new[] { "--user", "show", "t3code.service", "--property=MainPID", "--value" })
                    info.ArgumentList.Add(arg);
                using var query = Process.Start(info);
                if (query is null) return null;
                if (!query.WaitForExit(2000)) { query.Kill(); return null; }
                if (query.ExitCode != 0 || !int.TryParse(query.StandardOutput.ReadLine(), out int pid) || pid <= 0) return null;
                using var launcher = Process.GetProcessById(pid);
                return launcher.StartTime.ToUniversalTime();
            }
            if (OperatingSystem.IsWindows())
            {
                var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "t3-code-desktop", "T3 Code (Beta).exe");
                DateTimeOffset? oldest = null;
                using var current = Process.GetCurrentProcess();
                foreach (var process in Process.GetProcessesByName("T3 Code (Beta)"))
                {
                    using (process)
                    {
                        if (process.SessionId != current.SessionId ||
                            !string.Equals(process.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase)) continue;
                        var time = new DateTimeOffset(process.StartTime.ToUniversalTime());
                        if (oldest is null || time < oldest) oldest = time;
                    }
                }
                return oldest;
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException) { }
        return null;
    }
}
