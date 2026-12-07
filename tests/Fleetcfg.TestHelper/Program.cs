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
    case ["sleep-locked", var marker]:
        using (File.Open(marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            Thread.Sleep(TimeSpan.FromSeconds(30));
        return 0;
    case ["--version"]:
        // A tool that reads stdin while printing its version. It must see EOF, never the workload's input.
        Console.WriteLine($"helper 1.2.3 stdin={(Console.In.ReadLine() is null ? "closed" : "read")}");
        return 0;
    case ["exit", var code]:
        return int.Parse(code);
    case ["probe", var report, var code, var names, var files, .. var tail]:
        // A workload stand-in. Reports only the test-owned names (comma-separated) and paths ("|"-separated) it is given.
        var seen = new List<string> { "cwd=" + Environment.CurrentDirectory, "pid=" + Environment.ProcessId };
        seen.AddRange(tail.Select(a => "arg=" + a));
        foreach (var name in names.Split(',', StringSplitOptions.RemoveEmptyEntries))
            seen.Add(Environment.GetEnvironmentVariable(name) is { } value ? $"env:{name}={value}" : $"unset:{name}");
        foreach (var file in files.Split('|', StringSplitOptions.RemoveEmptyEntries))
            seen.Add($"file:{file}={File.Exists(file)}");
        File.WriteAllText(report, JsonSerializer.Serialize(seen.ToArray()));
        return int.Parse(code);
    case ["env", var name]:
        return Environment.GetEnvironmentVariable(name) == Environment.GetEnvironmentVariable("FCFG_TEST_EXPECTED") ? 0 : 1;
    case ["run", "--trial", "--from-dir", var dir]:
        // Simulate a release that writes state before returning. Use only fixture-local files.
        var initialize = Path.Combine(dir, "fixture-trial");
        if (File.Exists(initialize))
        {
            var ledger = Path.GetFullPath(Path.Combine(dir, "..", "..", "state.json"));
            var state = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ledger))!;
            state["lastGoodSha"] = "child-state";
            state["futureReleaseField"] = "preserve me";
            File.WriteAllText(ledger, state.ToJsonString());
        }
        return (File.Exists(initialize) ? File.ReadAllText(initialize) : Environment.GetEnvironmentVariable("FCFG_TEST_TRIAL")) switch
        {
            "throw" => throw new InvalidOperationException("fixture crash"),
            "sleep" => Sleep(),
            "tree" => WaitForDescendant(dir),
            var result => int.Parse(result ?? "0")
        };
    case ["install"] or ["run"]:
        File.AppendAllText(Environment.GetEnvironmentVariable("FCFG_TEST_CALLS")!, JsonSerializer.Serialize(args) + "\n");
        return 0;
    default:
        return 2;
}

static int WaitForDescendant(string directory)
{
    var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
    info.ArgumentList.Add("sleep-locked");
    info.ArgumentList.Add(Path.Combine(directory, "descendant.lock"));
    using var child = Process.Start(info)!;
    child.WaitForExit();
    return child.ExitCode;
}

static int Sleep()
{
    Thread.Sleep(Timeout.Infinite);
    return 0;
}
