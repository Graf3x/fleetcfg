using System.Diagnostics;
using System.Text.Json;

switch (args)
{
    case ["argv", var path, .. var tail]:
        File.WriteAllText(path, JsonSerializer.Serialize(tail));
        return 0;
    case ["hold-lock", var path]:
        using (File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Console.WriteLine("READY");
            Console.In.ReadToEnd();
        }
        return 0;
    case ["spawn-child", var pidFile]:
        using (var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "sleep") { UseShellExecute = false })!)
        {
            File.WriteAllText(pidFile, $"{Environment.ProcessId} {child.Id}");
            child.WaitForExit();
        }
        return 0;
    case ["selftest", "--from-dir", var snapshot]:
        string fixture = Path.Combine(snapshot, "fixture-selftest");
        return File.Exists(fixture) ? int.Parse(File.ReadAllText(fixture)) : 0;
    case ["sleep"]:
        Thread.Sleep(Timeout.Infinite);
        return 0;
    case ["exit", var code]:
        return int.Parse(code);
    case ["env", var name]:
        return Environment.GetEnvironmentVariable(name) == Environment.GetEnvironmentVariable("FCFG_TEST_EXPECTED") ? 0 : 1;
    case ["run", "--trial", "--from-dir", _]:
        return Environment.GetEnvironmentVariable("FCFG_TEST_TRIAL") switch
        {
            "throw" => throw new InvalidOperationException("fixture crash"),
            "sleep" => Sleep(),
            var result => int.Parse(result ?? "0")
        };
    case ["install"] or ["run"]:
        File.AppendAllText(Environment.GetEnvironmentVariable("FCFG_TEST_CALLS")!, JsonSerializer.Serialize(args) + "\n");
        return 0;
    default:
        return 2;
}

static int Sleep()
{
    Thread.Sleep(Timeout.Infinite);
    return 0;
}
