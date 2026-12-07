using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Fleetcfg;

internal sealed class Schedule(HostContext host, Func<string, string[], (int Code, string Output)> execute)
{
    private const string Job = "fleetcfg";
    private string Unit(string suffix) => Path.Combine(host.Home, ".config", "systemd", "user", Job + suffix);

    private static string Template(string name)
    {
        using var reader = new StreamReader(typeof(Schedule).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded template: {name}"));
        return reader.ReadToEnd();
    }

    internal static XDocument WindowsTask(string sid, string exe, DateTime start)
    {
        var xml = XDocument.Parse(Template("fleetcfg-task.xml"));
        var ns = xml.Root!.Name.Namespace;
        foreach (var id in xml.Descendants(ns + "UserId")) id.Value = sid;
        xml.Descendants(ns + "Command").Single().Value = exe;
        xml.Descendants(ns + "StartBoundary").Single().Value = start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        return xml;
    }

    public string Install()
    {
        if (host.IsWindows)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var user = WindowsIdentity.GetCurrent();
            var xml = WindowsTask(user.User!.Value, Path.Combine(host.StateDir, "bin", "fleetcfg.exe"), DateTime.Now.AddMinutes(1));
            string temp = Path.GetTempFileName();
            try
            {
                using (var writer = XmlWriter.Create(temp, new XmlWriterSettings { Encoding = Encoding.Unicode }))
                    xml.Save(writer);
                Require("schtasks.exe", "/Create", "/TN", Job, "/XML", temp, "/F");
            }
            finally { File.Delete(temp); }
        }
        else
        {
            foreach (var ext in new[] { ".service", ".timer" })
                AtomicFile.Write(Unit(ext), Encoding.UTF8.GetBytes(Template(Job + ext)));
            Require("systemctl", "--user", "daemon-reload");
            Require("systemctl", "--user", "enable", "--now", Job + ".timer");
            if (execute("loginctl", ["enable-linger", Environment.UserName]).Code != 0)
                return $"Timer installed. To run before login: sudo loginctl enable-linger {Environment.UserName}";
        }
        return "fleetcfg schedule installed";
    }

    public void Uninstall()
    {
        if (host.IsWindows)
        {
            var result = execute("schtasks.exe", ["/Delete", "/TN", Job, "/F"]);
            string missing = new Win32Exception(2).Message.TrimEnd('.');
            if (result.Code != 0 && !result.Output.Contains(missing, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"schtasks: {result.Output}");
        }
        else
        {
            if (File.Exists(Unit(".timer"))) Require("systemctl", "--user", "disable", "--now", Job + ".timer");
            File.Delete(Unit(".timer"));
            File.Delete(Unit(".service"));
            Require("systemctl", "--user", "daemon-reload");
        }
    }

    private void Require(string file, params string[] args)
    {
        var result = execute(file, args);
        if (result.Code != 0) throw new IOException($"{file} exited {result.Code}: {result.Output.Trim()}");
    }

    internal static (int, string) Command(string file, string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        try
        {
            using var p = Process.Start(info)!;
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { Task.WhenAll(p.WaitForExitAsync(), output, error).WaitAsync(timeout.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                if (!p.HasExited) p.Kill(entireProcessTree: true);
                throw new IOException($"{file} timed out");
            }
            return (p.ExitCode, output.Result + error.Result);
        }
        catch (Win32Exception e) { throw new IOException($"Cannot run {file}: {e.Message}", e); }
    }

    internal static int Configure(bool install, string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        if (args.Length != 0) { stderr.WriteLine(Cli.Usage); return ExitCodes.Invalid; }
        var host = services.DetectHost(null);
        using var held = install ? RunLock.WaitFor(host, TimeSpan.FromSeconds(30)) : RunLock.TryAcquire(host);
        if (held is null) { stderr.WriteLine("fleetcfg is busy"); return ExitCodes.Busy; }
        var schedule = new Schedule(host, Command);
        if (install) stdout.WriteLine(schedule.Install());
        else { schedule.Uninstall(); stdout.WriteLine("fleetcfg schedule removed"); }
        return ExitCodes.Ok;
    }
}
