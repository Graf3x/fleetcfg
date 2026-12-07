using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Fleetcfg;

/// <summary>Starts the workload. Returns its exit code, or 127/126 when it can't be started.</summary>
internal delegate int WorkloadLauncher(string program, IReadOnlyList<string> args, IDictionary<string, string?> environment, TextWriter stderr);

/// <summary>
/// <c>fleetcfg exec -- &lt;command&gt; [args...]</c>, the container entrypoint: fetch, validate, sync and apply as
/// <c>run</c> does, release the run lock, then hand over to the command. Never self-updates (A4).
/// </summary>
internal static class ExecCommand
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        if (args is not ["--", var program, .. var rest]) { stderr.WriteLine(Cli.Usage); return ExitCodes.Invalid; }
        var host = services.DetectHost(null);
        IDictionary<string, string?> environment;
        using (var held = RunLock.WaitFor(host, TimeSpan.FromSeconds(30)))
        {
            if (held is null)
            {
                stderr.WriteLine($"exec: another fleetcfg run holds {RunLock.PathFor(host)}; not starting the command");
                return ExitCodes.Busy;
            }
            int code = RunCycle.PrepareWorkload(host, services, stdout, stderr, out SecretDelivery? delivery);
            if (delivery is null) return code;
            environment = Inherited();
            delivery.SetChildEnvironment(environment);
        }
        stdout.Flush();
        stderr.Flush();
        return services.Launch(program, rest, environment, stderr);
    }

    private static Dictionary<string, string?> Inherited()
    {
        var environment = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            environment[(string)e.Key] = (string?)e.Value;
        return environment;
    }
}

internal static partial class Workload
{
    private const int ENOENT = 2;
    private const int SIGPIPE = 13;
    private static readonly nint SIG_DFL = 0;
    private static readonly nint SIG_IGN = 1;
    private static readonly nint SIG_ERR = -1;

    /// <summary>Linux: replaces this process, so the workload keeps the PID, stdio and stop signal. Elsewhere: a child.</summary>
    public static int Start(string program, IReadOnlyList<string> args, IDictionary<string, string?> environment, TextWriter stderr) =>
        OperatingSystem.IsLinux() ? Exec(program, args, environment, stderr) : Spawn(program, args, environment, stderr);

    /// <summary>Runs the workload as a child with the computed environment and returns its exit code.</summary>
    public static int Spawn(string program, IReadOnlyList<string> args, IDictionary<string, string?> environment, TextWriter stderr)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment.Clear();
        foreach ((string name, string? value) in environment)
            if (value is not null) info.Environment[name] = value;
        try
        {
            using var child = Process.Start(info)!;
            child.WaitForExit();
            return child.ExitCode;
        }
        catch (Win32Exception e)
        {
            stderr.WriteLine($"exec: {program}: {e.Message}");
            return e.NativeErrorCode == ENOENT ? 127 : 126;
        }
    }

    /// <summary>execvpe(3) with PATH search. Returns only if the exec failed.</summary>
    private static int Exec(string program, IReadOnlyList<string> args, IDictionary<string, string?> environment, TextWriter stderr)
    {
        nint argv = Vector([program, .. args]);
        nint envp = Vector([.. environment.Where(e => e.Value is not null).Select(e => $"{e.Key}={e.Value}")]);
        try
        {
            // The runtime ignores SIGPIPE, and an ignored signal survives exec. Give the workload the normal default.
            if (signal(SIGPIPE, SIG_DFL) == SIG_ERR)
            {
                stderr.WriteLine($"exec: could not restore SIGPIPE (errno {Marshal.GetLastPInvokeError()})");
                return 126;
            }
            execvpe(program, argv, envp);
            int errno = Marshal.GetLastPInvokeError();
            signal(SIGPIPE, SIG_IGN);
            stderr.WriteLine($"exec: {program}: errno {errno}");
            return errno == ENOENT ? 127 : 126;
        }
        finally
        {
            Free(argv);
            Free(envp);
        }
    }

    /// <summary>A null-terminated array of null-terminated UTF-8 strings.</summary>
    private static nint Vector(string[] items)
    {
        nint vector = Marshal.AllocCoTaskMem((items.Length + 1) * IntPtr.Size);
        for (int i = 0; i < items.Length; i++)
            Marshal.WriteIntPtr(vector, i * IntPtr.Size, Marshal.StringToCoTaskMemUTF8(items[i]));
        Marshal.WriteIntPtr(vector, items.Length * IntPtr.Size, 0);
        return vector;
    }

    private static void Free(nint vector)
    {
        for (int i = 0; Marshal.ReadIntPtr(vector, i * IntPtr.Size) is var item && item != 0; i++)
            Marshal.FreeCoTaskMem(item);
        Marshal.FreeCoTaskMem(vector);
    }

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int execvpe(string file, nint argv, nint envp);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint signal(int signum, nint handler);
}
