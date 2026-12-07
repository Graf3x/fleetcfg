using System.Diagnostics;
using System.Security.Cryptography;

namespace Fleetcfg.Tests;

public class BootstrapTests
{
    private static async Task<(int Code, string Error)> Invoke(Sandbox box)
    {
        bool win = OperatingSystem.IsWindows();
        string script = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../install", win ? "install.ps1" : "install.sh"));
        var info = win ? TestHelperTests.Start("powershell.exe", "-NoProfile", "-NonInteractive", "-Command", "iex ([Console]::In.ReadToEnd())")
                       : TestHelperTests.Start("sh");
        info.Environment["FCFG_RELEASE_BASE"] = box.Repo;
        info.Environment["FCFG_HOME"] = box.Home;
        info.Environment["FCFG_TEST_CALLS"] = box.HomePath("calls.jsonl");
        using var p = Process.Start(info)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteAsync(File.ReadAllText(script).Replace("\r\n", "\n"));
        p.StandardInput.Close();
        await p.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (p.ExitCode, await stderr + await stdout);
    }

    [Theory]
    [InlineData("install")]
    [InlineData("mismatch")]
    [InlineData("duplicate")]
    [InlineData("repair")]
    public async Task VerifiesAssetBeforeRunningIt(string scenario)
    {
        using var box = new Sandbox();
        var win = OperatingSystem.IsWindows();
        string name = win ? "fleetcfg-win-x64.exe" : "fleetcfg-linux-x64";
        string dest = box.HomePath(".fleetcfg/bin/fleetcfg" + (win ? ".exe" : ""));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        string previous = box.HomePath(".fleetcfg/bin/fleetcfg.prev" + (win ? ".exe" : ""));
        if (scenario == "repair") File.Copy(TestHelperTests.Binary, previous);
        else
        {
            var asset = Path.Combine(box.Repo, name);
            File.Copy(TestHelperTests.Binary, asset);
            var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asset))).ToLowerInvariant();
            string line = $"{(scenario == "mismatch" ? new string('0', 64) : digest)}  {name}\n";
            box.RepoFile("SHA256SUMS", scenario == "duplicate" ? line + line : line);
            if (scenario != "install") File.WriteAllText(dest, "keep");
        }
        var result = await Invoke(box);
        if (scenario is "duplicate" or "mismatch")
        {
            Assert.NotEqual(0, result.Code);
            Assert.Equal("keep", File.ReadAllText(dest));
            Assert.False(File.Exists(box.HomePath("calls.jsonl")));
            return;
        }
        Assert.True(result.Code == 0, result.Error);
        Assert.Equal(["[\"install\"]", "[\"run\"]"], File.ReadAllLines(box.HomePath("calls.jsonl")));
        Assert.True(File.Exists(dest));
    }
}
