namespace Fleetcfg.Tests;

public class WhenEvaluatorTests
{
    private static WhenEvaluator Make(Sandbox box, string os = "linux", string host = "navistudio", params string[] roles)
    {
        HostContext h = box.Host(os, host);
        return new WhenEvaluator(h, ["default", .. roles], new ToolResolver(h, new Dictionary<string, ToolSpec>(), new FakeProbe()));
    }

    [Fact]
    public void Missing_when_always_applies()
    {
        using var box = new Sandbox();
        Assert.Null(Make(box).WhyNot(null));
        Assert.Null(Make(box).WhyNot(new WhenSpec()));
    }

    [Fact]
    public void Os_must_match_any_listed()
    {
        using var box = new Sandbox();
        Assert.Null(Make(box, os: "windows").WhyNot(new WhenSpec { Os = ["linux", "WINDOWS"] }));
        Assert.Equal("when.os: this host is linux", Make(box).WhyNot(new WhenSpec { Os = ["windows"] }));
    }

    [Fact]
    public void Hosts_and_roles_match_case_insensitively()
    {
        using var box = new Sandbox();
        var w = Make(box, host: "navistudio", roles: "command-center");
        Assert.Null(w.WhyNot(new WhenSpec { Hosts = ["NaviStudio"] }));
        Assert.Null(w.WhyNot(new WhenSpec { Roles = ["Command-Center"] }));
        Assert.Null(w.WhyNot(new WhenSpec { Roles = ["default"] }));
        Assert.NotNull(w.WhyNot(new WhenSpec { Roles = ["worker"] }));
        Assert.NotNull(w.WhyNot(new WhenSpec { Hosts = ["minisserver"] }));
    }

    [Fact]
    public void Every_present_field_must_match()
    {
        using var box = new Sandbox();
        var w = Make(box, os: "linux");
        Assert.NotNull(w.WhyNot(new WhenSpec { Os = ["linux"], Hosts = ["elsewhere"] }));
    }

    [Fact]
    public void Empty_list_matches_nothing()
    {
        using var box = new Sandbox();
        Assert.NotNull(Make(box).WhyNot(new WhenSpec { Os = [] }));
    }

    [Fact]
    public void Tools_match_when_any_is_present()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(box.HomePath(".claude"));
        var w = Make(box);
        Assert.Null(w.WhyNot(new WhenSpec { Tools = ["codex", "claude"] }));
        Assert.Equal("when.tools: none of codex found", w.WhyNot(new WhenSpec { Tools = ["codex"] }));
    }

    [Fact]
    public void Roles_are_default_plus_the_hosts_entry()
    {
        using var box = new Sandbox();
        var m = new Manifest { Hosts = { ["NaviStudio"] = ["command-center"], ["other"] = ["worker"] } };
        Assert.Equal(["default", "command-center"], WhenEvaluator.RolesFor(m, box.Host(hostname: "navistudio")));
        Assert.Equal(["default"], WhenEvaluator.RolesFor(m, box.Host(hostname: "unknown")));
    }
}
