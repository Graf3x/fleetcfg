using System.Diagnostics;
using System.Text.Json;

namespace Fleetcfg.Tests;

public class TestHelperTests
{
    internal static string Binary => Path.Combine(AppContext.BaseDirectory, "testhelper",
        OperatingSystem.IsWindows() ? "Fleetcfg.TestHelper.exe" : "Fleetcfg.TestHelper");

    internal static ProcessStartInfo Start(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    /// <summary>Starts a copy this process just wrote. Another test's fork can hold it busy for a moment.</summary>
    internal static Process Launch(ProcessStartInfo info) => BoundedProcess.RetryBusyImage(() => Process.Start(info)!);

    [Fact]
    public async Task RunsAloneAfterRenameAndPreservesArguments()
    {
        using var box = new Sandbox();
        var renamed = Path.Combine(box.Home, "agent copy" + Path.GetExtension(Binary));
        File.Copy(Binary, renamed);
        var log = box.HomePath("args.json");
        using var p = Launch(Start(renamed, "argv", log, "", "quoted \"value\""));
        await p.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, p.ExitCode);
        using var args = JsonDocument.Parse(File.ReadAllBytes(log));
        Assert.Equal(["", "quoted \"value\""], args.RootElement.EnumerateArray().Select(a => a.GetString()));
    }
}
