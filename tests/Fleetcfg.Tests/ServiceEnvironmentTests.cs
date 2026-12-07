using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Fleetcfg.Tests;

public class ServiceEnvironmentTests
{
    [Fact]
    public void RotatesRevokesAndPreservesUnownedBytesAndPrivatePermissions()
    {
        using var box = new Sandbox();
        const string preserved = "# café\r\nOTHER='quoted # text'\r\n";
        var path = box.HomeFile(".t3/service.env", preserved);
        var state = new State();
        var host = box.Host();
        bool Write(Dictionary<string,string> values) => ServiceEnvironment.Merge(host, state, values);
        Assert.True(Write(new() { ["CANARY"] = "abc_12-xy+z/1=.v:a@b" }));
        Assert.Contains("CANARY=\"abc_12-xy+z/1=.v:a@b\"\r\n", File.ReadAllText(path));
        var mtime = File.GetLastWriteTimeUtc(path);
        Assert.False(Write(new() { ["CANARY"] = "abc_12-xy+z/1=.v:a@b" }));
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(path));
        if (OperatingSystem.IsWindows())
        {
            var acl = new FileInfo(path).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);
            var rule = Assert.Single(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
            using var identity = WindowsIdentity.GetCurrent();
            Assert.Equal(identity.User, rule.IdentityReference);
        }
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.True(Write(new() { ["CANARY"] = "two" }));
        Assert.True(Write([]));
        Assert.Equal(Encoding.UTF8.GetBytes(preserved), File.ReadAllBytes(path));
        Assert.Empty(state.OwnedEnvNames);
    }

    [Theory]
    [InlineData("PATH", "ok")]
    [InlineData("t3code_home", "ok")]
    [InlineData("T3_BOOT_SERVICE_UNIT", "ok")]
    [InlineData("CANARY", "a b")]
    [InlineData("CANARY", "abc\nxyz")]
    [InlineData("CANARY", "abc\"xyz")]
    [InlineData("CANARY", "café")]
    public void RejectsWholeDeliveryWithoutLeakingValue(string name, string value)
    {
        using var box = new Sandbox();
        var state = new State { OwnedEnvNames = ["OLD"] };
        var path = box.HomeFile(".t3/service.env", "OLD=\"one\"\n");
        var e = Assert.Throws<DeliveryException>(() =>
            ServiceEnvironment.Merge(box.Host(), state, new() { ["OLD"]="two", [name]=value }));
        Assert.Contains(name, e.Message);
        Assert.DoesNotContain(value, e.Message);
        Assert.Equal("OLD=\"one\"\n", File.ReadAllText(path));
        Assert.Equal(["OLD"], state.OwnedEnvNames);
    }

    [Theory]
    [InlineData("CANARY=user\n")]
    [InlineData("export CANARY = 'user'\n")]
    [InlineData("UNRELATED=\"unfinished\nCANARY=user")]
    public void AmbiguousOrUnownedAssignmentsSurvive(string original)
    {
        using var box = new Sandbox();
        var path = box.HomeFile(".t3/service.env", original);
        Assert.Throws<DeliveryException>(() => ServiceEnvironment.Merge(box.Host(), new State(), new() { ["CANARY"]="next" }));
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void PendingExpiresAfterLaterLauncherStartOrAtOriginal24HourDeadline()
    {
        var state = new State();
        var changed = DateTimeOffset.UtcNow;
        ServiceEnvironment.RestartPending(state, changed, changed, null);
        ServiceEnvironment.RestartPending(state, null, changed.AddHours(23), null);
        Assert.Contains(Engine.T3RestartPending, state.Pending);
        ServiceEnvironment.RestartPending(state, null, changed.AddHours(24), null);
        Assert.DoesNotContain(Engine.T3RestartPending, state.Pending);
        ServiceEnvironment.RestartPending(state, changed, changed.AddDays(2), changed.AddSeconds(-1));
        Assert.Contains(Engine.T3RestartPending, state.Pending);
        ServiceEnvironment.RestartPending(state, null, changed.AddDays(2), changed.AddSeconds(1));
        Assert.DoesNotContain(Engine.T3RestartPending, state.Pending);
    }
}
