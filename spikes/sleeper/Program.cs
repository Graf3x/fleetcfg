using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Sleeper;

// Throwaway for spike S2. Appends one line per start to log.txt next to the exe.
// Mode comes from the first argument, or from mode.txt next to the exe, or "ok".
//   ok          log and exit 0
//   hang        start a child copy of itself, then sleep forever
//   child       sleep forever (started by "hang")
//   sleep <n>   sleep n seconds, log "woke", exit 0
internal static partial class Program
{
#if TAG_B
    private const string Tag = "B";
#else
    private const string Tag = "A";
#endif

    [LibraryImport("kernel32.dll")]
    private static partial nint GetConsoleWindow();

    // Number of processes attached to this process's console; 0 means no console at all.
    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleProcessList([Out] uint[] processList, uint processCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hWnd);

    private static int Main(string[] args)
    {
        string dir = AppContext.BaseDirectory;
        string modeFile = Path.Combine(dir, "mode.txt");
        string mode = args.Length > 0 ? args[0]
            : File.Exists(modeFile) ? File.ReadAllText(modeFile).Trim()
            : "ok";

        nint console = GetConsoleWindow();
        bool visible = console != 0 && IsWindowVisible(console);
        uint attached = GetConsoleProcessList(new uint[16], 16);
        int session;
        using (var self = Process.GetCurrentProcess())
        {
            session = self.SessionId;
        }

        string exe = Path.GetFileName(Environment.ProcessPath ?? "?");
        Log(dir, $"tag={Tag} exe={exe} pid={Environment.ProcessId} session={session} mode={mode} attached={attached} console=0x{console:X} visible={visible}");

        switch (mode)
        {
            case "ok":
                return 0;
            case "child":
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "hang":
                var psi = new ProcessStartInfo(Environment.ProcessPath!, "child")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using (var child = Process.Start(psi))
                {
                    Log(dir, $"tag={Tag} exe={exe} pid={Environment.ProcessId} childpid={child!.Id}");
                }
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "sleep":
                int seconds = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 30;
                Thread.Sleep(TimeSpan.FromSeconds(seconds));
                Log(dir, $"tag={Tag} exe={exe} pid={Environment.ProcessId} woke");
                return 0;
            default:
                return 2;
        }
    }

    private static void Log(string dir, string line)
    {
        string text = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture) + " " + line + Environment.NewLine;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.AppendAllText(Path.Combine(dir, "log.txt"), text);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
