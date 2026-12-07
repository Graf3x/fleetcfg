using System.Xml.Linq;

namespace Fleetcfg.Tests;

public class ScheduleTests
{
    [Fact]
    public async Task InstallWaitsUntilTheActiveRunReleasesItsLock()
    {
        using var box = new Sandbox();
        var host = box.Host("linux");
        // Stop before invoking systemctl, even on a machine that has a real user timer.
        box.HomeFile(".config", "occupied");
        using var active = RunLock.TryAcquire(host);
        Assert.NotNull(active);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new CliServices(_ => { entered.SetResult(); return host; }, TimeProvider.System, new FakeProbe());
        var install = Task.Run(() => Cli.Run(["install"], TextWriter.Null, TextWriter.Null, services),
            TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(install.IsCompleted);
        active.Dispose();
        Assert.Equal(ExitCodes.HostIo, await install.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TaskSpecUsesInteractiveSidAndFiveMinuteRepeat()
    {
        string exe = @"C:\a & b\fleetcfg.exe";
        var task = Schedule.WindowsTask("S-1-5-21-123", exe, new DateTime(2026, 1, 1, 2, 3, 4));
        XNamespace ns = task.Root!.Name.Namespace;
        string Get(string name) => task.Descendants(ns + name).First().Value;
        Assert.Equal(exe, Get("Command"));
        Assert.Equal("run", Get("Arguments"));
        Assert.Equal("InteractiveToken", Get("LogonType"));
        Assert.All(task.Descendants(ns + "UserId"), id => Assert.Equal("S-1-5-21-123", id.Value));
        Assert.Equal("PT15M", Get("ExecutionTimeLimit"));
        Assert.Equal("PT5M", Get("Interval"));
        Assert.Empty(task.Descendants(ns + "Duration"));
        Assert.Equal("IgnoreNew", Get("MultipleInstancesPolicy"));
        Assert.Equal("false", Get("DisallowStartIfOnBatteries"));
        Assert.Equal("false", Get("StopIfGoingOnBatteries"));
    }

    [Fact]
    public void WindowsRegistrarUsesRealSidAndUtf16Xml()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows user task");
        using var box = new Sandbox();
        var commands = new List<string>();
        var schedule = new Schedule(box.Host("windows"), (file, args) =>
        {
            commands.Add(string.Join(" ", args.Take(3)));
            if (args[0] == "/Create")
            {
                var bytes = File.ReadAllBytes(args[Array.IndexOf(args, "/XML") + 1]);
                Assert.Equal((byte)0xff, bytes[0]);
                Assert.Equal((byte)0xfe, bytes[1]);
                Assert.Contains("/F", args);
            }
            return (0, "");
        });
        schedule.Install();
        schedule.Install();
        schedule.Uninstall();
        Assert.Equal(["/Create /TN fleetcfg", "/Create /TN fleetcfg", "/Delete /TN fleetcfg"], commands);
    }

    [Fact]
    public void LinuxUnitsInstallTwiceAndUninstallTwice()
    {
        using var box = new Sandbox();
        var commands = new List<string>();
        var schedule = new Schedule(box.Host(), (file, args) =>
        {
            commands.Add(file + " " + string.Join(" ", args));
            return (0, "");
        });
        schedule.Install();
        schedule.Install();
        var units = box.HomePath(".config/systemd/user");
        Assert.Equal(2, Directory.GetFiles(units).Length);
        Assert.Contains("OnUnitActiveSec=5min", File.ReadAllText(Path.Combine(units, "fleetcfg.timer")));
        Assert.Contains("TimeoutStartSec=15min", File.ReadAllText(Path.Combine(units, "fleetcfg.service")));
        Assert.Contains("systemctl --user enable --now fleetcfg.timer", commands);
        schedule.Uninstall();
        schedule.Uninstall();
        Assert.Empty(Directory.GetFiles(units));
    }
}
