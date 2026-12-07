namespace Fleetcfg.Tests;

public class CliTests
{
    private static (int Code, string Out, string Err) Run(Sandbox box, params string[] args)
    {
        var services = new CliServices(
            home => new HostContext(home ?? box.Home, "linux", "testhost", []),
            new FixedClock(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)),
            new FakeProbe());
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = Cli.Run(args, stdout, stderr, services);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void No_args_or_unknown_command_prints_usage_and_exits_2()
    {
        using var box = new Sandbox();
        Assert.Equal(ExitCodes.Invalid, Run(box).Code);
        var (code, _, err) = Run(box, "frobnicate");
        Assert.Equal(ExitCodes.Invalid, code);
        Assert.Contains("usage:", err);
    }

    [Fact]
    public void Version_flag_prints_the_build_version()
    {
        using var box = new Sandbox();
        var (code, output, _) = Run(box, "--version");
        Assert.Equal(ExitCodes.Ok, code);
        Assert.Equal(BuildInfo.Version, output.Trim());
    }

    [Fact]
    public void Apply_requires_from_dir()
    {
        using var box = new Sandbox();
        var (code, _, err) = Run(box, "apply", "--home", box.Home);
        Assert.Equal(ExitCodes.Invalid, code);
        Assert.Contains("--from-dir is required", err);
    }

    [Fact]
    public void Apply_prints_one_line_per_target_and_a_summary()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");
        box.RepoFile("a.md", "x");

        var (code, output, _) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("created    file:~/a.md", output);
        Assert.Contains("1 targets: 1 created", output);
    }

    [Fact]
    public void Dry_run_says_so_and_writes_nothing()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");
        box.RepoFile("a.md", "x");

        var (code, output, _) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home, "--dry-run");

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("dry run", output);
        Assert.False(File.Exists(box.HomePath("a.md")));
    }

    [Fact]
    public void Invalid_commit_exits_2_with_the_errors()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "missing.md", "dest": "~/a.md" } ] }""");
        var (code, _, err) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home);
        Assert.Equal(ExitCodes.Invalid, code);
        Assert.Contains("missing.md does not exist", err);
    }

    [Fact]
    public void Newer_schema_exits_3()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "version": "9.0.0", "schema": 99 } }""");
        var (code, _, err) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home);
        Assert.Equal(ExitCodes.NeedsUpgrade, code);
        Assert.Contains("needs-upgrade", err);
    }

    [Fact]
    public void Refused_target_exits_1()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "c.json" } ] }""");
        box.RepoFile("c.json", """{ "a": 1 }""");
        box.HomeFile("c.json", "{ /* comment */ }");
        var (code, output, _) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home);
        Assert.Equal(ExitCodes.TargetErrors, code);
        Assert.Contains("refused", output);
    }

    [Fact]
    public void Apply_exits_4_and_writes_nothing_while_another_run_holds_the_lock()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");
        box.RepoFile("a.md", "x");
        using RunLock? other = RunLock.TryAcquire(box.Host());
        Assert.NotNull(other);

        var (code, _, err) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home);

        Assert.Equal(ExitCodes.Busy, code);
        Assert.Contains("run.lock", err);
        Assert.False(File.Exists(box.HomePath("a.md")));
    }

    [Fact]
    public void Null_entries_in_the_manifest_exit_2()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ null ] }""");
        Assert.Equal(ExitCodes.Invalid, Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home).Code);
    }

    public static TheoryData<Exception, int> Unexpected => new()
    {
        { new IOException("disk full"), ExitCodes.HostIo },
        { new UnauthorizedAccessException("denied"), ExitCodes.HostIo },
        { new InvalidOperationException("bug"), ExitCodes.Internal },
    };

    [Theory]
    [MemberData(nameof(Unexpected))]
    public void Exceptions_outside_a_target_map_to_host_io_or_internal(Exception thrown, int expected)
    {
        using var box = new Sandbox();
        var services = new CliServices(_ => throw thrown, TimeProvider.System, new FakeProbe());

        int code = Cli.Run(["apply", "--from-dir", box.Repo], new StringWriter(), new StringWriter(), services);

        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData(ExitCodes.Ok, false)]
    [InlineData(ExitCodes.TargetErrors, false)]
    [InlineData(ExitCodes.Invalid, false)]
    [InlineData(ExitCodes.Busy, false)]
    [InlineData(ExitCodes.HostIo, false)]
    [InlineData(69, false)]
    [InlineData(ExitCodes.Internal, true)]
    [InlineData(137, true)]            // Linux: killed by SIGKILL
    [InlineData(unchecked((int)0xC0000005), true)] // Windows: access violation
    public void Only_70_and_above_or_a_crash_status_is_a_binary_failure(int code, bool binary) =>
        Assert.Equal(binary, ExitCodes.IsBinaryFailure(code));

    [Theory]
    [InlineData("""{ "a": 1, "a": 2 }""")]
    [InlineData("""{ "": 1 }""")]
    [InlineData("""{ "rows": [ { "": 1 } ] }""")]
    public void A_bad_member_name_in_a_fragment_is_a_config_error_and_nothing_is_written(string fragment)
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        box.RepoFile("frag.json", fragment);
        box.RepoFile("fleetcfg.jsonc", """
            { "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ],
              "merges": [ { "file": "~/c.json", "fragment": "frag.json" } ] }
            """);

        var (code, _, err) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home);

        Assert.Equal(ExitCodes.Invalid, code);
        Assert.False(ExitCodes.IsBinaryFailure(code));
        Assert.Contains("frag.json", err);
        Assert.False(File.Exists(box.HomePath("a.md")));
        Assert.False(File.Exists(box.HomePath("c.json")));
        Assert.False(File.Exists(box.HomePath(".fleetcfg/state.json")));
    }

    [Fact]
    public void An_invalid_state_record_is_ignored_noted_and_prunes_nothing()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {} }""");
        box.HomeFile("c.json", """{ "a": 1 }""");
        box.HomeFile(".fleetcfg/state.json", """
            { "targets": { "file:~/c.json": { "kind": "merge", "leaves": [null] } } }
            """);

        var (code, output, _) = Run(box, "apply", "--from-dir", box.Repo, "--home", box.Home);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("file:~/c.json", output);
        Assert.Contains("invalid state.json record", output);
        Assert.Equal("""{ "a": 1 }""", box.ReadHome("c.json"));
    }
}
