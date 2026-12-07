# M1 plan: the local engine

Author: opus. Scope: milestone M1 from `docs/plans/2026-12-06-fleetcfg-design.md`, which is the contract.
Revised in round 4 to follow `DECISIONS.md` (O2, O3, O7, O8), the design's updated "Tool presence" text, and the scaffold and CI from `plan-m0.md`.
Revised again in round 5 for astra's review (`review-astra-on-m1.md`) and DECISIONS R3. The **Review disposition** table at the end lists each finding and what this plan did about it.

**M1 acceptance (from the design).** On a fixture repo and a fake home:
- a second apply writes nothing;
- dropping one key and one skill from the repo removes only those;
- a hand-added key stays byte-identical;
- a bad T3 fragment leaves the file byte-identical.

CI builds both AOT binaries.

**This code has been run.** Every task below was written and executed in a scratch copy before this plan was written:
- **Per task:** each task's test was first run against only the earlier tasks' code. It failed with the compile error quoted in its step 2, then passed once that task's code was added.
- **Starting point:** the replay started from M0's scaffold exactly as `plan-m0.md` Task 1 leaves it, including its `Program.cs`, `BuildInfo.cs` and `BuildInfoTests.cs`, plus the Task 0 additions.
- **Full suite:** all 182 tests (181 from M1 and M0's one) pass on Windows 11 (.NET SDK 10.0.115), with none skipped. On Linux (`mcr.microsoft.com/dotnet/sdk:10.0`), 181 pass and 1 is skipped: the locked-file test, which needs Windows.
- **AOT:** `dotnet publish -r win-x64` and `-r linux-x64` both succeed with `PublishAot` and warnings as errors. Both native binaries print `0.0.0-dev` for `--version` and pass the smoke fixture from Task 18. Copy the code exactly; nothing in it is pseudo-code.

---

## Interfaces

Everything lives in namespace `Fleetcfg` in the `src/Fleetcfg` project, which builds `fleetcfg.exe` or `fleetcfg`. M2–M5 call only what this section lists. Each signature is copied from the code in the tasks.

### Host and paths

```csharp
public sealed record HostContext(string Home, string Os, string Hostname, IReadOnlyList<string> PathDirs)
{
    public bool IsWindows { get; }                      // Os == "windows"
    public string StateDir { get; }                     // <Home>/.fleetcfg
    public static HostContext Detect(string? homeOverride = null); // real machine; Os "windows"|"linux"; Hostname lower-case, no domain
    public string Expand(string tildePath);             // "~/a/b" -> <Home>/a/b ; throws ManifestException otherwise
    public StringComparer PathComparer { get; }         // OrdinalIgnoreCase on Windows, Ordinal elsewhere; use it for every path or target-id key
}
public static class TildePath { string Relative(string); string Normalize(string); } // "~/..." only; no ".", "..", or ":" in a segment
public static class RepoPath  { string Resolve(string repoDir, string relative); }    // no ":"; full path must stay inside the repo
public static class AtomicFile { void Write(string path, byte[] bytes); }            // temp + flush + File.Move(overwrite)
public static class BuildInfo  { string Version; }                                  // from M0; "0.0.0-dev" unless -p:Version=
```

### Errors

```csharp
public class ManifestException(string message) : Exception;                 // nothing was written
public sealed class CommitInvalidException(IReadOnlyList<string> errors) : ManifestException { IReadOnlyList<string> Errors; }
public sealed class SchemaTooNewException(AgentSection agent) : ManifestException { AgentSection Agent; } // message starts "needs-upgrade:"
```

### Manifest

```csharp
public static class ManifestLoader
{
    public const string FileName = "fleetcfg.jsonc";
    public const int SupportedSchema = 1;
    public static AgentSection ReadAgent(string repoDir); // only "agent"; works even if the rest is invalid or newer
    public static Manifest Load(string repoDir);          // schema gate, then strict parse; throws SchemaTooNew / CommitInvalid / ManifestException
}
public sealed class Manifest
{
    AgentSection Agent; string? Hub;  // Hub is authoritative (O3); Load rejects a non-http(s) URL
    Dictionary<string,string[]> Hosts; Dictionary<string,ToolSpec> Tools;
    List<FileSpec> Files; SkillsSpec? Skills; List<MergeSpec> Merges; List<EnsureSpec> Ensures;  // Ensures: parsed in M1, run in M5
}
public sealed class AgentSection { string? Version; int Schema = 1; Dictionary<string,JsonElement>? Extra; }
public sealed class WhenSpec     { string[]? Os, Roles, Hosts, Tools; }
public sealed class ToolSpec     { string[] Candidates; string? MinVersion; }
public sealed class FileSpec     { string Src, Dest; WhenSpec? When; }
public sealed class MergeSpec    { string File, Fragment; string? Validate; WhenSpec? When; }   // Validate: null | "t3-settings"
public sealed class SkillsSpec   { string Src = "skills"; Dictionary<string,string> To; }
public sealed class SkillMeta    { string[]? To, Roles; }                                      // skills/<name>/fleetcfg.skill.json
public sealed class EnsureSpec   { string Tool; string[] Check; string? Match; string[] Run; string? Timeout; WhenSpec? When; }
```

### Tools and `when`

```csharp
public interface IToolProbe { string? VersionOutput(string path); }   // "<path> --version" output, or null
public sealed class ProcessToolProbe : IToolProbe;                    // real one: 10 s limit, no window
public sealed record ToolResolution(string Name, string? Path, Version? Version, string? SkipReason) { bool IsResolved; }
public sealed class ToolResolver(HostContext host, IReadOnlyDictionary<string, ToolSpec> specs, IToolProbe probe)
{
    public ToolResolution Resolve(string tool);   // for ensures (M5): runnable binary meeting minVersion; SkipReason "tool not found" | "tool too old: <v> at <path>"
    public bool IsPresent(string tool);           // for "when": CLI on PATH, or ~/.<tool> exists; never runs the tool
    public static IEnumerable<string> ExpandBraces(string s);
    public static Version? ParseVersion(string text);
}
public sealed class WhenEvaluator(HostContext host, IReadOnlyList<string> roles, ToolResolver tools)
{
    public string? WhyNot(WhenSpec? when);        // null = applies
    public static IReadOnlyList<string> RolesFor(Manifest m, HostContext host); // "default" + hosts[hostname]
}
```

### Plan

```csharp
public abstract record TargetPlan(string Id, string? NotApplicable) { bool Applies; }
public sealed record FileTarget (string Id, string? NotApplicable, string Source, string Dest);
public sealed record MergeTarget(string Id, string? NotApplicable, string Dest, JsonObject Fragment, string? Validate);
public sealed record SkillTarget(string Id, string? NotApplicable, string Name, string Source, string Dest);
public sealed record Removal(string Id, string Kind, string Dest, TargetState Recorded);
public sealed record Plan(string RepoDir, Manifest Manifest, IReadOnlyList<string> Roles,
    IReadOnlyList<TargetPlan> Targets, IReadOnlyList<Removal> Removals,
    IReadOnlyList<string> SecretNames,   // ${NAME}s referenced by applicable t3-settings fragments, sorted, distinct
    ToolResolver Tools);                 // the resolver used while planning; reuse it in M5
public static class TargetIds { const string File = "file", Merge = "merge", Skill = "skill";
    string Make(string kind, string normalizedTilde); (string Kind, string TildePath) Parse(string id); }   // "merge:~/.claude/settings.json"
public static class Planner { Plan Build(string repoDir, Manifest m, HostContext host, State previous, ToolResolver tools); }
```

### Engine, state, CLI

```csharp
public sealed class Engine(HostContext host, TimeProvider clock, IToolProbe probe)
{
    public const string T3RestartPending = "t3: restart pending";
    public HostContext Host { get; }
    public Plan Plan(string repoDir, State previous);                                 // no writes; selftest (M3) = this
    public ApplyReport Apply(string repoDir, bool dryRun, string? commit = null);     // load state, plan, apply, save state unless dryRun
    public ApplyReport Apply(Plan plan, State previous, bool dryRun, string? commit = null);  // removals first, then targets
}
public sealed record ApplyReport(bool DryRun, IReadOnlyList<TargetResult> Results,
    IReadOnlyList<string> Pending, IReadOnlyList<string> SecretNames) { bool Ok; }   // Ok = no Refused/Failed
[JsonConverter(typeof(CamelCaseEnumConverter<TargetStatus>))]   // "unchanged", "refused", ... (O7)
public enum TargetStatus { Unchanged, Created, Updated, Removed, Skipped, Refused, Failed }
public sealed class CamelCaseEnumConverter<TEnum> : JsonStringEnumConverter<TEnum>;  // reuse it for any enum M2–M5 put into JSON
public sealed record TargetResult(string Id, TargetStatus Status, string? Message = null);

public sealed class State          // ~/.fleetcfg/state.json; M2–M5 ADD PROPERTIES HERE (nullable or defaulted)
{
    string? Commit; DateTimeOffset? AppliedAt;
    Dictionary<string, TargetState> Targets;   // ownership ledger; only the engine writes it
    List<TargetResult> Results; List<string> Pending;
}
public sealed class TargetState { string Kind; List<string>? Leaves; string? Validate; }  // Validate: the merge's validator, e.g. "t3-settings"
public static class StateStore
{
    string PathFor(HostContext host); State Load(HostContext host); // missing or corrupt -> new State(); keys use host.PathComparer; nulls dropped
    State Clone(State state); void Save(HostContext host, State state);
}

public static class SecretScan
{
    List<string> Check(JsonNode fragment, string fragmentName, bool allowReferences);
    SortedSet<string> ReferencedNames(JsonNode fragment);
    bool LooksLikeSecret(string value);
}
public static class T3SettingsValidator { const string Name = "t3-settings"; List<string> Validate(JsonObject settings, IEnumerable<string> ownedServers); }

public static class ExitCodes      // R3: below 70 = the binary worked, something else didn't; 70+ = the binary failed
{
    const int Ok = 0, TargetErrors = 1, Invalid = 2, NeedsUpgrade = 3, Busy = 4, HostIo = 5;  // M2–M5 add theirs in 6–69
    const int Internal = 70;                     // unhandled exception
    bool IsBinaryFailure(int code);              // code >= 70 || code < 0 (a Windows crash status); M2's revert counter uses only this
}
public sealed class RunLock : IDisposable      // ~/.fleetcfg/run.lock, FileShare.None; never deleted
{
    static string PathFor(HostContext host);
    static RunLock? TryAcquire(HostContext host); // null = another run holds it
}
public sealed record CliServices(Func<string?, HostContext> DetectHost, TimeProvider Clock, IToolProbe Probe)
{ public static CliServices Default { get; } }
public static class Cli
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, CliServices? services = null); // also handles "--version"; IOException -> 5, other exception -> 70
    public static void Print(ApplyReport report, HostContext host, TextWriter w);
    // private Commands dictionary: M2–M5 add "run", "status", "exec", "selftest", "install", "uninstall" there.
}
```

### Contract notes for M2–M5

- **Calling the engine from `run` and `exec`.** Use `new Engine(HostContext.Detect(), TimeProvider.System, new ProcessToolProbe()).Apply(snapshotDir, dryRun: false, commit: sha)`. Wrap the call in `using RunLock? held = RunLock.TryAcquire(host)`, and exit `ExitCodes.Busy` if that returns null. `apply` already does this. The engine itself never locks, so `run` must not call `Cli.Run(["apply", ...])` while holding the lock.
- **Exit codes and the revert counter (R3).** Every new code a command returns for a config, network, hub or host problem goes in 6–69. M2 counts a run toward revert only when `ExitCodes.IsBinaryFailure(code)` is true. That covers 70 (`Internal`), Task Scheduler's time-limit result, Linux `128+signal`, and negative Windows crash statuses. `Busy` (4) and `HostIo` (5) never count.
- **Exceptions.** Before any write, `Engine.Apply` throws `SchemaTooNewException` (self-update, then exit 3) or `CommitInvalidException`/`ManifestException` (keep last-good, exit 2). When either is thrown, nothing on disk has changed, and that includes `state.json`.
- **Selftest (M3).** `selftest --from-dir` is `engine.Plan(dir, StateStore.Load(host))` inside the same try/catch. No new engine code is needed.
- **State.** `Engine.Apply` starts from `StateStore.Clone(previous)` and overwrites only `Commit` (when a commit is passed), `AppliedAt`, `Targets`, `Results` and `Pending`. A property M2–M5 adds to `State` survives every apply. Add it as a nullable or defaulted auto-property; source generation picks it up with no other change.
- **Secrets (M4).** `ApplyReport.SecretNames` (also `Plan.SecretNames`) is the list to send in `/v1/sync`. `ApplyReport.Pending` contains `Engine.T3RestartPending` when this run changed a `t3-settings` file: a merge target was created or updated, or a removal took managed keys out of it. M4 adds a note of its own when `service.env` changes, and decides how long a note persists.
- **Ensures (M5).** `plan.Manifest.Ensures`, `new WhenEvaluator(engine.Host, plan.Roles, plan.Tools).WhyNot(e.When)` and `plan.Tools.Resolve(e.Tool)`. Use `Resolve`, not `IsPresent`. A null `Path` plus `SkipReason` is the `skipped (...)` report.
- **Status strings (O7).** `state.json` stores statuses as camelCase strings (`"unchanged"`, `"created"`, `"refused"`, and so on). Serialize `TargetResult` in the `/v1/sync` body with the same type, and the converter on the enum gives the same strings in the hub's source-generated context with no other setting.
- **Hub URL (O3).** `plan.Manifest.Hub` is the hub URL. `ManifestLoader.Load` has already rejected anything that isn't an absolute http(s) URL. M2/M4 apply the `FCFG_HUB` override; the engine never reads environment variables.
- **`--version`.** `Cli.Run` answers `--version` with `BuildInfo.Version`, which keeps M0's CI smoke step working after Task 16 replaces `Program.cs`.

### Reconciliation with `plan-m2-m5.md`

Astra wrote against provisional names; these are the real ones.

| Astra's provisional binding | Actual M1 API |
|---|---|
| `Manifest.ReadBootstrap(path)` returning `Version`, `Schema` | `ManifestLoader.ReadAgent(repoDir)` returning `AgentSection { Version, Schema }` |
| `Manifest.Load(path)` | `ManifestLoader.Load(repoDir)` (`repoDir` is the snapshot folder, not the file) |
| `ApplyEngine.Apply(repo, home, dryRun)` | `new Engine(HostContext.Detect(home), clock, probe).Apply(repoDir, dryRun, commit)` returning `ApplyReport` |
| "selected target fragments after dry planning" | `Engine.Plan(repoDir, state).Targets.OfType<MergeTarget>()` (`.Fragment`), plus `Plan.SecretNames` |
| "changed-T3-files indicator after real apply" | `ApplyReport.Pending.Contains(Engine.T3RestartPending)` |
| `ToolResolver.Resolve(name)` | same name: `ToolResolver.Resolve(string)` returning `ToolResolution`. Reuse `Plan.Tools`. |
| `State.Load(home)` / `Save(home)` and `StateJsonContext.cs` | `StateStore.Load(host)` / `StateStore.Save(host, state)`. The context is `StateJsonContext`, which lives (internal) in `State.cs`. |
| `src/Fleetcfg/Program.cs` command wiring | `Cli.Commands` in `src/Fleetcfg/Cli.cs`. `Program.cs` stays one line. |

---

## Conventions for every task

- **Repo root** is `S:\source\fleetcfg\`. Paths below are relative to it. Commands run from the repo root in PowerShell or bash. They are identical in both.
- **Running one test class:**

  ```
  dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.<ClassName>"
  ```

  A pass prints `total: N` and `failed: 0`. Run the whole suite with `dotnet test`. Both need the Microsoft.Testing.Platform runner that M0 sets in `global.json`; the old VSTest runner refuses xunit.v3 on the .NET 10 SDK. Full-suite totals below include M0's one `BuildInfoTests` test.
- **Failing step (step 2).** For every task except 17, step 2 fails at *compile time*, because the test names a type that doesn't exist yet. That counts as the red step. The expected error is quoted for each task.
- **Test paths.** Tests write paths with `/`. The `Sandbox` helper converts them to OS separators, so the same tests pass on Windows and Linux.
- **Files are complete.** Every code block is a whole file. Create it exactly as shown; don't merge it into something else.
- **Commits.** Conventional commit subjects; no attribution lines. Commit only the files the task lists.

---

## Task 0: add M1's build settings to M0's scaffold

M0 (`plan-m0.md` Task 1) creates `global.json` with the Microsoft.Testing.Platform runner, `Directory.Build.props` (including `<Version>0.0.0-dev</Version>`), `fleetcfg.slnx`, both projects, `BuildInfo.cs`, a `Program.cs` that answers `--version`, and `BuildInfoTests.cs`. Keep all of it. Don't add a `<Version>` anywhere; release builds pass `-p:Version=`. M1 needs three more settings, which M0 left out because it has no JSON code yet.

**Files**
- modify `src/Fleetcfg/Fleetcfg.csproj`
- modify `tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj`

**Step 1: check that M0 is in place.**

```
dotnet test
```

Expected: `total: 1`, `failed: 0` (M0's `BuildInfoTests`). If this fails with "Testing with VSTest target is no longer supported", `global.json` is missing its `"test": { "runner": "Microsoft.Testing.Platform" }` entry; add it as `plan-m0.md` Task 1 shows.

**Step 2: add the settings.** The result is shown in full. Only the commented lines are new; the rest is M0's file as created.

`src/Fleetcfg/Fleetcfg.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <AssemblyName>fleetcfg</AssemblyName>
    <RootNamespace>Fleetcfg</RootNamespace>
    <PublishAot>true</PublishAot>
    <!-- Added by M1 Task 0: AOT analyzers in every build, and no reflection-based JSON anywhere. -->
    <IsAotCompatible>true</IsAotCompatible>
    <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
  </PropertyGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="Fleetcfg.Tests" />
  </ItemGroup>
</Project>
```

`tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj`. If M0's `dotnet add package` resolved a different `xunit.v3` version, set it to `4.0.4`, the version this plan was run with.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <RootNamespace>Fleetcfg.Tests</RootNamespace>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <!-- Added by M1 Task 0: same switch as the AOT binary, so a reflection-based JSON call fails in tests too. -->
    <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\Fleetcfg\Fleetcfg.csproj" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="xunit.v3" Version="4.0.4" />
  </ItemGroup>
  <ItemGroup>
    <!-- Added by M1 Task 0: every M1 test file relies on this global using. -->
    <Using Include="Xunit" />
  </ItemGroup>
</Project>
```

**Step 3: build and test.**

```
dotnet build
dotnet test
```

Expected: `Build succeeded` with 0 warnings, then `total: 1`, `failed: 0`. M0's `BuildInfoTests.cs` keeps its own `using Xunit;`. Next to the global using, that line produces no warning, so leave it as it is.

**Step 4: commit.**

```
git add src/Fleetcfg/Fleetcfg.csproj tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj
git commit -m "build: enable AOT analyzers and reflection-free JSON for the engine"
```

---

## Task 1: Paths, host context and errors

Defines the base types: tilde paths, which only allow `~/...` with no `.` or `..`, repo-relative paths, and `HostContext`, which is passed into every other unit so that tests can use a fake home. A segment may not contain `:`, so `~/C:/x` can't become a drive path on Windows. After joining, both `Expand` and `RepoPath.Resolve` check that the full path still lies under its root. `HostContext.PathComparer` is the host's path rule: case-insensitive on Windows, exact elsewhere. The planner and `state.json` use it. `TestSupport.cs` adds the `Sandbox` used by every test after this one.

**Files**
- create `src/Fleetcfg/Errors.cs`
- create `src/Fleetcfg/Paths.cs`
- create `src/Fleetcfg/HostContext.cs`
- test `tests/Fleetcfg.Tests/TestSupport.cs`
- test `tests/Fleetcfg.Tests/PathsTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/TestSupport.cs`

```csharp
using System.Text;

namespace Fleetcfg.Tests;

/// <summary>A throwaway folder with a fake home and a fake config repo. Deleted on Dispose.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "fleetcfg-tests", Guid.NewGuid().ToString("N"));
    public string Home => Path.Combine(Root, "home");
    public string Repo => Path.Combine(Root, "repo");

    public Sandbox()
    {
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Repo);
    }

    public HostContext Host(string os = "linux", string hostname = "testhost", params string[] pathDirs) =>
        new(Home, os, hostname, pathDirs);

    /// <summary>Writes a file under the repo ("fleetcfg.jsonc", "skills/a/SKILL.md", ...).</summary>
    public string RepoFile(string rel, string content) => Write(Path.Combine(Repo, Native(rel)), content);

    /// <summary>Writes a file under the fake home ("~/.claude/settings.json" or ".claude/settings.json").</summary>
    public string HomeFile(string rel, string content) => Write(HomePath(rel), content);

    public string HomePath(string rel) => Path.Combine(Home, Native(rel.StartsWith("~/") ? rel[2..] : rel));

    /// <summary>Test paths are written with "/"; the code under test returns OS separators.</summary>
    private static string Native(string rel) => rel.Replace('/', Path.DirectorySeparatorChar);

    public string ReadHome(string rel) => File.ReadAllText(HomePath(rel));

    public byte[] ReadHomeBytes(string rel) => File.ReadAllBytes(HomePath(rel));

    private static string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    public void Dispose()
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // best effort; temp folder
        }
    }
}

public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
```

`tests/Fleetcfg.Tests/PathsTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class PathsTests
{
    [Theory]
    [InlineData("~/.claude/settings.json", "~/.claude/settings.json")]
    [InlineData("~//.claude//skills/", "~/.claude/skills")]
    [InlineData(@"~/.codex\AGENTS.md", "~/.codex/AGENTS.md")]
    public void Normalize_gives_one_spelling(string raw, string expected) =>
        Assert.Equal(expected, TildePath.Normalize(raw));

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/x")]
    [InlineData("~/")]
    [InlineData("~/../outside")]
    [InlineData("~/a/./b")]
    [InlineData(".claude/settings.json")]
    [InlineData("~/C:/Windows/x")]
    public void Tilde_paths_outside_home_are_rejected(string raw) =>
        Assert.Throws<ManifestException>(() => TildePath.Relative(raw));

    [Fact]
    public void Expand_joins_home_and_relative_path()
    {
        var host = new HostContext(Path.Combine("x", "home"), "linux", "h", []);
        Assert.Equal(Path.Combine("x", "home", ".claude", "settings.json"), host.Expand("~/.claude/settings.json"));
    }

    [Theory]
    [InlineData("../secrets")]
    [InlineData("/abs")]
    [InlineData("")]
    [InlineData("a/../../b")]
    [InlineData("a/C:/x")]
    public void Repo_paths_must_stay_inside_the_repo(string raw) =>
        Assert.Throws<ManifestException>(() => RepoPath.Resolve("repo", raw));

    [Fact]
    public void Repo_path_resolves_under_repo() =>
        Assert.Equal(Path.Combine("repo", "skills", "a"), RepoPath.Resolve("repo", "skills/a"));
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.PathsTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'HostContext' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/Errors.cs`

```csharp
namespace Fleetcfg;

/// <summary>The manifest or the commit is unusable. Nothing has been written.</summary>
public class ManifestException(string message) : Exception(message);

/// <summary>One or more commit-level validation errors. The whole commit is rejected.</summary>
public sealed class CommitInvalidException(IReadOnlyList<string> errors)
    : ManifestException("invalid commit:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => "  - " + e)))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
```

`src/Fleetcfg/Paths.cs`

```csharp
namespace Fleetcfg;

/// <summary>Paths in the manifest that point into the user's home: always "~/...".</summary>
public static class TildePath
{
    /// <summary>Returns the part after "~/" using the OS separator. Rejects anything outside home.</summary>
    public static string Relative(string tildePath)
    {
        string p = tildePath.Replace('\\', '/');
        if (!p.StartsWith("~/", StringComparison.Ordinal))
            throw new ManifestException($"path must start with ~/: {tildePath}");
        string[] segs = p[2..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0)
            throw new ManifestException($"path must name something under ~/: {tildePath}");
        if (segs.Any(s => s is "." or ".."))
            throw new ManifestException($"path must not contain . or .. segments: {tildePath}");
        if (segs.Any(s => s.Contains(':')))
            throw new ManifestException($"path must not contain ':' (a Windows drive or stream would leave home): {tildePath}");
        return Path.Combine(segs);
    }

    /// <summary>Canonical spelling used in target ids: "~/" plus forward slashes, no doubled or trailing slash.</summary>
    public static string Normalize(string tildePath) =>
        "~/" + Relative(tildePath).Replace(Path.DirectorySeparatorChar, '/');
}

/// <summary>Paths in the manifest that point into the config repo snapshot.</summary>
public static class RepoPath
{
    public static string Resolve(string repoDir, string relative)
    {
        string p = relative.Replace('\\', '/');
        if (p.Length == 0 || p.StartsWith('/') || Path.IsPathRooted(relative))
            throw new ManifestException($"repo path must be relative: {relative}");
        string[] segs = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Any(s => s is "." or ".."))
            throw new ManifestException($"repo path must not contain . or .. segments: {relative}");
        if (segs.Any(s => s.Contains(':')))
            throw new ManifestException($"repo path must not contain ':': {relative}");
        return Contained(repoDir, Path.Combine([repoDir, .. segs]), relative);
    }

    /// <summary>Final check on the combined path: after normalization it must still be under root.</summary>
    internal static string Contained(string root, string combined, string original)
    {
        string full = Path.GetFullPath(combined);
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(prefix, cmp))
            throw new ManifestException($"path leaves its root folder: {original}");
        return combined;
    }
}
```

`src/Fleetcfg/HostContext.cs`

```csharp
namespace Fleetcfg;

/// <summary>Everything the engine needs to know about the machine. Tests build one by hand.</summary>
public sealed record HostContext(string Home, string Os, string Hostname, IReadOnlyList<string> PathDirs)
{
    public bool IsWindows => Os == "windows";

    /// <summary>How paths and target ids compare on this host: ignoring case on Windows, exactly on Linux.</summary>
    public StringComparer PathComparer => IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>~/.fleetcfg under this home.</summary>
    public string StateDir => Path.Combine(Home, ".fleetcfg");

    public static HostContext Detect(string? homeOverride = null)
    {
        string home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string os = OperatingSystem.IsWindows() ? "windows" : "linux";
        string host = Environment.MachineName.ToLowerInvariant();
        int dot = host.IndexOf('.');
        if (dot > 0) host = host[..dot];
        string[] path = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return new HostContext(Path.GetFullPath(home), os, host, path);
    }

    /// <summary>"~/a/b" becomes "&lt;Home&gt;/a/b". Throws ManifestException for any other form.</summary>
    public string Expand(string tildePath) =>
        RepoPath.Contained(Home, Path.Combine(Home, TildePath.Relative(tildePath)), tildePath);
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.PathsTests"
dotnet test
```

Expected: the class run shows `total: 17`, `failed: 0`. The full suite shows `total: 18`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/Errors.cs src/Fleetcfg/Paths.cs src/Fleetcfg/HostContext.cs tests/Fleetcfg.Tests/TestSupport.cs tests/Fleetcfg.Tests/PathsTests.cs
git commit -m "feat(engine): add tilde paths, host context and manifest errors"
```

---

## Task 2: Atomic write

Every write goes to a temp file in the same folder, is flushed to disk with `Flush(true)`, and then replaces the target with `File.Move(overwrite: true)`. A crash at any point leaves either the old file or the new one, never a partial file.

**Files**
- create `src/Fleetcfg/AtomicFile.cs`
- test `tests/Fleetcfg.Tests/AtomicFileTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/AtomicFileTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class AtomicFileTests
{
    [Fact]
    public void Creates_missing_file_and_parent_folders()
    {
        using var box = new Sandbox();
        string path = box.HomePath("a/b/c.txt");

        AtomicFile.Write(path, "hello"u8.ToArray());

        Assert.Equal("hello", File.ReadAllText(path));
    }

    [Fact]
    public void Replaces_existing_file_and_leaves_no_temp_files()
    {
        using var box = new Sandbox();
        string path = box.HomeFile("x.json", "old");

        AtomicFile.Write(path, "new"u8.ToArray());

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Failed_rename_leaves_target_untouched_and_cleans_temp()
    {
        using var box = new Sandbox();
        // A folder where the file should go makes the final rename fail on every OS.
        string path = box.HomePath("blocked");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "keep.txt"), "keep");

        // Windows reports UnauthorizedAccessException, Linux IOException; the engine treats both as "failed".
        Exception e = Assert.ThrowsAny<Exception>(() => AtomicFile.Write(path, "new"u8.ToArray()));
        Assert.True(e is IOException or UnauthorizedAccessException, e.GetType().Name);

        Assert.True(Directory.Exists(path));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
        Assert.Empty(Directory.GetFiles(box.Home, "*.tmp"));
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.AtomicFileTests"
```

Expected: the build fails with `error CS0103: The name 'AtomicFile' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/AtomicFile.cs`

```csharp
namespace Fleetcfg;

public static class AtomicFile
{
    /// <summary>
    /// Writes a temp file next to <paramref name="path"/>, flushes it to disk, then renames it over the target.
    /// On any failure the temp file is deleted, the target is left exactly as it was, and the exception propagates.
    /// </summary>
    public static void Write(string path, byte[] bytes)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, $"{Path.GetFileName(path)}.fleetcfg-{Environment.ProcessId}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.AtomicFileTests"
dotnet test
```

Expected: the class run shows `total: 3`, `failed: 0`. The full suite shows `total: 21`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/AtomicFile.cs tests/Fleetcfg.Tests/AtomicFileTests.cs
git commit -m "feat(engine): add atomic file write"
```

---

## Task 3: state.json

`~/.fleetcfg/state.json` is the ownership ledger. It uses source-generated JSON only. A missing or corrupt file loads as empty, which means fleetcfg owns nothing yet. `Clone` is how M2–M5 fields survive an apply. Statuses are camelCase strings (`"created"`) per DECISIONS O7, written by a small `JsonStringEnumConverter<T>` subclass that stays AOT-safe. `Load` re-keys targets with the host's `PathComparer` and drops `null` entries, so a hand-edited file can't crash a later run. Each merge record also keeps its `validate` name, so a removal knows it was a t3 file.

**Files**
- create `src/Fleetcfg/State.cs`
- test `tests/Fleetcfg.Tests/StateStoreTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/StateStoreTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class StateStoreTests
{
    [Fact]
    public void Missing_state_is_empty()
    {
        using var box = new Sandbox();
        State s = StateStore.Load(box.Host());
        Assert.Empty(s.Targets);
        Assert.Null(s.Commit);
    }

    [Fact]
    public void Round_trips_targets_leaves_results_and_pending()
    {
        using var box = new Sandbox();
        var host = box.Host();
        var state = new State
        {
            Commit = "abc123",
            AppliedAt = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero),
            Targets =
            {
                ["merge:~/.claude/settings.json"] = new TargetState { Kind = "merge", Leaves = ["/a", "/b/c"] },
                ["skill:~/.claude/skills/x"] = new TargetState { Kind = "skill" },
            },
            Results = [new TargetResult("skill:~/.claude/skills/x", TargetStatus.Created)],
            Pending = ["t3: restart pending"],
        };

        StateStore.Save(host, state);
        State back = StateStore.Load(host);

        Assert.Equal("abc123", back.Commit);
        Assert.Equal(["/a", "/b/c"], back.Targets["merge:~/.claude/settings.json"].Leaves);
        Assert.Equal("skill", back.Targets["skill:~/.claude/skills/x"].Kind);
        Assert.Equal(TargetStatus.Created, back.Results.Single().Status);
        Assert.Equal(["t3: restart pending"], back.Pending);
        Assert.Contains("\"status\": \"created\"", File.ReadAllText(StateStore.PathFor(host)));
    }

    [Fact]
    public void Corrupt_state_loads_as_empty()
    {
        using var box = new Sandbox();
        box.HomeFile(".fleetcfg/state.json", "{ not json");
        Assert.Empty(StateStore.Load(box.Host()).Targets);
    }

    [Fact]
    public void Clone_is_deep()
    {
        var a = new State { Commit = "x", Targets = { ["file:~/a"] = new TargetState { Kind = "file" } } };

        State b = StateStore.Clone(a);
        b.Targets["file:~/a"].Kind = "changed";
        b.Targets["file:~/b"] = new TargetState { Kind = "file" };

        Assert.Equal("x", b.Commit);
        Assert.Equal("file", a.Targets["file:~/a"].Kind);
        Assert.Single(a.Targets);
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.StateStoreTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'State' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/State.cs`

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fleetcfg;

/// <summary>Written as camelCase strings ("unchanged", "refused") in state.json and in the /v1/sync body.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<TargetStatus>))]
public enum TargetStatus { Unchanged, Created, Updated, Removed, Skipped, Refused, Failed }

/// <summary>AOT-safe string enum converter with camelCase names. Put it on any enum that goes into JSON.</summary>
public sealed class CamelCaseEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase)
    where TEnum : struct, Enum;

/// <summary>What happened to one target in one run.</summary>
public sealed record TargetResult(string Id, TargetStatus Status, string? Message = null);

/// <summary>What fleetcfg remembers about a target it owns.</summary>
public sealed class TargetState
{
    /// <summary>"file", "merge" or "skill".</summary>
    public string Kind { get; set; } = "";

    /// <summary>For merges: JSON Pointers of the leaves written last time, used to prune.</summary>
    public List<string>? Leaves { get; set; }

    /// <summary>For merges: the validator ("t3-settings") so a removal can report a pending T3 restart.</summary>
    public string? Validate { get; set; }
}

/// <summary>~/.fleetcfg/state.json. M2-M5 add properties here; unknown properties are ignored on read.</summary>
public sealed class State
{
    public string? Commit { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }

    /// <summary>Owned targets, keyed by target id ("file:~/...", "merge:~/...", "skill:~/...").</summary>
    public Dictionary<string, TargetState> Targets { get; set; } = new(StringComparer.Ordinal);

    public List<TargetResult> Results { get; set; } = [];
    public List<string> Pending { get; set; } = [];
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(State))]
internal sealed partial class StateJsonContext : JsonSerializerContext;

public static class StateStore
{
    public static string PathFor(HostContext host) => Path.Combine(host.StateDir, "state.json");

    /// <summary>Missing or unreadable state means "fleetcfg owns nothing yet".</summary>
    public static State Load(HostContext host)
    {
        string path = PathFor(host);
        if (!File.Exists(path)) return new State();
        try
        {
            return ForHost(JsonSerializer.Deserialize(File.ReadAllBytes(path), StateJsonContext.Default.State) ?? new State(), host);
        }
        catch (JsonException)
        {
            return new State();
        }
    }

    /// <summary>Deep copy through JSON, so properties added by later milestones are carried along automatically.</summary>
    public static State Clone(State state) =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(state, StateJsonContext.Default.State), StateJsonContext.Default.State)!;

    /// <summary>
    /// Re-keys Targets with the host's path comparer (ignoring case on Windows) and drops null entries a hand-edited
    /// file may contain. If two ids differ only by case on Windows, the first one wins.
    /// </summary>
    internal static State ForHost(State state, HostContext host)
    {
        var targets = new Dictionary<string, TargetState>(host.PathComparer);
        foreach ((string id, TargetState? t) in state.Targets)
            if (t is not null) targets.TryAdd(id, t);
        state.Targets = targets;
        state.Results = [.. state.Results.Where(r => r is not null)];
        state.Pending = [.. state.Pending.Where(p => p is not null)];
        return state;
    }

    public static void Save(HostContext host, State state) =>
        AtomicFile.Write(PathFor(host), JsonSerializer.SerializeToUtf8Bytes(state, StateJsonContext.Default.State));
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.StateStoreTests"
dotnet test
```

Expected: the class run shows `total: 4`, `failed: 0`. The full suite shows `total: 25`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/State.cs tests/Fleetcfg.Tests/StateStoreTests.cs
git commit -m "feat(engine): add state.json store"
```

---

## Task 4: JSON managed-leaf merge primitives

Strict parsing, a stable serializer and the leaf model.
- **Leaves:** scalars and arrays are leaves, and each `mcpServers.<name>` is a single leaf owned whole. An empty object declares nothing: owning `{}` would mean owning, and later pruning, whatever the user puts inside it. So `"mcpServers": {}` manages no servers and leaves the user's alone. A `mcpServers` that isn't an object is rejected.
- **Pointers:** leaves are addressed by RFC 6901 pointers. `Remove` also drops the parent objects it empties.
- **Serializing:** the second `Serialize` overload writes every top-level member the merge didn't touch with its original bytes. Hand-written members such as `statusLine` keep their exact spacing and escapes. A member that holds a managed leaf is written in the canonical form.

**Files**
- create `src/Fleetcfg/JsonMerge.cs`
- test `tests/Fleetcfg.Tests/JsonMergeTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/JsonMergeTests.cs`

```csharp
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg.Tests;

public class JsonMergeTests
{
    private static JsonObject Obj(string json) => JsonMerge.ParseObject(json, "test");

    private static string Text(JsonObject o) => Encoding.UTF8.GetString(JsonMerge.Serialize(o));

    [Fact]
    public void Leaves_are_scalars_and_arrays_and_an_empty_object_declares_nothing()
    {
        var frag = Obj("""{ "a": 1, "b": { "c": [1,2], "d": { "e": null } }, "f": {}, "mcpServers": {} }""");

        var ptrs = JsonMerge.Leaves(frag).Select(l => l.Pointer);

        Assert.Equal(["/a", "/b/c", "/b/d/e"], ptrs);
    }

    [Theory]
    [InlineData("""{ "mcpServers": [] }""")]
    [InlineData("""{ "x": { "mcpServers": "none" } }""")]
    public void A_mcpServers_that_is_not_an_object_is_rejected(string fragment) =>
        Assert.Throws<JsonException>(() => JsonMerge.Leaves(Obj(fragment)));

    [Fact]
    public void Untouched_top_level_members_keep_their_original_bytes()
    {
        const string mine = """{"a" :1,"s":"\u00e9"}""";
        string original = "{\"mine\":" + mine + ",\"m\":1}";
        JsonObject root = Obj(original);
        JsonMerge.Set(root, "/m", JsonValue.Create(2));

        string text = Encoding.UTF8.GetString(JsonMerge.Serialize(root, original, new HashSet<string> { "m" }));

        Assert.Contains("\"mine\": " + mine, text);
        Assert.Contains("\"m\": 2", text);
        Assert.True(JsonNode.DeepEquals(root, Obj(text)));
    }

    [Fact]
    public void Each_mcpServers_entry_is_one_leaf()
    {
        var frag = Obj("""{ "mcpServers": { "github": { "transport": { "type": "http" } }, "fs": { "enabled": true } } }""");

        Assert.Equal(["/mcpServers/github", "/mcpServers/fs"], JsonMerge.Leaves(frag).Select(l => l.Pointer));
    }

    [Fact]
    public void Pointer_escapes_slash_and_tilde()
    {
        var frag = Obj("""{ "a/b": { "c~d": 1 } }""");
        Assert.Equal("/a~1b/c~0d", JsonMerge.Leaves(frag).Single().Pointer);

        var target = new JsonObject();
        JsonMerge.Set(target, "/a~1b/c~0d", JsonValue.Create(1));
        Assert.Equal(1, target["a/b"]!["c~d"]!.GetValue<int>());
    }

    [Fact]
    public void Set_creates_parents_and_keeps_siblings()
    {
        var target = Obj("""{ "permissions": { "deny": ["x"] }, "theme": "dark" }""");

        JsonMerge.Set(target, "/permissions/allow", new JsonArray("Bash(git:*)"));

        Assert.Equal("""{"permissions":{"deny":["x"],"allow":["Bash(git:*)"]},"theme":"dark"}""", target.ToJsonString());
    }

    [Fact]
    public void Set_replaces_a_scalar_that_is_in_the_way()
    {
        var target = Obj("""{ "env": "oops" }""");
        JsonMerge.Set(target, "/env/A", JsonValue.Create("1"));
        Assert.Equal("""{"env":{"A":"1"}}""", target.ToJsonString());
    }

    [Fact]
    public void Arrays_are_replaced_whole()
    {
        var target = Obj("""{ "list": [1, 2, 3] }""");
        JsonMerge.Set(target, "/list", new JsonArray(9));
        Assert.Equal("""{"list":[9]}""", target.ToJsonString());
    }

    [Fact]
    public void Remove_drops_the_leaf_and_parents_it_emptied_but_not_others()
    {
        var target = Obj("""{ "a": { "b": { "c": 1 } }, "keep": { "x": 1, "y": 2 } }""");

        JsonMerge.Remove(target, "/a/b/c");
        JsonMerge.Remove(target, "/keep/x");

        Assert.Equal("""{"keep":{"y":2}}""", target.ToJsonString());
    }

    [Fact]
    public void Remove_of_a_missing_path_is_a_no_op()
    {
        var target = Obj("""{ "a": 1 }""");
        JsonMerge.Remove(target, "/b/c");
        JsonMerge.Remove(target, "/a/deeper");
        Assert.Equal("""{"a":1}""", target.ToJsonString());
    }

    [Theory]
    [InlineData("""{ "a": 1, }""")]
    [InlineData("{ // comment\n \"a\": 1 }")]
    [InlineData("[1]")]
    [InlineData("")]
    public void Targets_must_be_strict_json_objects(string text) =>
        Assert.ThrowsAny<JsonException>(() => JsonMerge.ParseObject(text, "target"));

    [Fact]
    public void Serialize_is_indented_with_trailing_newline_and_readable_unicode()
    {
        string text = Text(Obj("""{ "name": "café <b>", "n": 1 }"""));
        Assert.Equal("{\n  \"name\": \"café <b>\",\n  \"n\": 1\n}\n", text.Replace("\r\n", "\n"));
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.JsonMergeTests"
```

Expected: the build fails with `error CS0103: The name 'JsonMerge' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/JsonMerge.cs`

```csharp
using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg;

/// <summary>
/// Managed-key merge. A fragment's leaves are owned: scalars, arrays, and every child of a "mcpServers" object
/// (owned whole). An empty object declares nothing: owning it would mean owning, and later pruning, whatever the
/// user puts inside. Leaves are addressed by JSON Pointer (RFC 6901), e.g. "/permissions/allow".
/// </summary>
public static class JsonMerge
{
    private static readonly JsonDocumentOptions Strict = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    /// <summary>Parses strict JSON (no comments, no trailing commas) whose root is an object. Throws JsonException.</summary>
    public static JsonObject ParseObject(string text, string what)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text, documentOptions: Strict);
        }
        catch (JsonException e)
        {
            throw new JsonException($"{what}: {e.Message}", e);
        }
        return node as JsonObject ?? throw new JsonException($"{what}: root is not a JSON object");
    }

    /// <summary>2-space indented UTF-8, non-ASCII left readable, trailing newline.</summary>
    public static byte[] Serialize(JsonObject root) => Serialize(root, null, new HashSet<string>());

    /// <summary>
    /// Like <see cref="Serialize(JsonObject)"/>, but each top-level member that is not in <paramref name="touchedKeys"/>
    /// and existed in <paramref name="originalText"/> is written with its original value bytes, so content the user
    /// wrote by hand keeps its exact formatting and escaping.
    /// </summary>
    public static byte[] Serialize(JsonObject root, string? originalText, IReadOnlySet<string> touchedKeys)
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        if (originalText is not null)
        {
            using JsonDocument doc = JsonDocument.Parse(originalText, Strict);
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                raw[p.Name] = p.Value.GetRawText();
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions
               {
                   Indented = true,
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            w.WriteStartObject();
            foreach ((string key, JsonNode? value) in root)
            {
                w.WritePropertyName(key);
                if (!touchedKeys.Contains(key) && raw.TryGetValue(key, out string? original))
                    w.WriteRawValue(original);
                else if (value is null)
                    w.WriteNullValue();
                else
                    value.WriteTo(w);
            }
            w.WriteEndObject();
        }
        return [.. buffer.WrittenSpan, (byte)'\n'];
    }

    /// <summary>The owned leaves of a fragment, in document order. Throws JsonException if a "mcpServers" is not an object.</summary>
    public static List<(string Pointer, JsonNode? Value)> Leaves(JsonObject fragment)
    {
        var leaves = new List<(string, JsonNode?)>();
        Collect(fragment, "", ownedWhole: false, leaves);
        return leaves;
    }

    private static void Collect(JsonObject obj, string prefix, bool ownedWhole, List<(string, JsonNode?)> leaves)
    {
        foreach ((string key, JsonNode? value) in obj)
        {
            string ptr = prefix + "/" + Escape(key);
            if (ownedWhole)
                leaves.Add((ptr, value));
            else if (key == "mcpServers" && value is not JsonObject)
                throw new JsonException($"{ptr} must be an object of named servers");
            else if (value is not JsonObject child)
                leaves.Add((ptr, value));
            else if (child.Count > 0)
                Collect(child, ptr, ownedWhole: key == "mcpServers", leaves);
        }
    }

    /// <summary>The top-level member a pointer lives under: "/permissions/allow" gives "permissions".</summary>
    public static string TopKey(string pointer) => Split(pointer)[0];

    /// <summary>Sets the node at pointer, creating (or replacing non-object) parents. No-op if already equal.</summary>
    public static void Set(JsonObject root, string pointer, JsonNode? value)
    {
        string[] keys = Split(pointer);
        JsonObject cur = root;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (cur[keys[i]] is JsonObject next)
            {
                cur = next;
            }
            else
            {
                var created = new JsonObject();
                cur[keys[i]] = created;
                cur = created;
            }
        }
        string last = keys[^1];
        if (cur.TryGetPropertyValue(last, out JsonNode? existing) && JsonNode.DeepEquals(existing, value)) return;
        cur[last] = value?.DeepClone();
    }

    /// <summary>Removes the node at pointer if present, then removes parent objects left empty by that.</summary>
    public static void Remove(JsonObject root, string pointer)
    {
        string[] keys = Split(pointer);
        var chain = new List<(JsonObject Parent, string Key)>();
        JsonObject cur = root;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (cur[keys[i]] is not JsonObject next) return;
            chain.Add((cur, keys[i]));
            cur = next;
        }
        if (!cur.Remove(keys[^1])) return;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            (JsonObject parent, string key) = chain[i];
            if (parent[key] is JsonObject { Count: 0 }) parent.Remove(key);
            else break;
        }
    }

    public static string Escape(string key) => key.Replace("~", "~0").Replace("/", "~1");

    private static string[] Split(string pointer)
    {
        if (!pointer.StartsWith('/') || pointer.Length < 2)
            throw new ArgumentException($"not a JSON Pointer to a member: {pointer}", nameof(pointer));
        return pointer[1..].Split('/').Select(k => k.Replace("~1", "/").Replace("~0", "~")).ToArray();
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.JsonMergeTests"
dotnet test
```

Expected: the class run shows `total: 16`, `failed: 0`. The full suite shows `total: 41`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/JsonMerge.cs tests/Fleetcfg.Tests/JsonMergeTests.cs
git commit -m "feat(engine): add JSON managed-leaf merge primitives"
```

---

## Task 5: Commit-level secret scan

Fragments must not contain secrets. `${NAME}` references are allowed only in `t3-settings` fragments, and strings that look like tokens are rejected everywhere. The same code lists the referenced names that M4 sends to the hub. `LooksLikeSecret` is also used by the t3 validator in Task 6.

**Files**
- create `src/Fleetcfg/SecretScan.cs`
- test `tests/Fleetcfg.Tests/SecretScanTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/SecretScanTests.cs`

```csharp
using System.Text.Json.Nodes;

namespace Fleetcfg.Tests;

public class SecretScanTests
{
    private static JsonObject Obj(string json) => JsonMerge.ParseObject(json, "f");

    [Fact]
    public void References_outside_the_t3_fragment_are_errors()
    {
        var errors = SecretScan.Check(Obj("""{ "env": { "TOKEN": "${GITHUB_PAT}" } }"""), "fragments/claude.json", allowReferences: false);
        Assert.Equal(["fragments/claude.json.env.TOKEN: ${...} references are only allowed in a fragment with \"validate\": \"t3-settings\""], errors);
    }

    [Fact]
    public void References_inside_the_t3_fragment_are_fine()
    {
        Assert.Empty(SecretScan.Check(Obj("""{ "a": ["${X}"] }"""), "t3.json", allowReferences: true));
    }

    [Theory]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("github_pat_11ABCDEFG0123456789_abcdefghijklmnop")]
    [InlineData("sk-ant-api03-abcdefghijklmnopqrstuvwx")]
    [InlineData("xoxb-1234567890-abcdef")]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----")]
    public void Literal_secrets_are_errors_everywhere(string secret)
    {
        var errors = SecretScan.Check(Obj($$"""{ "x": { "y": "{{secret}}" } }"""), "t3.json", allowReferences: true);
        Assert.Contains(errors, e => e.Contains("looks like a literal secret"));
    }

    [Fact]
    public void Ordinary_values_pass()
    {
        Assert.Empty(SecretScan.Check(Obj("""{ "model": "opus", "skills": ["sk-learn"], "n": 3 }"""), "c.json", allowReferences: false));
    }

    [Fact]
    public void Referenced_names_cover_all_reference_forms_sorted_and_distinct()
    {
        var frag = Obj("""{ "a": "Bearer ${GITHUB_PAT}", "b": ["${env:MCBOX_TOKEN}", "${MODE:-ro}", "${GITHUB_PAT}"] }""");
        Assert.Equal(["GITHUB_PAT", "MCBOX_TOKEN", "MODE"], SecretScan.ReferencedNames(frag));
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.SecretScanTests"
```

Expected: the build fails with `error CS0103: The name 'SecretScan' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/SecretScan.cs`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fleetcfg;

/// <summary>Commit-level checks that keep secrets out of the (public) config repo.</summary>
public static partial class SecretScan
{
    /// <summary>
    /// Errors for one fragment. ${...} is allowed only when allowReferences is true (the T3 fragment).
    /// Any string that looks like a real token fails everywhere.
    /// </summary>
    public static List<string> Check(JsonNode fragment, string fragmentName, bool allowReferences)
    {
        var errors = new List<string>();
        foreach ((string path, string value) in Strings(fragment, ""))
        {
            if (!allowReferences && value.Contains("${", StringComparison.Ordinal))
                errors.Add($"{fragmentName}{path}: ${{...}} references are only allowed in a fragment with \"validate\": \"t3-settings\"");
            if (LooksLikeSecret(value))
                errors.Add($"{fragmentName}{path}: looks like a literal secret; reference it as ${{NAME}} in the T3 fragment instead");
        }
        return errors;
    }

    /// <summary>True if the string contains something shaped like a real token or private key.</summary>
    public static bool LooksLikeSecret(string value) => SecretLikeRx().IsMatch(value);

    /// <summary>Distinct secret names referenced by ${NAME}, ${env:NAME} or ${NAME:-default}, sorted.</summary>
    public static SortedSet<string> ReferencedNames(JsonNode fragment)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach ((_, string value) in Strings(fragment, ""))
            foreach (Match m in ReferenceRx().Matches(value))
                names.Add(m.Groups["name"].Value);
        return names;
    }

    private static IEnumerable<(string Path, string Value)> Strings(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject o:
                foreach ((string k, JsonNode? v) in o)
                    foreach (var s in Strings(v, $"{path}.{k}"))
                        yield return s;
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                    foreach (var s in Strings(a[i], $"{path}[{i}]"))
                        yield return s;
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                yield return (path, v.GetValue<string>());
                break;
        }
    }

    [GeneratedRegex(@"\$\{(?:env:)?(?<name>[A-Za-z_][A-Za-z0-9_]*)(?::-[^}]*)?\}")]
    internal static partial Regex ReferenceRx();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|sk-[A-Za-z0-9_-]{20,}|xox[abposr]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16}|glpat-[A-Za-z0-9_-]{20,})|-----BEGIN [A-Z ]*PRIVATE KEY-----")]
    private static partial Regex SecretLikeRx();
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.SecretScanTests"
dotnet test
```

Expected: the class run shows `total: 10`, `failed: 0`. The full suite shows `total: 51`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/SecretScan.cs tests/Fleetcfg.Tests/SecretScanTests.cs
git commit -m "feat(engine): add commit-level secret scan"
```

---

## Task 6: t3-settings validator

These are the design's T3 rules, checked only on servers fleetcfg owns:
- the name pattern, a 48-character limit and the reserved names;
- the canonical stdio or http transport shape;
- env and header values that are `${NAME}` references, or literals that pass the secret-like scan (DECISIONS O2: `NODE_ENV=production` is fine), always with `sensitive:false`;
- a reference-only `oauth.clientSecret` (DECISIONS R1);
- no duplicate names.

**Files**
- create `src/Fleetcfg/T3SettingsValidator.cs`
- test `tests/Fleetcfg.Tests/T3SettingsValidatorTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/T3SettingsValidatorTests.cs`

```csharp
using System.Text.Json.Nodes;

namespace Fleetcfg.Tests;

public class T3SettingsValidatorTests
{
    private static List<string> Check(string settingsJson, params string[] owned) =>
        T3SettingsValidator.Validate(JsonMerge.ParseObject(settingsJson, "t3"), owned);

    private const string GoodHttp = """
        { "mcpServers": { "github": { "transport": {
            "type": "http", "url": "https://api.githubcopilot.com/mcp/",
            "headers": [ { "name": "Authorization", "value": "Bearer ${GITHUB_PAT}", "sensitive": false } ] } } } }
        """;

    private const string GoodStdio = """
        { "mcpServers": { "fs": { "enabled": true, "transport": {
            "type": "stdio", "command": "npx", "args": ["-y", "server"],
            "env": [ { "name": "TOKEN", "value": "${env:FS_TOKEN}", "sensitive": false },
                     { "name": "MODE", "value": "${FS_MODE:-ro}", "sensitive": false } ] } } } }
        """;

    [Fact]
    public void Canonical_http_and_stdio_entries_pass()
    {
        Assert.Empty(Check(GoodHttp, "github"));
        Assert.Empty(Check(GoodStdio, "fs"));
    }

    [Fact]
    public void Sensitive_true_is_rejected()
    {
        var errors = Check(GoodHttp.Replace("\"sensitive\": false", "\"sensitive\": true"), "github");
        Assert.Contains(errors, e => e.Contains("headers[0].sensitive"));
    }

    [Fact]
    public void Plain_literal_value_is_allowed()
    {
        Assert.Empty(Check("""
            { "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x",
              "env": [ { "name": "NODE_ENV", "value": "production", "sensitive": false } ] } } } }
            """, "fs"));
    }

    [Fact]
    public void Secret_like_literal_value_is_rejected()
    {
        var errors = Check(GoodHttp.Replace("Bearer ${GITHUB_PAT}", "Bearer ghp_abcdefghijklmnopqrstuvwxyz0123456789"), "github");
        Assert.Contains(errors, e => e.Contains("headers[0].value: looks like a literal secret"));
    }

    [Fact]
    public void Map_shaped_env_is_rejected()
    {
        var errors = Check("""{ "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x", "env": { "A": "${A}" } } } } }""", "fs");
        Assert.Contains(errors, e => e.Contains("map shape"));
    }

    [Fact]
    public void Missing_type_and_duplicate_names_are_rejected()
    {
        Assert.Contains(Check("""{ "mcpServers": { "a": { "transport": { "url": "x" } } } }""", "a"),
            e => e.Contains("transport.type"));

        var dup = """
            { "mcpServers": { "a": { "transport": { "type": "stdio", "command": "x", "env": [
              { "name": "A", "value": "${A}", "sensitive": false }, { "name": "A", "value": "${B}", "sensitive": false } ] } } } }
            """;
        Assert.Contains(Check(dup, "a"), e => e.Contains("duplicate \"A\""));
    }

    [Theory]
    [InlineData("1github")]
    [InlineData("_x")]
    [InlineData("GitHub")]
    [InlineData("t3-code")]
    [InlineData("t3-code-direct")]
    public void Bad_server_names_are_rejected(string name)
    {
        string json = GoodHttp.Replace("\"github\"", $"\"{name}\"");
        Assert.Contains(Check(json, name), e => e.Contains("name must match"));
    }

    [Fact]
    public void Name_longer_than_48_is_rejected()
    {
        string name = new('a', 49);
        Assert.Contains(Check(GoodHttp.Replace("\"github\"", $"\"{name}\""), name), e => e.Contains("48"));
    }

    [Fact]
    public void Entries_fleetcfg_does_not_own_are_ignored_even_if_redacted()
    {
        string json = """
            { "mcpServers": {
                "github": { "transport": { "type": "http", "url": "u", "headers": [] } },
                "users-own": { "transport": { "type": "http", "url": "u",
                  "headers": [ { "name": "X", "value": "", "valueRedacted": true, "sensitive": true } ] } } } }
            """;
        Assert.Empty(Check(json, "github"));
    }

    [Fact]
    public void Oauth_client_secret_must_be_a_reference()
    {
        string json = """{ "mcpServers": { "a": { "transport": { "type": "http", "url": "u", "oauth": { "clientSecret": "plain" } } } } }""";
        Assert.Contains(Check(json, "a"), e => e.Contains("clientSecret"));
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.T3SettingsValidatorTests"
```

Expected: the build fails with `error CS0103: The name 'T3SettingsValidator' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/T3SettingsValidator.cs`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fleetcfg;

/// <summary>Consumer check for ~/.t3/userdata/settings.json. T3 silently runs on defaults if this file is bad.</summary>
public static partial class T3SettingsValidator
{
    public const string Name = "t3-settings";

    private static readonly string[] Reserved = ["t3-code", "t3-code-direct"];

    /// <summary>
    /// Checks only the mcpServers entries fleetcfg owns (the names in the fragment). Entries T3 or the user
    /// added, including redacted ones, are left alone. Returns an empty list when valid.
    /// </summary>
    public static List<string> Validate(JsonObject settings, IEnumerable<string> ownedServers)
    {
        var errors = new List<string>();
        JsonObject? servers = settings["mcpServers"] as JsonObject;
        foreach (string name in ownedServers)
        {
            string at = $"mcpServers.{name}";
            if (!ServerNameRx().IsMatch(name) || name.Length > 48 || Reserved.Contains(name))
                errors.Add($"{at}: name must match ^[a-z][a-z0-9_-]*$, be at most 48 characters and not be t3-code or t3-code-direct");
            if (servers?[name] is not JsonObject server)
            {
                errors.Add($"{at}: must be an object");
                continue;
            }
            if (server["transport"] is not JsonObject t)
            {
                errors.Add($"{at}.transport: must be an object");
                continue;
            }
            switch (Str(t["type"]))
            {
                case "stdio":
                    if (string.IsNullOrEmpty(Str(t["command"]))) errors.Add($"{at}.transport.command: required for stdio");
                    if (t["args"] is not null and not JsonArray) errors.Add($"{at}.transport.args: must be an array");
                    CheckEntries(t["env"], $"{at}.transport.env", errors);
                    break;
                case "http":
                    if (string.IsNullOrEmpty(Str(t["url"]))) errors.Add($"{at}.transport.url: required for http");
                    CheckEntries(t["headers"], $"{at}.transport.headers", errors);
                    break;
                default:
                    errors.Add($"{at}.transport.type: must be \"stdio\" or \"http\"");
                    break;
            }
            if (t["oauth"] is JsonObject oauth && oauth["clientSecret"] is { } secret && !IsReference(Str(secret)))
                errors.Add($"{at}.transport.oauth.clientSecret: must be a ${{NAME}} reference");
        }
        return errors;
    }

    /// <summary>True if the value contains at least one ${NAME}, ${env:NAME} or ${NAME:-default} reference.</summary>
    public static bool IsReference(string? value) => value is not null && SecretScan.ReferenceRx().IsMatch(value);

    private static void CheckEntries(JsonNode? node, string at, List<string> errors)
    {
        if (node is null) return;
        if (node is not JsonArray items)
        {
            errors.Add($"{at}: must be an array of {{name, value, sensitive}} (the map shape is not allowed)");
            return;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            string item = $"{at}[{i}]";
            if (items[i] is not JsonObject e)
            {
                errors.Add($"{item}: must be an object");
                continue;
            }
            string? name = Str(e["name"]);
            if (string.IsNullOrEmpty(name)) errors.Add($"{item}.name: required");
            else if (!seen.Add(name)) errors.Add($"{item}.name: duplicate \"{name}\"");
            // A ${NAME} reference, or a plain literal such as NODE_ENV=production; never a secret-looking literal.
            string? value = Str(e["value"]);
            if (value is null)
                errors.Add($"{item}.value: must be a string");
            else if (!IsReference(value) && SecretScan.LooksLikeSecret(value))
                errors.Add($"{item}.value: looks like a literal secret; use a ${{NAME}} reference");
            if (e["sensitive"] is not JsonValue s || s.GetValueKind() != JsonValueKind.False)
                errors.Add($"{item}.sensitive: must be false (true makes T3 move the reference into its secret store)");
        }
    }

    private static string? Str(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    [GeneratedRegex("^[a-z][a-z0-9_-]*$")]
    private static partial Regex ServerNameRx();
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.T3SettingsValidatorTests"
dotnet test
```

Expected: the class run shows `total: 14`, `failed: 0`. The full suite shows `total: 65`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/T3SettingsValidator.cs tests/Fleetcfg.Tests/T3SettingsValidatorTests.cs
git commit -m "feat(engine): add t3-settings validator"
```

---

## Task 7: Manifest parsing with the schema gate

`ReadAgent` reads only the `agent` object, and does so leniently, so a manifest with a newer schema still reports its version. `Load` runs that gate first, then the strict source-generated parse, which allows comments and trailing commas but rejects unknown properties, then the field checks. Because the manifest's `hub` is authoritative (DECISIONS O3), a `hub` that isn't an absolute http(s) URL is a commit error rather than a broken sync on every host. A `null` where the schema expects a value, such as `"files": null`, `[null]` or `"hosts": [null]`, is a commit error. Source generation enforces this through `RespectNullableAnnotations`, and explicit checks cover the list elements.

**Files**
- create `src/Fleetcfg/Manifest.cs`
- create `src/Fleetcfg/ManifestLoader.cs`
- test `tests/Fleetcfg.Tests/ManifestLoaderTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/ManifestLoaderTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class ManifestLoaderTests
{
    private const string Minimal = """
        {
          // comments and trailing commas are allowed in the manifest
          "agent": { "version": "0.3.0", "schema": 1, },
          "hub": "https://fleetcfg-hub.int.graf3x.com",
          "hosts": { "navistudio": ["command-center"] },
          "tools": { "codex": { "candidates": ["PATH:codex"], "minVersion": "0.174.0" } },
          "files": [ { "src": "instructions/AGENTS.md", "dest": "~/.codex/AGENTS.md", "when": { "tools": ["codex"] } } ],
          "skills": { "src": "skills", "to": { "claude": "~/.claude/skills" } },
          "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3.json", "validate": "t3-settings" } ],
          "ensures": [ { "tool": "codex", "check": ["{codex}", "plugin", "marketplace", "list"], "match": "x", "run": ["{codex}"], "timeout": "2m" } ],
        }
        """;

    [Fact]
    public void Loads_the_design_example_shape()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", Minimal);

        Manifest m = ManifestLoader.Load(box.Repo);

        Assert.Equal("0.3.0", m.Agent.Version);
        Assert.Equal(["command-center"], m.Hosts["navistudio"]);
        Assert.Equal("0.174.0", m.Tools["codex"].MinVersion);
        Assert.Equal("~/.codex/AGENTS.md", m.Files.Single().Dest);
        Assert.Equal(["codex"], m.Files.Single().When!.Tools!);
        Assert.Equal("~/.claude/skills", m.Skills!.To["claude"]);
        Assert.Equal("t3-settings", m.Merges.Single().Validate);
        Assert.Equal("2m", m.Ensures.Single().Timeout);
    }

    [Fact]
    public void Unknown_key_is_an_error_at_the_supported_schema()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "schema": 1 }, "filez": [] }""");

        var e = Assert.Throws<ManifestException>(() => ManifestLoader.Load(box.Repo));
        Assert.Contains("filez", e.Message);
    }

    [Fact]
    public void Newer_schema_stops_before_the_rest_is_parsed()
    {
        using var box = new Sandbox();
        // "brandNewSection" would be an error at schema 1; the gate must fire first.
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "version": "0.9.0", "schema": 2 }, "brandNewSection": {} }""");

        var e = Assert.Throws<SchemaTooNewException>(() => ManifestLoader.Load(box.Repo));
        Assert.Equal("0.9.0", e.Agent.Version);
        Assert.Equal(2, e.Agent.Schema);
    }

    [Fact]
    public void ReadAgent_works_when_the_rest_is_invalid()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "version": "1.2.3", "futureKey": true }, "files": "not-an-array" }""");

        AgentSection a = ManifestLoader.ReadAgent(box.Repo);

        Assert.Equal("1.2.3", a.Version);
        Assert.Equal(1, a.Schema);
    }

    [Fact]
    public void Unknown_keys_inside_agent_are_tolerated()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": { "version": "1.0.0", "schema": 1, "channel": "beta" } }""");
        Assert.Equal("1.0.0", ManifestLoader.Load(box.Repo).Agent.Version);
    }

    [Theory]
    [InlineData("""{ "files": [] }""", "agent")]
    [InlineData("""{ "agent": { "schema": "one" } }""", "schema")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/.x.json", "fragment": "f.json", "validate": "bogus" } ] }""", "validate")]
    [InlineData("""{ "agent": {}, "files": [ { "dest": "~/.x" } ] }""", "src")]
    [InlineData("""{ "agent": {}, "skills": { "src": "skills", "to": {} } }""", "skills.to")]
    [InlineData("""{ "agent": {}, "hub": "fleetcfg-hub.int.graf3x.com" }""", "hub")]
    [InlineData("""{ "agent": {}, "files": null }""", "files")]
    [InlineData("""{ "agent": {}, "files": [ null ] }""", "files[0]")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a", "dest": "~/a", "when": { "hosts": [ null ] } } ] }""", "hosts")]
    public void Invalid_manifests_say_what_is_wrong(string json, string mentions)
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", json);
        var e = Assert.ThrowsAny<ManifestException>(() => ManifestLoader.Load(box.Repo));
        Assert.Contains(mentions, e.Message);
    }

    [Fact]
    public void Missing_manifest_is_reported()
    {
        using var box = new Sandbox();
        var e = Assert.Throws<ManifestException>(() => ManifestLoader.Load(box.Repo));
        Assert.Contains("fleetcfg.jsonc", e.Message);
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.ManifestLoaderTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'Manifest' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/Manifest.cs`

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fleetcfg;

public sealed class Manifest
{
    public AgentSection Agent { get; set; } = new();
    public string? Hub { get; set; }

    /// <summary>hostname to extra roles. Every host also has the "default" role.</summary>
    public Dictionary<string, string[]> Hosts { get; set; } = new();

    public Dictionary<string, ToolSpec> Tools { get; set; } = new();
    public List<FileSpec> Files { get; set; } = [];
    public SkillsSpec? Skills { get; set; }
    public List<MergeSpec> Merges { get; set; } = [];

    /// <summary>Parsed in M1 so the manifest validates; executed in M5.</summary>
    public List<EnsureSpec> Ensures { get; set; } = [];
}

/// <summary>Frozen bootstrap object. Keys are only ever added; unknown keys here are tolerated.</summary>
public sealed class AgentSection
{
    public string? Version { get; set; }
    public int Schema { get; set; } = 1;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class WhenSpec
{
    public string[]? Os { get; set; }
    public string[]? Roles { get; set; }
    public string[]? Hosts { get; set; }
    public string[]? Tools { get; set; }
}

public sealed class ToolSpec
{
    public string[] Candidates { get; set; } = [];
    public string? MinVersion { get; set; }
}

public sealed class FileSpec
{
    public string Src { get; set; } = "";
    public string Dest { get; set; } = "";
    public WhenSpec? When { get; set; }
}

public sealed class MergeSpec
{
    public string File { get; set; } = "";
    public string Fragment { get; set; } = "";
    public string? Validate { get; set; }
    public WhenSpec? When { get; set; }
}

public sealed class SkillsSpec
{
    public string Src { get; set; } = "skills";

    /// <summary>destination key (e.g. "claude") to a "~/..." folder.</summary>
    public Dictionary<string, string> To { get; set; } = new();
}

/// <summary>Optional skills/&lt;name&gt;/fleetcfg.skill.json.</summary>
public sealed class SkillMeta
{
    public string[]? To { get; set; }
    public string[]? Roles { get; set; }
}

public sealed class EnsureSpec
{
    public string Tool { get; set; } = "";
    public string[] Check { get; set; } = [];
    public string? Match { get; set; }
    public string[] Run { get; set; } = [];
    public string? Timeout { get; set; }
    public WhenSpec? When { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true)] // "files": null is a parse error, not a NullReferenceException later
[JsonSerializable(typeof(Manifest))]
[JsonSerializable(typeof(SkillMeta))]
internal sealed partial class ManifestJsonContext : JsonSerializerContext;
```

`src/Fleetcfg/ManifestLoader.cs`

```csharp
using System.Text.Json;

namespace Fleetcfg;

/// <summary>agent.schema is newer than this binary understands. The caller should self-update to Agent.Version (M3).</summary>
public sealed class SchemaTooNewException(AgentSection agent)
    : ManifestException($"needs-upgrade: manifest schema {agent.Schema} is newer than supported {ManifestLoader.SupportedSchema} (agent.version {agent.Version ?? "unset"})")
{
    public AgentSection Agent { get; } = agent;
}

public static class ManifestLoader
{
    public const string FileName = "fleetcfg.jsonc";
    public const int SupportedSchema = 1;

    private static readonly JsonDocumentOptions Lenient = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads only the "agent" object. Works even when the rest of the manifest is invalid or newer.</summary>
    public static AgentSection ReadAgent(string repoDir)
    {
        string text = ReadText(repoDir);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text, Lenient);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("agent", out JsonElement a)
                || a.ValueKind != JsonValueKind.Object)
                throw new ManifestException($"{FileName}: missing \"agent\" object");
            var agent = new AgentSection();
            if (a.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.String)
                agent.Version = v.GetString();
            if (a.TryGetProperty("schema", out JsonElement s))
            {
                if (s.ValueKind != JsonValueKind.Number || !s.TryGetInt32(out int n) || n < 1)
                    throw new ManifestException($"{FileName}: agent.schema must be a positive integer");
                agent.Schema = n;
            }
            return agent;
        }
        catch (JsonException e)
        {
            throw new ManifestException($"{FileName}: {e.Message}");
        }
    }

    /// <summary>Schema gate first, then the full strict parse. Throws SchemaTooNewException or ManifestException.</summary>
    public static Manifest Load(string repoDir)
    {
        AgentSection agent = ReadAgent(repoDir);
        if (agent.Schema > SupportedSchema) throw new SchemaTooNewException(agent);

        Manifest? m;
        try
        {
            m = JsonSerializer.Deserialize(ReadText(repoDir), ManifestJsonContext.Default.Manifest);
        }
        catch (JsonException e)
        {
            throw new ManifestException($"{FileName}: {e.Message}");
        }
        if (m is null) throw new ManifestException($"{FileName}: empty manifest");
        Validate(m);
        return m;
    }

    internal static SkillMeta ReadSkillMeta(string path)
    {
        try
        {
            SkillMeta meta = JsonSerializer.Deserialize(File.ReadAllText(path), ManifestJsonContext.Default.SkillMeta) ?? new SkillMeta();
            var errors = new List<string>();
            NoNulls(meta.To, "to", errors);
            NoNulls(meta.Roles, "roles", errors);
            if (errors.Count > 0) throw new ManifestException($"{path}: {string.Join("; ", errors)}");
            return meta;
        }
        catch (JsonException e)
        {
            throw new ManifestException($"{path}: {e.Message}");
        }
    }

    private static string ReadText(string repoDir)
    {
        string path = Path.Combine(repoDir, FileName);
        if (!File.Exists(path)) throw new ManifestException($"{FileName} not found in {repoDir}");
        return File.ReadAllText(path);
    }

    private static void Validate(Manifest m)
    {
        // Typed properties can't be null (RespectNullableAnnotations); array items and dictionary values can.
        var errors = new List<string>();
        foreach ((string host, string[]? roles) in m.Hosts)
        {
            if (roles is null) errors.Add($"hosts.{host} must be an array of roles");
            else NoNulls(roles, $"hosts.{host}", errors);
        }
        foreach ((string name, ToolSpec? tool) in m.Tools)
        {
            if (tool is null) errors.Add($"tools.{name} must be an object");
            else NoNulls(tool.Candidates, $"tools.{name}.candidates", errors);
        }
        for (int i = 0; i < m.Files.Count; i++)
        {
            if (m.Files[i] is not { } f)
            {
                errors.Add($"files[{i}] must be an object");
                continue;
            }
            if (f.Src.Length == 0) errors.Add($"files[{i}].src is required");
            if (f.Dest.Length == 0) errors.Add($"files[{i}].dest is required");
            CheckWhen(f.When, $"files[{i}]", errors);
        }
        for (int i = 0; i < m.Merges.Count; i++)
        {
            if (m.Merges[i] is not { } mg)
            {
                errors.Add($"merges[{i}] must be an object");
                continue;
            }
            if (mg.File.Length == 0) errors.Add($"merges[{i}].file is required");
            if (mg.Fragment.Length == 0) errors.Add($"merges[{i}].fragment is required");
            if (mg.Validate is not null && mg.Validate != T3SettingsValidator.Name)
                errors.Add($"merges[{i}].validate must be \"{T3SettingsValidator.Name}\" or absent");
            CheckWhen(mg.When, $"merges[{i}]", errors);
        }
        for (int i = 0; i < m.Ensures.Count; i++)
        {
            if (m.Ensures[i] is not { } e)
            {
                errors.Add($"ensures[{i}] must be an object");
                continue;
            }
            NoNulls(e.Check, $"ensures[{i}].check", errors);
            NoNulls(e.Run, $"ensures[{i}].run", errors);
            CheckWhen(e.When, $"ensures[{i}]", errors);
        }
        if (m.Skills is { } skills)
            foreach ((string key, string? to) in skills.To)
                if (to is null) errors.Add($"skills.to.{key} must be a ~/ path");
        if (m.Skills is { To.Count: 0 }) errors.Add("skills.to must name at least one destination");
        // The manifest's hub is authoritative (moving the hub is a push), so a typo must not reach the hosts.
        if (m.Hub is not null
            && !(Uri.TryCreate(m.Hub, UriKind.Absolute, out Uri? hub) && (hub.Scheme == Uri.UriSchemeHttps || hub.Scheme == Uri.UriSchemeHttp)))
            errors.Add("hub must be an absolute http or https URL");
        if (errors.Count > 0) throw new CommitInvalidException(errors);
    }

    private static void CheckWhen(WhenSpec? when, string where, List<string> errors)
    {
        if (when is null) return;
        NoNulls(when.Os, $"{where}.when.os", errors);
        NoNulls(when.Roles, $"{where}.when.roles", errors);
        NoNulls(when.Hosts, $"{where}.when.hosts", errors);
        NoNulls(when.Tools, $"{where}.when.tools", errors);
    }

    private static void NoNulls(IEnumerable<string?>? items, string where, List<string> errors)
    {
        if (items is not null && items.Any(x => x is null)) errors.Add($"{where} must not contain null");
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.ManifestLoaderTests"
dotnet test
```

Expected: the class run shows `total: 15`, `failed: 0`. The full suite shows `total: 80`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/Manifest.cs src/Fleetcfg/ManifestLoader.cs tests/Fleetcfg.Tests/ManifestLoaderTests.cs
git commit -m "feat(engine): parse fleetcfg.jsonc with schema gate"
```

---

## Task 8: Tool resolution

Candidates are tried in order: brace expansion, then `*`/`?` globs per path segment, then `PATH:name`. Within one candidate, the highest version that meets `minVersion` wins; this is what ensures (M5) use. `IsPresent` is the design's looser check for `when.tools`: the CLI is on PATH or `~/.<tool>` exists, and the tool is never run. The `--version` probe sits behind `IToolProbe`, so tests never start a process. The real probe follows DECISIONS R7: it is M1's only child process, has its own 10-second limit, is killed with its whole tree, and also stops waiting if a grandchild keeps its output pipes open.

**Files**
- create `src/Fleetcfg/ToolResolver.cs`
- test `tests/Fleetcfg.Tests/FakeProbe.cs`
- test `tests/Fleetcfg.Tests/ToolResolverTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/FakeProbe.cs`

```csharp
namespace Fleetcfg.Tests;

/// <summary>Maps binary path to "--version" output. Unknown paths return null (could not run).</summary>
public sealed class FakeProbe : IToolProbe
{
    public Dictionary<string, string> Outputs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Calls { get; } = [];

    public string? VersionOutput(string path)
    {
        Calls.Add(path);
        return Outputs.TryGetValue(path, out string? o) ? o : null;
    }
}
```

`tests/Fleetcfg.Tests/ToolResolverTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class ToolResolverTests
{
    [Fact]
    public void Braces_expand_to_each_alternative()
    {
        Assert.Equal(["bin/codex", "bin/codex.exe"], ToolResolver.ExpandBraces("bin/codex{,.exe}"));
        Assert.Equal(["a1x", "a1y", "a2x", "a2y"], ToolResolver.ExpandBraces("a{1,2}{x,y}"));
        Assert.Equal(["plain"], ToolResolver.ExpandBraces("plain"));
    }

    [Theory]
    [InlineData("codex-cli 0.174.0", "0.174.0")]
    [InlineData("v1.2", "1.2.0")]
    [InlineData("2.0.31 (Claude Code)", "2.0.31")]
    [InlineData("no digits here", null)]
    public void Versions_are_read_from_free_text(string output, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), ToolResolver.ParseVersion(output));

    [Fact]
    public void Glob_picks_the_highest_version_that_meets_minVersion()
    {
        using var box = new Sandbox();
        string old = box.HomeFile(".t3/tools/codex/0.170.0/bin/codex", "");
        string mid = box.HomeFile(".t3/tools/codex/0.174.0/bin/codex", "");
        string newest = box.HomeFile(".t3/tools/codex/0.180.1/bin/codex", "");
        var probe = new FakeProbe
        {
            Outputs = { [old] = "codex-cli 0.170.0", [mid] = "codex-cli 0.174.0", [newest] = "codex-cli 0.180.1" },
        };
        var specs = new Dictionary<string, ToolSpec>
        {
            ["codex"] = new() { Candidates = ["~/.t3/tools/codex/*/bin/codex{,.exe}", "PATH:codex"], MinVersion = "0.174.0" },
        };

        ToolResolution r = new ToolResolver(box.Host(), specs, probe).Resolve("codex");

        Assert.Equal(newest, r.Path);
        Assert.Equal(new Version(0, 180, 1), r.Version);
    }

    [Fact]
    public void Too_old_everywhere_gives_a_skip_reason_naming_version_and_path()
    {
        using var box = new Sandbox();
        string bin = box.HomeFile("bin/codex", "");
        var probe = new FakeProbe { Outputs = { [bin] = "codex-cli 0.42.0" } };
        var specs = new Dictionary<string, ToolSpec>
        {
            ["codex"] = new() { Candidates = ["PATH:codex"], MinVersion = "0.174.0" },
        };

        ToolResolution r = new ToolResolver(box.Host("linux", "h", box.HomePath("bin")), specs, probe).Resolve("codex");

        Assert.False(r.IsResolved);
        Assert.Equal($"tool too old: 0.42.0 at {bin}", r.SkipReason);
    }

    [Fact]
    public void Earlier_candidate_wins_over_a_later_one()
    {
        using var box = new Sandbox();
        string bundled = box.HomeFile(".t3/tools/codex/1.0.0/bin/codex", "");
        string onPath = box.HomeFile("bin/codex", "");
        var probe = new FakeProbe { Outputs = { [bundled] = "1.0.0", [onPath] = "9.9.9" } };
        var specs = new Dictionary<string, ToolSpec>
        {
            ["codex"] = new() { Candidates = ["~/.t3/tools/codex/*/bin/codex", "PATH:codex"] },
        };

        var r = new ToolResolver(box.Host("linux", "h", box.HomePath("bin")), specs, probe).Resolve("codex");

        Assert.Equal(bundled, r.Path);
    }

    [Fact]
    public void Windows_PATH_lookup_tries_exe_then_cmd()
    {
        using var box = new Sandbox();
        string cmd = box.HomeFile("npm/claude.cmd", "");

        var r = new ToolResolver(box.Host("windows", "h", box.HomePath("npm")), new Dictionary<string, ToolSpec>(), new FakeProbe())
            .Resolve("claude");

        Assert.Equal(cmd, r.Path);
    }

    [Fact]
    public void Missing_tool_is_not_resolved_and_says_not_found()
    {
        using var box = new Sandbox();
        var r = new ToolResolver(box.Host(), new Dictionary<string, ToolSpec>(), new FakeProbe()).Resolve("codex");
        Assert.False(r.IsResolved);
        Assert.Equal("tool not found", r.SkipReason);
    }

    [Fact]
    public void Config_folder_alone_counts_as_present_for_when()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(box.HomePath(".claude"));
        var tools = new ToolResolver(box.Host(), new Dictionary<string, ToolSpec>(), new FakeProbe());

        Assert.True(tools.IsPresent("claude"));
        Assert.False(tools.IsPresent("codex"));
    }

    [Fact]
    public void Presence_for_when_ignores_candidates_and_never_runs_the_tool()
    {
        using var box = new Sandbox();
        string bin = box.HomeFile("opt/codex/codex", "");
        var probe = new FakeProbe { Outputs = { [bin] = "codex-cli 9.9.9" } };
        var specs = new Dictionary<string, ToolSpec> { ["codex"] = new() { Candidates = ["~/opt/codex/codex"] } };
        var tools = new ToolResolver(box.Host(), specs, probe);

        Assert.False(tools.IsPresent("codex"));   // not on PATH and no ~/.codex
        Assert.Empty(probe.Calls);
        Assert.True(tools.Resolve("codex").IsResolved);   // ensures still find it
    }

    [Fact]
    public void Each_binary_is_probed_once_per_resolver()
    {
        using var box = new Sandbox();
        string bin = box.HomeFile("bin/codex", "");
        var probe = new FakeProbe { Outputs = { [bin] = "1.0.0" } };
        var tools = new ToolResolver(box.Host("linux", "h", box.HomePath("bin")), new Dictionary<string, ToolSpec>(), probe);

        tools.Resolve("codex");
        tools.Resolve("codex");
        tools.IsPresent("codex");

        Assert.Single(probe.Calls);
    }

    [Fact]
    public void Bad_minVersion_is_a_manifest_error()
    {
        using var box = new Sandbox();
        var specs = new Dictionary<string, ToolSpec> { ["codex"] = new() { Candidates = ["PATH:codex"], MinVersion = "latest" } };
        Assert.Throws<ManifestException>(() => new ToolResolver(box.Host(), specs, new FakeProbe()).Resolve("codex"));
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.ToolResolverTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'IToolProbe' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/ToolResolver.cs`

```csharp
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Fleetcfg;

/// <summary>Runs "&lt;path&gt; --version". Injected so tests never start processes.</summary>
public interface IToolProbe
{
    /// <summary>stdout + stderr of "&lt;path&gt; --version", or null if it could not run within 10 s.</summary>
    string? VersionOutput(string path);
}

public sealed class ProcessToolProbe : IToolProbe
{
    public string? VersionOutput(string path)
    {
        try
        {
            var psi = new ProcessStartInfo(path, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process? p = Process.Start(psi);
            if (p is null) return null;
            Task<string> stdout = p.StandardOutput.ReadToEndAsync();
            Task<string> stderr = p.StandardError.ReadToEndAsync();
            // DECISIONS R7: every child has its own limit and is killed with its whole tree. The second wait covers a
            // grandchild that inherited the output pipes and keeps them open after the tool itself has exited.
            if (!p.WaitForExit(TimeSpan.FromSeconds(10)) || !Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(2)))
            {
                p.Kill(entireProcessTree: true);
                return null;
            }
            return stdout.Result + stderr.Result;
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Result of resolving a tool to a binary. SkipReason explains a null Path ("tool not found", "tool too old: ...").</summary>
public sealed record ToolResolution(string Name, string? Path, Version? Version, string? SkipReason)
{
    public bool IsResolved => Path is not null;
}

public sealed partial class ToolResolver(HostContext host, IReadOnlyDictionary<string, ToolSpec> specs, IToolProbe probe)
{
    private readonly Dictionary<string, ToolResolution> _resolved = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Version?> _versions = new(StringComparer.Ordinal);

    /// <summary>
    /// Candidates are tried in order. Within one candidate every match is probed and the highest version that meets
    /// minVersion wins. A tool with no tools.&lt;name&gt; entry uses the single candidate "PATH:&lt;name&gt;".
    /// Used by ensures (M5), which need a runnable binary.
    /// </summary>
    public ToolResolution Resolve(string tool)
    {
        if (_resolved.TryGetValue(tool, out ToolResolution? hit)) return hit;

        ToolSpec spec = specs.TryGetValue(tool, out ToolSpec? s) ? s : new ToolSpec { Candidates = [$"PATH:{tool}"] };
        Version? min = null;
        if (spec.MinVersion is not null)
            min = ParseVersion(spec.MinVersion)
                  ?? throw new ManifestException($"tools.{tool}.minVersion is not a version: {spec.MinVersion}");

        string? tooOld = null;
        foreach (string candidate in spec.Candidates)
        {
            ToolResolution? best = null;
            foreach (string path in Expand(candidate))
            {
                Version? v = VersionOf(path);
                if (min is not null && (v is null || v < min))
                {
                    tooOld ??= $"tool too old: {v?.ToString() ?? "unknown version"} at {path}";
                    continue;
                }
                if (best is null || (v ?? Zero) > (best.Version ?? Zero))
                    best = new ToolResolution(tool, path, v, null);
            }
            if (best is not null) return _resolved[tool] = best;
        }
        return _resolved[tool] = new ToolResolution(tool, null, null, tooOld ?? "tool not found");
    }

    /// <summary>
    /// What "when": {"tools": [...]} asks: the CLI is on PATH, or its config folder ~/.&lt;name&gt; exists.
    /// Never runs the tool. Ensures (M5) use the stricter <see cref="Resolve"/> on purpose.
    /// </summary>
    public bool IsPresent(string tool) =>
        FindOnPath(tool) is not null
        || Directory.Exists(Path.Combine(host.Home, "." + tool));

    /// <summary>"a{,.exe}" becomes "a" and "a.exe". Several groups multiply. No nesting.</summary>
    public static IEnumerable<string> ExpandBraces(string s)
    {
        int open = s.IndexOf('{');
        if (open < 0)
        {
            yield return s;
            yield break;
        }
        int close = s.IndexOf('}', open);
        if (close < 0) throw new ManifestException($"unclosed {{ in {s}");
        string head = s[..open];
        string tail = s[(close + 1)..];
        foreach (string alt in s[(open + 1)..close].Split(','))
            foreach (string rest in ExpandBraces(tail))
                yield return head + alt + rest;
    }

    public static Version? ParseVersion(string text)
    {
        Match m = VersionRx().Match(text);
        if (!m.Success) return null;
        int patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), patch);
    }

    private static readonly Version Zero = new(0, 0, 0);

    private IEnumerable<string> Expand(string candidate)
    {
        if (candidate.StartsWith("PATH:", StringComparison.Ordinal))
        {
            string? found = FindOnPath(candidate[5..]);
            if (found is not null) yield return found;
            yield break;
        }
        foreach (string pattern in ExpandBraces(candidate))
            foreach (string match in Glob(pattern))
                yield return match;
    }

    private IEnumerable<string> Glob(string pattern)
    {
        string root;
        string rest;
        if (pattern.StartsWith("~/", StringComparison.Ordinal))
        {
            root = host.Home;
            rest = pattern[2..];
        }
        else if (Path.IsPathRooted(pattern))
        {
            root = Path.GetPathRoot(pattern)!;
            rest = pattern[root.Length..];
        }
        else
        {
            throw new ManifestException($"tool candidate must start with ~/, PATH: or be absolute: {pattern}");
        }
        string[] segs = rest.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return Walk(root, segs, 0);
    }

    private static IEnumerable<string> Walk(string dir, string[] segs, int i)
    {
        if (i == segs.Length)
        {
            if (File.Exists(dir)) yield return dir;
            yield break;
        }
        string seg = segs[i];
        if (seg.Contains('*') || seg.Contains('?'))
        {
            if (!Directory.Exists(dir)) yield break;
            foreach (string entry in Directory.EnumerateFileSystemEntries(dir, seg))
                foreach (string hit in Walk(entry, segs, i + 1))
                    yield return hit;
        }
        else
        {
            foreach (string hit in Walk(Path.Combine(dir, seg), segs, i + 1))
                yield return hit;
        }
    }

    private string? FindOnPath(string name)
    {
        string[] exts = host.IsWindows ? [".exe", ".cmd", ".bat"] : [""];
        foreach (string dir in host.PathDirs)
            foreach (string ext in exts)
            {
                string p = Path.Combine(dir, name + ext);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    private Version? VersionOf(string path)
    {
        if (_versions.TryGetValue(path, out Version? v)) return v;
        string? output = probe.VersionOutput(path);
        return _versions[path] = output is null ? null : ParseVersion(output);
    }

    [GeneratedRegex(@"(\d+)\.(\d+)(?:\.(\d+))?")]
    private static partial Regex VersionRx();
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.ToolResolverTests"
dotnet test
```

Expected: the class run shows `total: 14`, `failed: 0`. The full suite shows `total: 94`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/ToolResolver.cs tests/Fleetcfg.Tests/FakeProbe.cs tests/Fleetcfg.Tests/ToolResolverTests.cs
git commit -m "feat(engine): resolve tools by candidates and minVersion"
```

---

## Task 9: `when` evaluation

Each field is any-of, every field present must match, and an empty list matches nothing. Roles are `default` plus `hosts[hostname]`. `WhyNot` returns the reason a target is skipped, ready to print.

**Files**
- create `src/Fleetcfg/WhenEvaluator.cs`
- test `tests/Fleetcfg.Tests/WhenEvaluatorTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/WhenEvaluatorTests.cs`

```csharp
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
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.WhenEvaluatorTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'WhenEvaluator' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/WhenEvaluator.cs`

```csharp
namespace Fleetcfg;

/// <summary>
/// Evaluates "when". Every field that is present must match; within a field any listed value matches (any-of).
/// An empty list matches nothing. A missing "when" always matches.
/// </summary>
public sealed class WhenEvaluator(HostContext host, IReadOnlyList<string> roles, ToolResolver tools)
{
    /// <summary>Null when the target applies to this host; otherwise a short reason it doesn't.</summary>
    public string? WhyNot(WhenSpec? when)
    {
        if (when is null) return null;
        if (when.Os is { } os && !os.Contains(host.Os, StringComparer.OrdinalIgnoreCase))
            return $"when.os: this host is {host.Os}";
        if (when.Hosts is { } hosts && !hosts.Contains(host.Hostname, StringComparer.OrdinalIgnoreCase))
            return $"when.hosts: this host is {host.Hostname}";
        if (when.Roles is { } rs && !rs.Any(r => roles.Contains(r, StringComparer.OrdinalIgnoreCase)))
            return $"when.roles: this host has {string.Join(",", roles)}";
        if (when.Tools is { } ts && !ts.Any(tools.IsPresent))
            return $"when.tools: none of {string.Join(",", ts)} found";
        return null;
    }

    /// <summary>"default" plus the manifest's hosts entry for this hostname (case-insensitive).</summary>
    public static IReadOnlyList<string> RolesFor(Manifest m, HostContext host)
    {
        var roles = new List<string> { "default" };
        foreach ((string name, string[] extra) in m.Hosts)
            if (string.Equals(name, host.Hostname, StringComparison.OrdinalIgnoreCase))
                roles.AddRange(extra.Where(r => !roles.Contains(r, StringComparer.OrdinalIgnoreCase)));
        return roles;
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.WhenEvaluatorTests"
dotnet test
```

Expected: the class run shows `total: 7`, `failed: 0`. The full suite shows `total: 101`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/WhenEvaluator.cs tests/Fleetcfg.Tests/WhenEvaluatorTests.cs
git commit -m "feat(engine): evaluate when conditions"
```

---

## Task 10: Skill folders and backups

Covers copying a tree, comparing content (ignoring the marker and the meta file), replacing a whole folder by swapping a sibling into place with rollback on failure, and the takeover backup folder `~/.fleetcfg/backups/<timestamp>/`. Symbolic links and junctions are never copied or followed. `DeleteTree` removes a link itself and never the folder it points to. It deletes the `.fleetcfg` marker last, so a delete that fails partway leaves a folder that is still marked, and the next run's removal retries it.

**Files**
- create `src/Fleetcfg/SkillDirs.cs`
- test `tests/Fleetcfg.Tests/SkillDirsTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/SkillDirsTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class SkillDirsTests
{
    [Fact]
    public void Replace_into_empty_place_copies_content_and_adds_marker_but_not_meta()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "# alpha");
        box.RepoFile("skills/alpha/scripts/run.sh", "echo hi");
        box.RepoFile("skills/alpha/fleetcfg.skill.json", "{}");
        string dest = box.HomePath(".claude/skills/alpha");

        SkillDirs.Replace(Path.Combine(box.Repo, "skills", "alpha"), dest);

        Assert.Equal("# alpha", File.ReadAllText(Path.Combine(dest, "SKILL.md")));
        Assert.Equal("echo hi", File.ReadAllText(Path.Combine(dest, "scripts", "run.sh")));
        Assert.True(SkillDirs.IsManaged(dest));
        Assert.False(File.Exists(Path.Combine(dest, "fleetcfg.skill.json")));
        Assert.True(SkillDirs.SameContent(Path.Combine(box.Repo, "skills", "alpha"), dest));
    }

    [Fact]
    public void Replace_over_existing_folder_drops_stray_files_and_leaves_no_temp_folders()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "v2");
        box.HomeFile(".claude/skills/alpha/SKILL.md", "v1");
        box.HomeFile(".claude/skills/alpha/stray.txt", "x");
        string dest = box.HomePath(".claude/skills/alpha");

        SkillDirs.Replace(Path.Combine(box.Repo, "skills", "alpha"), dest);

        Assert.Equal("v2", File.ReadAllText(Path.Combine(dest, "SKILL.md")));
        Assert.False(File.Exists(Path.Combine(dest, "stray.txt")));
        Assert.Equal(["alpha"], Directory.GetDirectories(box.HomePath(".claude/skills")).Select(Path.GetFileName));
    }

    [Fact]
    public void SameContent_notices_changed_added_and_removed_files()
    {
        using var box = new Sandbox();
        string src = Path.GetDirectoryName(box.RepoFile("s/a/SKILL.md", "x"))!;
        string dest = box.HomePath("d/a");
        SkillDirs.Replace(src, dest);
        Assert.True(SkillDirs.SameContent(src, dest));

        File.WriteAllText(Path.Combine(dest, "SKILL.md"), "edited");
        Assert.False(SkillDirs.SameContent(src, dest));

        SkillDirs.Replace(src, dest);
        File.WriteAllText(Path.Combine(dest, "extra.md"), "x");
        Assert.False(SkillDirs.SameContent(src, dest));
    }

    [Fact]
    public void Backups_copy_files_and_folders_under_a_timestamped_root()
    {
        using var box = new Sandbox();
        string file = box.HomeFile(".codex/AGENTS.md", "mine");
        box.HomeFile(".claude/skills/x/SKILL.md", "theirs");
        var backups = new Backups(box.Host(), new DateTimeOffset(2026, 12, 6, 14, 30, 5, TimeSpan.Zero));

        string f = backups.Save(file);
        string d = backups.Save(box.HomePath(".claude/skills/x"));

        Assert.Equal(Path.Combine(box.Home, ".fleetcfg", "backups", "20261206-143005", ".codex", "AGENTS.md"), f);
        Assert.Equal("mine", File.ReadAllText(f));
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(d, "SKILL.md")));
    }

    [Fact]
    public void Links_are_neither_copied_nor_followed_when_deleting()
    {
        using var box = new Sandbox();
        string outside = Path.GetDirectoryName(box.RepoFile("outside/keep.md", "keep"))!;
        box.RepoFile("skills/alpha/SKILL.md", "a");
        string dest = box.HomePath(".claude/skills/alpha");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(box.Repo, "skills", "alpha", "linked"), outside);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip("creating symbolic links needs Developer Mode or admin on Windows");
        }

        SkillDirs.Replace(Path.Combine(box.Repo, "skills", "alpha"), dest);
        Assert.False(Path.Exists(Path.Combine(dest, "linked")));

        Directory.CreateSymbolicLink(Path.Combine(dest, "linked"), outside);
        SkillDirs.DeleteTree(dest);

        Assert.False(Directory.Exists(dest));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "keep.md")));
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.SkillDirsTests"
```

Expected: the build fails with `error CS0103: The name 'SkillDirs' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/SkillDirs.cs`

```csharp
using System.Globalization;

namespace Fleetcfg;

/// <summary>Whole-folder operations for skills.</summary>
public static class SkillDirs
{
    /// <summary>Marker file in every folder fleetcfg created. Only marked folders are ever deleted.</summary>
    public const string Marker = ".fleetcfg";

    /// <summary>Optional per-skill settings in the repo; never copied to the host.</summary>
    public const string MetaFile = "fleetcfg.skill.json";

    private const string MarkerText = "Managed by fleetcfg. Local edits are overwritten; delete this folder from the config repo instead.\n";

    public static bool IsManaged(string dir) => File.Exists(Path.Combine(dir, Marker));

    /// <summary>
    /// Copies every regular file under src into dest (created if needed). Symbolic links and junctions are skipped,
    /// never followed. Files for which include(relPath) is false are skipped.
    /// </summary>
    public static void CopyTree(string src, string dest, Func<string, bool>? include = null)
    {
        Directory.CreateDirectory(dest);
        foreach (string file in RegularFiles(src))
        {
            string rel = Path.GetRelativePath(src, file);
            if (include is not null && !include(rel)) continue;
            string to = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to, overwrite: true);
        }
    }

    /// <summary>True if dest holds exactly the skill's content files, byte for byte (marker and meta file ignored).</summary>
    public static bool SameContent(string src, string dest)
    {
        Dictionary<string, string> a = ContentFiles(src);
        Dictionary<string, string> b = ContentFiles(dest);
        if (a.Count != b.Count) return false;
        foreach ((string rel, string path) in a)
        {
            if (!b.TryGetValue(rel, out string? other)) return false;
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(other))) return false;
        }
        return true;
    }

    /// <summary>
    /// Builds the new folder beside dest, then swaps it in with two renames. If the swap fails, the old folder is
    /// put back and the exception propagates.
    /// </summary>
    public static void Replace(string src, string dest)
    {
        string parent = Path.GetDirectoryName(dest)!;
        string name = Path.GetFileName(dest);
        string pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        string tmp = Path.Combine(parent, $".{name}.fleetcfg-new-{pid}");
        string old = Path.Combine(parent, $".{name}.fleetcfg-old-{pid}");
        Directory.CreateDirectory(parent);
        DeleteTree(tmp);
        DeleteTree(old);
        try
        {
            CopyTree(src, tmp, IsContent);
            File.WriteAllText(Path.Combine(tmp, Marker), MarkerText);
            if (Directory.Exists(dest))
            {
                Directory.Move(dest, old);
                try
                {
                    Directory.Move(tmp, dest);
                }
                catch
                {
                    Directory.Move(old, dest);
                    throw;
                }
                DeleteTree(old);
            }
            else
            {
                Directory.Move(tmp, dest);
            }
        }
        finally
        {
            DeleteTree(tmp);
        }
    }

    /// <summary>
    /// Deletes a folder tree. A symbolic link or junction inside it is removed as a link: what it points to is
    /// never entered, and its attributes are never changed. The marker file goes last, so a delete that fails partway
    /// leaves a folder that is still marked, and the next run's removal retries it instead of skipping it as unmanaged.
    /// </summary>
    public static void DeleteTree(string dir)
    {
        var root = new DirectoryInfo(dir);
        if (!root.Exists) return;
        if (root.LinkTarget is not null)
        {
            DeleteLink(root);
            return;
        }
        foreach (FileSystemInfo entry in root.EnumerateFileSystemInfos().OrderBy(e => e.Name == Marker))
        {
            if (entry.LinkTarget is not null)
            {
                DeleteLink(entry);
            }
            else if (entry is DirectoryInfo sub)
            {
                DeleteTree(sub.FullName);
            }
            else
            {
                entry.Attributes = FileAttributes.Normal; // read-only files would refuse deletion
                entry.Delete();
            }
        }
        root.Attributes = FileAttributes.Directory;
        root.Delete();
    }

    private static void DeleteLink(FileSystemInfo link)
    {
        // A link to a folder is a directory entry on Windows and a plain file entry on Linux.
        if (link is DirectoryInfo && OperatingSystem.IsWindows()) Directory.Delete(link.FullName);
        else File.Delete(link.FullName);
    }

    /// <summary>Regular files under dir, recursing only into real folders (links are neither listed nor followed).</summary>
    private static IEnumerable<string> RegularFiles(string dir)
    {
        foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null) continue;
            if (entry is DirectoryInfo sub)
                foreach (string f in RegularFiles(sub.FullName)) yield return f;
            else
                yield return entry.FullName;
        }
    }

    private static bool IsContent(string rel) => rel != Marker && rel != MetaFile;

    private static Dictionary<string, string> ContentFiles(string dir) =>
        RegularFiles(dir)
            .Select(f => (Rel: Path.GetRelativePath(dir, f), Path: f))
            .Where(x => IsContent(x.Rel))
            .ToDictionary(x => x.Rel.Replace('\\', '/'), x => x.Path, StringComparer.Ordinal);
}

/// <summary>One run's backup folder: ~/.fleetcfg/backups/&lt;yyyyMMdd-HHmmss&gt;/&lt;path relative to home&gt;.</summary>
public sealed class Backups(HostContext host, DateTimeOffset now)
{
    public string Root { get; } = Path.Combine(
        host.StateDir, "backups", now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

    /// <summary>Copies a file or folder under home into the backup folder and returns where it went.</summary>
    public string Save(string absPath)
    {
        string dest = Path.Combine(Root, Path.GetRelativePath(host.Home, absPath));
        if (File.Exists(absPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(absPath, dest, overwrite: true);
        }
        else if (Directory.Exists(absPath))
        {
            SkillDirs.CopyTree(absPath, dest);
        }
        return dest;
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.SkillDirsTests"
dotnet test
```

Expected: the class run shows `total: 5`, `failed: 0`. The full suite shows `total: 106`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/SkillDirs.cs tests/Fleetcfg.Tests/SkillDirsTests.cs
git commit -m "feat(engine): add skill folder copy, swap and backups"
```

---

## Task 11: Planner

Turns the manifest and the previous state into targets and removals, and writes nothing. It collects every commit-level error and throws one `CommitInvalidException`, which covers bad paths, missing sources, `~/.claude/CLAUDE.md` as a destination, duplicate ids, bad fragments (including a `mcpServers` that isn't an object) and the secret scan. A destination can belong to only one entry, whatever its kind: a `files` and a `merges` entry for `~/c.json` is an error. Paths are compared with the host's `PathComparer`, so on Windows a case-only rename is the same target, not a removal plus a new file. Pruning policy: a file or merge whose `when` is false is skipped and kept, while one removed from the manifest is pruned. A skill not selected for this host is pruned.

**Files**
- create `src/Fleetcfg/Planner.cs`
- test `tests/Fleetcfg.Tests/PlannerTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/PlannerTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class PlannerTests
{
    private static Plan PlanFor(Sandbox box, string manifest, State? previous = null, HostContext? host = null)
    {
        box.RepoFile("fleetcfg.jsonc", manifest);
        HostContext h = host ?? box.Host();
        Manifest m = ManifestLoader.Load(box.Repo);
        return Planner.Build(box.Repo, m, h, previous ?? new State(), new ToolResolver(h, m.Tools, new FakeProbe()));
    }

    [Fact]
    public void Files_merges_and_skills_become_targets_with_home_ids()
    {
        using var box = new Sandbox();
        box.RepoFile("instructions/AGENTS.md", "x");
        box.RepoFile("fragments/claude.json", """{ "a": 1 }""");
        box.RepoFile("skills/alpha/SKILL.md", "a");
        box.RepoFile("skills/SOURCES.md", "not a skill: files at the top of skills/ are ignored");

        Plan p = PlanFor(box, """
            { "agent": {},
              "files": [ { "src": "instructions/AGENTS.md", "dest": "~/.codex/AGENTS.md" } ],
              "merges": [ { "file": "~/.claude/settings.json", "fragment": "fragments/claude.json" } ],
              "skills": { "src": "skills", "to": { "agents": "~/.agents/skills", "claude": "~/.claude/skills/" } } }
            """);

        Assert.Equal(
            ["file:~/.codex/AGENTS.md", "merge:~/.claude/settings.json", "skill:~/.agents/skills/alpha", "skill:~/.claude/skills/alpha"],
            p.Targets.Select(t => t.Id));
        Assert.All(p.Targets, t => Assert.True(t.Applies));
        Assert.Equal(box.HomePath(".codex/AGENTS.md"), ((FileTarget)p.Targets[0]).Dest);
    }

    [Fact]
    public void When_false_keeps_the_target_but_marks_it_not_applicable()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        Plan p = PlanFor(box, """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md", "when": { "os": ["windows"] } } ] }""");
        Assert.Equal("when.os: this host is linux", p.Targets.Single().NotApplicable);
    }

    [Fact]
    public void Skill_meta_limits_destinations_and_roles()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/only-claude/SKILL.md", "x");
        box.RepoFile("skills/only-claude/fleetcfg.skill.json", """{ "to": ["claude"] }""");
        box.RepoFile("skills/workers/SKILL.md", "x");
        box.RepoFile("skills/workers/fleetcfg.skill.json", """{ "roles": ["worker"] }""");

        Plan p = PlanFor(box, """{ "agent": {}, "skills": { "src": "skills", "to": { "agents": "~/.agents/skills", "claude": "~/.claude/skills" } } }""");

        Assert.Equal(["skill:~/.claude/skills/only-claude"], p.Targets.Select(t => t.Id));
    }

    [Fact]
    public void Owned_targets_no_longer_declared_become_removals()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        var previous = new State
        {
            Targets =
            {
                ["file:~/a.md"] = new TargetState { Kind = "file" },
                ["file:~/gone.md"] = new TargetState { Kind = "file" },
                ["skill:~/.claude/skills/old"] = new TargetState { Kind = "skill" },
            },
        };

        Plan p = PlanFor(box, """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md", "when": { "os": ["windows"] } } ] }""", previous);

        Assert.Equal(["file:~/gone.md", "skill:~/.claude/skills/old"], p.Removals.Select(r => r.Id));
        Assert.Equal(box.HomePath(".claude/skills/old"), p.Removals[1].Dest);
    }

    [Fact]
    public void Secret_names_come_only_from_an_applicable_t3_fragment()
    {
        using var box = new Sandbox();
        box.RepoFile("fragments/t3.json", """
            { "mcpServers": { "github": { "transport": { "type": "http", "url": "u",
              "headers": [ { "name": "Authorization", "value": "Bearer ${GITHUB_PAT}", "sensitive": false } ] } } } }
            """);
        Plan p = PlanFor(box, """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3.json", "validate": "t3-settings" } ] }""");
        Assert.Equal(["GITHUB_PAT"], p.SecretNames);
    }

    [Theory]
    [InlineData("""{ "agent": {}, "files": [ { "src": "missing.md", "dest": "~/x.md" } ] }""", "does not exist")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/.claude/CLAUDE.md" } ] }""", "never a target")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "/etc/x" } ] }""", "must start with ~/")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "../a.md", "dest": "~/x" } ] }""", "must not contain")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/x" }, { "src": "a.md", "dest": "~/x" } ] }""", "already a target")]
    [InlineData("""{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/c.json" } ], "merges": [ { "file": "~/c.json", "fragment": "ok.json" } ] }""", "already a target")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "list.json", "validate": "t3-settings" } ] }""", "must be an object")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "bad.json" } ] }""", "bad.json")]
    [InlineData("""{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "ref.json" } ] }""", "only allowed")]
    [InlineData("""{ "agent": {}, "skills": { "src": "nope", "to": { "c": "~/s" } } }""", "not a folder")]
    public void Invalid_commits_list_every_error_and_write_nothing(string manifest, string mentions)
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        box.RepoFile("bad.json", "{ nope");
        box.RepoFile("ref.json", """{ "env": { "X": "${X}" } }""");
        box.RepoFile("ok.json", """{ "a": 1 }""");
        box.RepoFile("list.json", """{ "mcpServers": [] }""");

        var e = Assert.Throws<CommitInvalidException>(() => PlanFor(box, manifest));

        Assert.Contains(e.Errors, err => err.Contains(mentions));
        Assert.Empty(Directory.GetFileSystemEntries(box.Home));
    }

    [Fact]
    public void Case_only_rename_is_a_removal_on_linux_and_the_same_target_on_windows()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        const string manifest = """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""";
        var previous = new State { Targets = { ["file:~/A.md"] = new TargetState { Kind = "file" } } };

        Plan linux = PlanFor(box, manifest, previous, box.Host("linux"));
        Plan windows = PlanFor(box, manifest, previous, box.Host("windows"));

        Assert.Equal(["file:~/A.md"], linux.Removals.Select(r => r.Id));
        Assert.Empty(windows.Removals);
    }

    [Fact]
    public void Same_dest_twice_is_fine_when_only_one_applies()
    {
        using var box = new Sandbox();
        box.RepoFile("a.md", "x");
        Plan p = PlanFor(box, """
            { "agent": {}, "files": [
              { "src": "a.md", "dest": "~/x", "when": { "os": ["linux"] } },
              { "src": "a.md", "dest": "~/x", "when": { "os": ["windows"] } } ] }
            """);
        Assert.Single(p.Targets, t => t.Applies);
    }

    [Fact]
    public void Skill_meta_naming_an_unknown_destination_is_an_error()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/a/SKILL.md", "x");
        box.RepoFile("skills/a/fleetcfg.skill.json", """{ "to": ["cursor"] }""");
        var e = Assert.Throws<CommitInvalidException>(() =>
            PlanFor(box, """{ "agent": {}, "skills": { "src": "skills", "to": { "claude": "~/.claude/skills" } } }"""));
        Assert.Contains(e.Errors, err => err.Contains("\"cursor\""));
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.PlannerTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'Plan' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/Planner.cs`

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg;

/// <summary>One desired target. NotApplicable is null when "when" matches this host.</summary>
public abstract record TargetPlan(string Id, string? NotApplicable)
{
    public bool Applies => NotApplicable is null;
}

public sealed record FileTarget(string Id, string? NotApplicable, string Source, string Dest)
    : TargetPlan(Id, NotApplicable);

public sealed record MergeTarget(string Id, string? NotApplicable, string Dest, JsonObject Fragment, string? Validate)
    : TargetPlan(Id, NotApplicable);

public sealed record SkillTarget(string Id, string? NotApplicable, string Name, string Source, string Dest)
    : TargetPlan(Id, NotApplicable);

/// <summary>An owned target that is no longer declared. Kind is "file", "merge" or "skill".</summary>
public sealed record Removal(string Id, string Kind, string Dest, TargetState Recorded);

/// <summary>
/// Everything a run needs, computed without writing. Tools is the resolver used while planning (versions are cached),
/// so M5 ensures reuse it: new WhenEvaluator(host, plan.Roles, plan.Tools).
/// </summary>
public sealed record Plan(
    string RepoDir,
    Manifest Manifest,
    IReadOnlyList<string> Roles,
    IReadOnlyList<TargetPlan> Targets,
    IReadOnlyList<Removal> Removals,
    IReadOnlyList<string> SecretNames,
    ToolResolver Tools);

public static class TargetIds
{
    public const string File = "file";
    public const string Merge = "merge";
    public const string Skill = "skill";

    public static string Make(string kind, string normalizedTilde) => $"{kind}:{normalizedTilde}";

    public static (string Kind, string TildePath) Parse(string id)
    {
        int colon = id.IndexOf(':');
        if (colon <= 0) throw new ArgumentException($"bad target id: {id}", nameof(id));
        return (id[..colon], id[(colon + 1)..]);
    }
}

/// <summary>
/// Turns a manifest into targets. Reads the repo and the host's tool/role facts but writes nothing.
/// Pruning rules: a file or merge whose "when" is false is left alone (tool detection can flicker);
/// one that is gone from the manifest is removed. A skill that is gone from the repo, or no longer
/// selected for this host by its roles/to, is removed.
/// </summary>
public static class Planner
{
    public static Plan Build(string repoDir, Manifest m, HostContext host, State previous, ToolResolver tools)
    {
        IReadOnlyList<string> roles = WhenEvaluator.RolesFor(m, host);
        var when = new WhenEvaluator(host, roles, tools);
        var errors = new List<string>();
        var targets = new List<TargetPlan>();
        // One comparison policy for ids, destinations and state keys: ignore case on Windows, exact on Linux.
        StringComparer paths = host.PathComparer;
        var declared = new HashSet<string>(paths);
        var secretNames = new SortedSet<string>(StringComparer.Ordinal);

        void AddTarget(TargetPlan t, string where)
        {
            string dest = TargetIds.Parse(t.Id).TildePath;
            TargetPlan? other = targets.FirstOrDefault(x => x.Applies && paths.Equals(TargetIds.Parse(x.Id).TildePath, dest));
            if (t.Applies && other is not null)
                errors.Add($"{where}: {dest} is already a target of this host ({other.Id})");
            declared.Add(t.Id);
            targets.Add(t);
        }

        for (int i = 0; i < m.Files.Count; i++)
        {
            FileSpec f = m.Files[i];
            string where = $"files[{i}]";
            string? dest = HomeTarget(f.Dest, where, errors);
            string? src = InRepo(repoDir, f.Src, where, errors);
            if (dest is null || src is null) continue;
            if (!File.Exists(src)) errors.Add($"{where}: {f.Src} does not exist in the repo");
            AddTarget(new FileTarget(TargetIds.Make(TargetIds.File, dest), when.WhyNot(f.When), src, host.Expand(dest)), where);
        }

        for (int i = 0; i < m.Merges.Count; i++)
        {
            MergeSpec mg = m.Merges[i];
            string where = $"merges[{i}]";
            string? dest = HomeTarget(mg.File, where, errors);
            string? fragPath = InRepo(repoDir, mg.Fragment, where, errors);
            if (dest is null || fragPath is null) continue;
            JsonObject fragment;
            try
            {
                fragment = JsonMerge.ParseObject(File.ReadAllText(fragPath), mg.Fragment);
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                errors.Add($"{where}: {e.Message}");
                continue;
            }
            try
            {
                JsonMerge.Leaves(fragment); // shape check: a "mcpServers" that is not an object
            }
            catch (JsonException e)
            {
                errors.Add($"{where}: {mg.Fragment}: {e.Message}");
                continue;
            }
            bool isT3 = mg.Validate == T3SettingsValidator.Name;
            errors.AddRange(SecretScan.Check(fragment, mg.Fragment, allowReferences: isT3));
            var target = new MergeTarget(TargetIds.Make(TargetIds.Merge, dest), when.WhyNot(mg.When), host.Expand(dest), fragment, mg.Validate);
            AddTarget(target, where);
            if (target.Applies && isT3) secretNames.UnionWith(SecretScan.ReferencedNames(fragment));
        }

        if (m.Skills is { } skills)
            PlanSkills(repoDir, skills, roles, host, errors, AddTarget);

        if (errors.Count > 0) throw new CommitInvalidException(errors);

        var removals = previous.Targets
            .Where(kv => !declared.Contains(kv.Key))
            .Select(kv =>
            {
                (string kind, string tilde) = TargetIds.Parse(kv.Key);
                return new Removal(kv.Key, kind, host.Expand(tilde), kv.Value);
            })
            .ToList();

        return new Plan(repoDir, m, roles, targets, removals, secretNames.ToList(), tools);
    }

    private static void PlanSkills(string repoDir, SkillsSpec skills, IReadOnlyList<string> roles, HostContext host,
        List<string> errors, Action<TargetPlan, string> add)
    {
        string? root = InRepo(repoDir, skills.Src, "skills.src", errors);
        if (root is null) return;
        if (!Directory.Exists(root))
        {
            errors.Add($"skills.src: {skills.Src} is not a folder in the repo");
            return;
        }
        var destRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string to) in skills.To)
        {
            string? d = HomeTarget(to, $"skills.to.{key}", errors);
            if (d is not null) destRoots[key] = d;
        }

        foreach (string dir in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(dir);
            if (name.StartsWith('.')) continue;
            string where = $"skills/{name}";
            SkillMeta meta;
            string metaPath = Path.Combine(dir, SkillDirs.MetaFile);
            try
            {
                meta = File.Exists(metaPath) ? ManifestLoader.ReadSkillMeta(metaPath) : new SkillMeta();
            }
            catch (ManifestException e)
            {
                errors.Add($"{where}: {e.Message}");
                continue;
            }
            foreach (string key in meta.To ?? [])
                if (!skills.To.ContainsKey(key)) errors.Add($"{where}: to \"{key}\" is not a key of skills.to");
            if (meta.Roles is { } r && !r.Any(x => roles.Contains(x, StringComparer.OrdinalIgnoreCase))) continue;

            foreach ((string key, string destRoot) in destRoots)
            {
                if (meta.To is { } to && !to.Contains(key, StringComparer.Ordinal)) continue;
                string dest = destRoot + "/" + name;
                add(new SkillTarget(TargetIds.Make(TargetIds.Skill, dest), null, name, dir, host.Expand(dest)), where);
            }
        }
    }

    private static string? HomeTarget(string raw, string where, List<string> errors)
    {
        try
        {
            string dest = TildePath.Normalize(raw);
            if (string.Equals(dest, "~/.claude/CLAUDE.md", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{where}: ~/.claude/CLAUDE.md is the user's own file and is never a target");
                return null;
            }
            return dest;
        }
        catch (ManifestException e)
        {
            errors.Add($"{where}: {e.Message}");
            return null;
        }
    }

    private static string? InRepo(string repoDir, string raw, string where, List<string> errors)
    {
        try
        {
            return RepoPath.Resolve(repoDir, raw);
        }
        catch (ManifestException e)
        {
            errors.Add($"{where}: {e.Message}");
            return null;
        }
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.PlannerTests"
dotnet test
```

Expected: the class run shows `total: 18`, `failed: 0`. The full suite shows `total: 124`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/Planner.cs tests/Fleetcfg.Tests/PlannerTests.cs
git commit -m "feat(engine): plan targets and removals from manifest and state"
```

---

## Task 12: File targets

Files are owned whole. If the content is equal, nothing happens. Otherwise the first takeover of a file fleetcfg didn't create is backed up, then the file is written. A file removed from the manifest is deleted only if state says fleetcfg owns it. Appliers record ownership only through `ApplyContext.Own` and `Disown`. `Own` replaces a record whose key differs only in case on Windows.

**Files**
- create `src/Fleetcfg/ApplyContext.cs`
- create `src/Fleetcfg/FileApplier.cs`
- test `tests/Fleetcfg.Tests/FileApplierTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/FileApplierTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class FileApplierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    private static (FileTarget Target, ApplyContext Ctx) Setup(Sandbox box, string content, State? state = null, bool dryRun = false)
    {
        string src = box.RepoFile("instructions/AGENTS.md", content);
        var t = new FileTarget("file:~/.codex/AGENTS.md", null, src, box.HomePath(".codex/AGENTS.md"));
        var ctx = new ApplyContext(box.Host(), new Backups(box.Host(), Now), state ?? new State(), dryRun);
        return (t, ctx);
    }

    [Fact]
    public void Creates_a_missing_file_and_records_ownership()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "shared rules");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Created, r.Status);
        Assert.Equal("shared rules", box.ReadHome(".codex/AGENTS.md"));
        Assert.Equal("file", ctx.Next.Targets[t.Id].Kind);
    }

    [Fact]
    public void Identical_file_is_unchanged_and_not_rewritten()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "same");
        box.HomeFile(".codex/AGENTS.md", "same");
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(t.Dest, stamp);

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Unchanged, r.Status);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(t.Dest));
        Assert.False(Directory.Exists(ctx.Backups.Root));
    }

    [Fact]
    public void First_takeover_of_a_different_file_backs_it_up_then_replaces_it()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "from repo");
        box.HomeFile(".codex/AGENTS.md", "user's own notes");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("from repo", box.ReadHome(".codex/AGENTS.md"));
        string backup = Path.Combine(ctx.Backups.Root, ".codex", "AGENTS.md");
        Assert.Equal("user's own notes", File.ReadAllText(backup));
        Assert.Contains(backup, r.Message);
    }

    [Fact]
    public void Drift_on_an_owned_file_is_repaired_without_a_backup()
    {
        using var box = new Sandbox();
        var state = new State { Targets = { ["file:~/.codex/AGENTS.md"] = new TargetState { Kind = "file" } } };
        var (t, ctx) = Setup(box, "from repo", state);
        box.HomeFile(".codex/AGENTS.md", "hand edit");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Null(r.Message);
        Assert.False(Directory.Exists(ctx.Backups.Root));
    }

    [Fact]
    public void Dry_run_reports_but_writes_nothing()
    {
        using var box = new Sandbox();
        var (t, ctx) = Setup(box, "from repo", dryRun: true);
        box.HomeFile(".codex/AGENTS.md", "mine");

        TargetResult r = FileApplier.Apply(t, ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("mine", box.ReadHome(".codex/AGENTS.md"));
        Assert.False(Directory.Exists(ctx.Backups.Root));
    }

    [Fact]
    public void Remove_deletes_the_file_and_the_record()
    {
        using var box = new Sandbox();
        string dest = box.HomeFile("old.md", "x");
        var state = new State { Targets = { ["file:~/old.md"] = new TargetState { Kind = "file" } } };
        var ctx = new ApplyContext(box.Host(), new Backups(box.Host(), Now), state, dryRun: false);

        TargetResult r = FileApplier.Remove(new Removal("file:~/old.md", "file", dest, state.Targets["file:~/old.md"]), ctx);

        Assert.Equal(TargetStatus.Removed, r.Status);
        Assert.False(File.Exists(dest));
        Assert.Empty(ctx.Next.Targets);
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.FileApplierTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'ApplyContext' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/ApplyContext.cs`

```csharp
namespace Fleetcfg;

/// <summary>Shared by the appliers for one run. Appliers record ownership in Next.Targets.</summary>
public sealed class ApplyContext(HostContext host, Backups backups, State next, bool dryRun)
{
    public HostContext Host { get; } = host;
    public Backups Backups { get; } = backups;
    public State Next { get; } = next;
    public bool DryRun { get; } = dryRun;

    /// <summary>Records ownership under exactly this id (re-keys a record whose id differed only by case on Windows).</summary>
    public void Own(string id, TargetState state)
    {
        Next.Targets.Remove(id);
        Next.Targets[id] = state;
    }

    /// <summary>Forgets ownership. Call only once the target is really gone, so a failed delete is retried next run.</summary>
    public void Disown(string id) => Next.Targets.Remove(id);

    /// <summary>Backs up an existing, not-yet-owned target and returns the note for the result.</summary>
    public string TakeOver(string path) =>
        DryRun ? "would back up the existing copy first" : "backed up to " + Backups.Save(path);
}
```

`src/Fleetcfg/FileApplier.cs`

```csharp
namespace Fleetcfg;

public static class FileApplier
{
    public static TargetResult Apply(FileTarget t, ApplyContext c)
    {
        byte[] want = File.ReadAllBytes(t.Source);
        bool owned = c.Next.Targets.ContainsKey(t.Id);
        bool exists = File.Exists(t.Dest);
        if (exists && File.ReadAllBytes(t.Dest).AsSpan().SequenceEqual(want))
        {
            c.Own(t.Id, new TargetState { Kind = TargetIds.File });
            return new TargetResult(t.Id, TargetStatus.Unchanged);
        }
        string? note = exists && !owned ? c.TakeOver(t.Dest) : null;
        if (!c.DryRun) AtomicFile.Write(t.Dest, want);
        c.Own(t.Id, new TargetState { Kind = TargetIds.File });
        return new TargetResult(t.Id, exists ? TargetStatus.Updated : TargetStatus.Created, note);
    }

    public static TargetResult Remove(Removal r, ApplyContext c)
    {
        bool exists = File.Exists(r.Dest);
        if (exists && !c.DryRun) File.Delete(r.Dest);
        c.Disown(r.Id);
        return new TargetResult(r.Id, TargetStatus.Removed, exists ? null : "already absent");
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.FileApplierTests"
dotnet test
```

Expected: the class run shows `total: 6`, `failed: 0`. The full suite shows `total: 130`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/ApplyContext.cs src/Fleetcfg/FileApplier.cs tests/Fleetcfg.Tests/FileApplierTests.cs
git commit -m "feat(engine): apply and remove file targets"
```

---

## Task 13: JSON merge targets

The steps: re-read the target, refuse it if it isn't strict JSON, prune leaves recorded last time but no longer in the fragment, set the current leaves, validate (t3), and write only if the result differs. A failed validation leaves the file byte-identical and keeps the old record. The write uses the preserving `Serialize`, so only the members that hold managed leaves are reformatted. A removal writes only if it actually removed something, and then says `managed keys removed`. The engine uses that message to decide on a T3 restart.

**Files**
- create `src/Fleetcfg/MergeApplier.cs`
- test `tests/Fleetcfg.Tests/MergeApplierTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/MergeApplierTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class MergeApplierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private const string Id = "merge:~/.claude/settings.json";

    private static MergeTarget Target(Sandbox box, string fragment, string? validate = null) =>
        new(Id, null, box.HomePath(".claude/settings.json"), JsonMerge.ParseObject(fragment, "frag"), validate);

    private static ApplyContext Ctx(Sandbox box, State? state = null, bool dryRun = false) =>
        new(box.Host(), new Backups(box.Host(), Now), state ?? new State(), dryRun);

    private static string N(string s) => s.Replace("\r\n", "\n");

    [Fact]
    public void Creates_the_file_from_the_fragment_when_missing()
    {
        using var box = new Sandbox();
        var ctx = Ctx(box);

        var r = MergeApplier.Apply(Target(box, """{ "permissions": { "defaultMode": "acceptEdits" } }"""), ctx);

        Assert.Equal(TargetStatus.Created, r.Status);
        Assert.Equal("{\n  \"permissions\": {\n    \"defaultMode\": \"acceptEdits\"\n  }\n}\n", N(box.ReadHome(".claude/settings.json")));
        Assert.Equal(["/permissions/defaultMode"], ctx.Next.Targets[Id].Leaves);
    }

    [Fact]
    public void Merges_into_existing_file_keeping_other_keys_and_backs_up_on_first_takeover()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", "{\n  \"theme\": \"dark\",\n  \"permissions\": { \"deny\": [\"rm\"] }\n}\n");
        var ctx = Ctx(box);

        var r = MergeApplier.Apply(Target(box, """{ "permissions": { "defaultMode": "acceptEdits" } }"""), ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        var doc = JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t");
        Assert.Equal("dark", doc["theme"]!.GetValue<string>());
        Assert.Equal("rm", doc["permissions"]!["deny"]![0]!.GetValue<string>());
        Assert.Equal("acceptEdits", doc["permissions"]!["defaultMode"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(ctx.Backups.Root, ".claude", "settings.json")));
    }

    [Fact]
    public void Second_apply_is_unchanged_and_does_not_touch_the_file()
    {
        using var box = new Sandbox();
        var t = Target(box, """{ "a": 1 }""");
        var first = Ctx(box);
        MergeApplier.Apply(t, first);
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(t.Dest, stamp);

        var r = MergeApplier.Apply(t, Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Unchanged, r.Status);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(t.Dest));
    }

    [Fact]
    public void Key_dropped_from_the_fragment_is_pruned_and_hand_added_key_survives()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", """{ "mine": { "x": 1 } }""");
        var first = Ctx(box);
        MergeApplier.Apply(Target(box, """{ "a": 1, "b": { "c": 2 } }"""), first);

        var r = MergeApplier.Apply(Target(box, """{ "a": 1 }"""), Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("""{"mine":{"x":1},"a":1}""", JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t").ToJsonString());
    }

    [Fact]
    public void Drifted_managed_key_is_restored()
    {
        using var box = new Sandbox();
        var first = Ctx(box);
        MergeApplier.Apply(Target(box, """{ "a": 1 }"""), first);
        box.HomeFile(".claude/settings.json", """{ "a": 2, "z": true }""");

        var r = MergeApplier.Apply(Target(box, """{ "a": 1 }"""), Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("""{"a":1,"z":true}""", JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t").ToJsonString());
    }

    [Fact]
    public void Target_with_comments_is_refused_and_left_byte_identical()
    {
        using var box = new Sandbox();
        string original = "{\n  // mine\n  \"a\": 1\n}\n";
        box.HomeFile(".claude/settings.json", original);

        var r = MergeApplier.Apply(Target(box, """{ "b": 2 }"""), Ctx(box));

        Assert.Equal(TargetStatus.Refused, r.Status);
        Assert.Contains("not strict JSON", r.Message);
        Assert.Equal(original, box.ReadHome(".claude/settings.json"));
    }

    [Fact]
    public void Bad_t3_fragment_is_refused_leaves_file_identical_and_keeps_old_record()
    {
        using var box = new Sandbox();
        string original = """{ "mcpServers": { "theirs": { "enabled": true } } }""";
        box.HomeFile(".claude/settings.json", original);
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/mcpServers/old"] } } };
        var ctx = Ctx(box, state);
        string bad = """
            { "mcpServers": { "github": { "transport": { "type": "http", "url": "u",
              "headers": [ { "name": "Authorization", "value": "${GITHUB_PAT}", "sensitive": true } ] } } } }
            """;

        var r = MergeApplier.Apply(Target(box, bad, "t3-settings"), ctx);

        Assert.Equal(TargetStatus.Refused, r.Status);
        Assert.Contains("sensitive", r.Message);
        Assert.Equal(original, box.ReadHome(".claude/settings.json"));
        Assert.Equal(["/mcpServers/old"], ctx.Next.Targets[Id].Leaves);
    }

    [Fact]
    public void Owned_mcp_server_is_replaced_whole_while_others_stay()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", """
            { "mcpServers": {
                "github": { "transport": { "type": "http", "url": "old", "headers": [ { "name": "X", "value": "${X}", "sensitive": false } ] } },
                "theirs": { "transport": { "type": "http", "url": "keep" } } } }
            """);
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/mcpServers/github"] } } };

        var r = MergeApplier.Apply(Target(box, """{ "mcpServers": { "github": { "transport": { "type": "http", "url": "new" } } } }""", "t3-settings"), Ctx(box, state));

        Assert.Equal(TargetStatus.Updated, r.Status);
        var doc = JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t");
        Assert.Equal("""{"transport":{"type":"http","url":"new"}}""", doc["mcpServers"]!["github"]!.ToJsonString());
        Assert.Equal("keep", doc["mcpServers"]!["theirs"]!["transport"]!["url"]!.GetValue<string>());
    }

    [Fact]
    public void Empty_server_map_prunes_only_the_managed_servers()
    {
        using var box = new Sandbox();
        box.HomeFile(".claude/settings.json", """
            { "mcpServers": {
                "mine": { "transport": { "type": "http", "url": "m" } },
                "theirs": { "transport": { "type": "http", "url": "keep" } } } }
            """);
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/mcpServers/mine"] } } };
        var ctx = Ctx(box, state);

        var r = MergeApplier.Apply(Target(box, """{ "mcpServers": {} }""", "t3-settings"), ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        var doc = JsonMerge.ParseObject(box.ReadHome(".claude/settings.json"), "t");
        Assert.Null(doc["mcpServers"]!["mine"]);
        Assert.Equal("keep", doc["mcpServers"]!["theirs"]!["transport"]!["url"]!.GetValue<string>());
        Assert.Empty(ctx.Next.Targets[Id].Leaves!);
    }

    [Fact]
    public void Hand_written_members_keep_their_bytes_through_update_and_prune()
    {
        using var box = new Sandbox();
        const string statusLine = """{"type":"command",  "command": "st\u00e4tus"}""";
        box.HomeFile(".claude/settings.json", "{\"statusLine\":" + statusLine + ",\"permissions\":{\"defaultMode\":\"x\"},\"old\":1}");
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/permissions/defaultMode", "/old"] } } };

        var r = MergeApplier.Apply(Target(box, """{ "permissions": { "defaultMode": "y" } }"""), Ctx(box, state));

        Assert.Equal(TargetStatus.Updated, r.Status);
        string text = box.ReadHome(".claude/settings.json");
        Assert.Contains("\"statusLine\": " + statusLine, text);
        Assert.DoesNotContain("old", text);
        Assert.Contains("\"defaultMode\": \"y\"", text);
    }

    [Fact]
    public void Remove_prunes_recorded_leaves_and_keeps_the_rest()
    {
        using var box = new Sandbox();
        string dest = box.HomeFile(".claude/settings.json", """{ "a": 1, "mine": 2 }""");
        var state = new State { Targets = { [Id] = new TargetState { Kind = "merge", Leaves = ["/a"] } } };
        var ctx = Ctx(box, state);

        var r = MergeApplier.Remove(new Removal(Id, "merge", dest, state.Targets[Id]), ctx);

        Assert.Equal(TargetStatus.Removed, r.Status);
        Assert.Equal(MergeApplier.KeysRemoved, r.Message);
        Assert.Equal("""{"mine":2}""", JsonMerge.ParseObject(File.ReadAllText(dest), "t").ToJsonString());
        Assert.Empty(ctx.Next.Targets);
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.MergeApplierTests"
```

Expected: the build fails with `error CS0103: The name 'MergeApplier' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/MergeApplier.cs`

```csharp
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg;

public static class MergeApplier
{
    /// <summary>Message of a removal that changed the file (the engine turns it into "t3: restart pending" for T3).</summary>
    public const string KeysRemoved = "managed keys removed";

    public static TargetResult Apply(MergeTarget t, ApplyContext c)
    {
        c.Next.Targets.TryGetValue(t.Id, out TargetState? recorded);
        if (!TryReadTarget(t.Dest, out JsonObject root, out string? text, out string? error))
            return new TargetResult(t.Id, TargetStatus.Refused, error);

        JsonNode before = root.DeepClone();
        List<(string Pointer, JsonNode? Value)> leaves = JsonMerge.Leaves(t.Fragment);
        var current = leaves.Select(l => l.Pointer).ToList();
        var pruned = (recorded?.Leaves ?? []).Where(old => !current.Contains(old, StringComparer.Ordinal)).ToList();
        foreach (string old in pruned)
            JsonMerge.Remove(root, old);
        foreach ((string ptr, JsonNode? value) in leaves)
            JsonMerge.Set(root, ptr, value);

        if (t.Validate == T3SettingsValidator.Name)
        {
            IEnumerable<string> owned = (t.Fragment["mcpServers"] as JsonObject)?.Select(kv => kv.Key) ?? [];
            List<string> problems = T3SettingsValidator.Validate(root, owned);
            if (problems.Count > 0)
                return new TargetResult(t.Id, TargetStatus.Refused, "not written: " + string.Join("; ", problems));
        }

        var record = new TargetState { Kind = TargetIds.Merge, Leaves = current, Validate = t.Validate };
        if (JsonNode.DeepEquals(before, root))
        {
            c.Own(t.Id, record);
            return new TargetResult(t.Id, TargetStatus.Unchanged);
        }

        bool exists = text is not null;
        var touched = current.Concat(pruned).Select(JsonMerge.TopKey).ToHashSet(StringComparer.Ordinal);
        byte[] bytes = JsonMerge.Serialize(root, text, touched);
        JsonMerge.ParseObject(Encoding.UTF8.GetString(bytes), t.Dest); // the candidate must parse before it replaces anything
        string? note = exists && recorded is null ? c.TakeOver(t.Dest) : null;
        if (!c.DryRun) AtomicFile.Write(t.Dest, bytes);
        c.Own(t.Id, record);
        return new TargetResult(t.Id, exists ? TargetStatus.Updated : TargetStatus.Created, note);
    }

    public static TargetResult Remove(Removal r, ApplyContext c)
    {
        if (!TryReadTarget(r.Dest, out JsonObject root, out string? text, out string? error))
            return new TargetResult(r.Id, TargetStatus.Refused, error); // keep the record; retry next run
        string message = "already absent";
        if (text is not null)
        {
            JsonNode before = root.DeepClone();
            List<string> leaves = r.Recorded.Leaves ?? [];
            foreach (string ptr in leaves) JsonMerge.Remove(root, ptr);
            message = "nothing left to remove";
            if (!JsonNode.DeepEquals(before, root))
            {
                var touched = leaves.Select(JsonMerge.TopKey).ToHashSet(StringComparer.Ordinal);
                if (!c.DryRun) AtomicFile.Write(r.Dest, JsonMerge.Serialize(root, text, touched));
                message = KeysRemoved;
            }
        }
        c.Disown(r.Id);
        return new TargetResult(r.Id, TargetStatus.Removed, message);
    }

    /// <summary>text is null when the file doesn't exist.</summary>
    private static bool TryReadTarget(string path, out JsonObject root, out string? text, out string? error)
    {
        text = File.Exists(path) ? File.ReadAllText(path) : null;
        error = null;
        root = new JsonObject();
        if (text is null) return true;
        try
        {
            root = JsonMerge.ParseObject(text, path);
            return true;
        }
        catch (JsonException e)
        {
            error = $"target is not strict JSON, not written: {e.Message}";
            return false;
        }
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.MergeApplierTests"
dotnet test
```

Expected: the class run shows `total: 11`, `failed: 0`. The full suite shows `total: 141`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/MergeApplier.cs tests/Fleetcfg.Tests/MergeApplierTests.cs
git commit -m "feat(engine): apply JSON merges with last-applied pruning"
```

---

## Task 14: Skill targets

Copies a skill to each destination with a `.fleetcfg` marker. An unmarked folder with the same name is backed up before takeover. Removal deletes only marked folders, and drops the record only after the folder is gone. A delete that fails partway (for example, a file held open on Windows) keeps the record, so the next run retries.

**Files**
- create `src/Fleetcfg/SkillApplier.cs`
- test `tests/Fleetcfg.Tests/SkillApplierTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/SkillApplierTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class SkillApplierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    private static SkillTarget Target(Sandbox box, string name = "alpha") =>
        new($"skill:~/.claude/skills/{name}", null, name, Path.Combine(box.Repo, "skills", name), box.HomePath($".claude/skills/{name}"));

    private static ApplyContext Ctx(Sandbox box, State? state = null) =>
        new(box.Host(), new Backups(box.Host(), Now), state ?? new State(), dryRun: false);

    [Fact]
    public void Creates_then_reports_unchanged()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "a");
        var first = Ctx(box);

        Assert.Equal(TargetStatus.Created, SkillApplier.Apply(Target(box), first).Status);
        Assert.Equal(TargetStatus.Unchanged, SkillApplier.Apply(Target(box), Ctx(box, first.Next)).Status);
        Assert.True(SkillDirs.IsManaged(Target(box).Dest));
    }

    [Fact]
    public void Unmarked_existing_folder_is_backed_up_then_taken_over()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "repo");
        box.HomeFile(".claude/skills/alpha/SKILL.md", "hand installed");
        var ctx = Ctx(box);

        var r = SkillApplier.Apply(Target(box), ctx);

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Equal("repo", box.ReadHome(".claude/skills/alpha/SKILL.md"));
        Assert.Equal("hand installed", File.ReadAllText(Path.Combine(ctx.Backups.Root, ".claude", "skills", "alpha", "SKILL.md")));
    }

    [Fact]
    public void Edited_managed_skill_is_restored()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "repo");
        var first = Ctx(box);
        SkillApplier.Apply(Target(box), first);
        box.HomeFile(".claude/skills/alpha/SKILL.md", "edited");

        var r = SkillApplier.Apply(Target(box), Ctx(box, first.Next));

        Assert.Equal(TargetStatus.Updated, r.Status);
        Assert.Null(r.Message);
        Assert.Equal("repo", box.ReadHome(".claude/skills/alpha/SKILL.md"));
    }

    [Fact]
    public void Remove_deletes_only_marked_folders()
    {
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "a");
        var ctx = Ctx(box);
        SkillApplier.Apply(Target(box), ctx);
        box.HomeFile(".claude/skills/handmade/SKILL.md", "mine");

        var removed = SkillApplier.Remove(new Removal("skill:~/.claude/skills/alpha", "skill", Target(box).Dest, new TargetState { Kind = "skill" }), ctx);
        var kept = SkillApplier.Remove(new Removal("skill:~/.claude/skills/handmade", "skill", box.HomePath(".claude/skills/handmade"), new TargetState { Kind = "skill" }), ctx);

        Assert.Equal(TargetStatus.Removed, removed.Status);
        Assert.False(Directory.Exists(Target(box).Dest));
        Assert.Equal(TargetStatus.Skipped, kept.Status);
        Assert.Equal("mine", box.ReadHome(".claude/skills/handmade/SKILL.md"));
    }

    [Fact]
    public void A_failed_delete_keeps_the_ownership_record()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "needs Windows file locking to make the delete fail");
        using var box = new Sandbox();
        box.RepoFile("skills/alpha/SKILL.md", "a");
        var ctx = Ctx(box);
        SkillApplier.Apply(Target(box), ctx);
        var removal = new Removal("skill:~/.claude/skills/alpha", "skill", Target(box).Dest, new TargetState { Kind = "skill" });

        using (new FileStream(Path.Combine(Target(box).Dest, "SKILL.md"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => SkillApplier.Remove(removal, ctx));

        Assert.Contains("skill:~/.claude/skills/alpha", ctx.Next.Targets.Keys);

        // Fault cleared: the retry deletes the folder and only then drops the record.
        Assert.Equal(TargetStatus.Removed, SkillApplier.Remove(removal, ctx).Status);
        Assert.False(Directory.Exists(Target(box).Dest));
        Assert.DoesNotContain("skill:~/.claude/skills/alpha", ctx.Next.Targets.Keys);
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.SkillApplierTests"
```

Expected: the build fails with `error CS0103: The name 'SkillApplier' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/SkillApplier.cs`

```csharp
namespace Fleetcfg;

public static class SkillApplier
{
    public static TargetResult Apply(SkillTarget t, ApplyContext c)
    {
        bool exists = Directory.Exists(t.Dest);
        bool managed = exists && SkillDirs.IsManaged(t.Dest);
        if (managed && SkillDirs.SameContent(t.Source, t.Dest))
        {
            c.Own(t.Id, new TargetState { Kind = TargetIds.Skill });
            return new TargetResult(t.Id, TargetStatus.Unchanged);
        }
        string? note = exists && !managed ? c.TakeOver(t.Dest) : null;
        if (!c.DryRun) SkillDirs.Replace(t.Source, t.Dest);
        c.Own(t.Id, new TargetState { Kind = TargetIds.Skill });
        return new TargetResult(t.Id, exists ? TargetStatus.Updated : TargetStatus.Created, note);
    }

    public static TargetResult Remove(Removal r, ApplyContext c)
    {
        if (!Directory.Exists(r.Dest))
        {
            c.Disown(r.Id);
            return new TargetResult(r.Id, TargetStatus.Removed, "already absent");
        }
        if (!SkillDirs.IsManaged(r.Dest))
        {
            c.Disown(r.Id); // not ours any more: someone replaced it with their own folder
            return new TargetResult(r.Id, TargetStatus.Skipped, $"not deleted: no {SkillDirs.Marker} marker in the folder");
        }
        if (!c.DryRun) SkillDirs.DeleteTree(r.Dest); // throws on failure: the record stays and the next run retries
        c.Disown(r.Id);
        return new TargetResult(r.Id, TargetStatus.Removed);
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.SkillApplierTests"
dotnet test
```

Expected: the class run shows `total: 5`, `failed: 0`. The full suite shows `total: 146`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/SkillApplier.cs tests/Fleetcfg.Tests/SkillApplierTests.cs
git commit -m "feat(engine): apply and prune marked skills"
```

---

## Task 15: Engine

Connects plan, apply and state. If one target fails, the others still run. Manifest errors are thrown before anything is written. State is saved unless this is a dry run. Removals run before targets, so a destination that moves from `files` to `merges` is first released and then merged, not deleted after the merge wrote it. The T3 restart-pending note is added when a t3 merge changed the file, including when a removal took managed keys out of it.

**Files**
- create `src/Fleetcfg/Engine.cs`
- test `tests/Fleetcfg.Tests/EngineTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/EngineTests.cs`

```csharp
namespace Fleetcfg.Tests;

public class EngineTests
{
    private static Engine MakeEngine(Sandbox box) =>
        new(box.Host(), new FixedClock(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)), new FakeProbe());

    [Fact]
    public void Apply_writes_targets_saves_state_and_records_commit()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");
        box.RepoFile("a.md", "x");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false, commit: "c0ffee");

        Assert.True(report.Ok);
        Assert.Equal(TargetStatus.Created, report.Results.Single().Status);
        State saved = StateStore.Load(box.Host());
        Assert.Equal("c0ffee", saved.Commit);
        Assert.Contains("file:~/a.md", saved.Targets.Keys);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), saved.AppliedAt);
    }

    [Fact]
    public void Dry_run_saves_no_state_and_writes_no_targets()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");
        box.RepoFile("a.md", "x");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: true);

        Assert.True(report.DryRun);
        Assert.Equal(TargetStatus.Created, report.Results.Single().Status);
        Assert.Empty(Directory.GetFileSystemEntries(box.Home));
    }

    [Fact]
    public void Not_applicable_targets_are_skipped_and_keep_their_ownership_record()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md", "when": { "tools": ["codex"] } } ] }""");
        box.RepoFile("a.md", "x");
        StateStore.Save(box.Host(), new State { Targets = { ["file:~/a.md"] = new TargetState { Kind = "file" } } });
        box.HomeFile("a.md", "x");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal(TargetStatus.Skipped, report.Results.Single().Status);
        Assert.Contains("file:~/a.md", StateStore.Load(box.Host()).Targets.Keys);
        Assert.True(File.Exists(box.HomePath("a.md")));
    }

    [Fact]
    public void Changed_t3_settings_adds_restart_pending()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "t3.json", "validate": "t3-settings" } ] }""");
        box.RepoFile("t3.json", """{ "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x" } } } }""");

        ApplyReport first = MakeEngine(box).Apply(box.Repo, dryRun: false);
        ApplyReport second = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal([Engine.T3RestartPending], first.Pending);
        Assert.Empty(second.Pending);
    }

    [Fact]
    public void A_failing_target_does_not_stop_the_others()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """
            { "agent": {}, "files": [ { "src": "a.md", "dest": "~/blocked" }, { "src": "a.md", "dest": "~/ok.md" } ] }
            """);
        box.RepoFile("a.md", "x");
        Directory.CreateDirectory(box.HomePath("blocked")); // a folder where a file should go

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.False(report.Ok);
        Assert.Equal(TargetStatus.Failed, report.Results[0].Status);
        Assert.Equal(TargetStatus.Created, report.Results[1].Status);
    }

    [Fact]
    public void Invalid_commit_throws_before_anything_is_written()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """
            { "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ],
              "merges": [ { "file": "~/c.json", "fragment": "c.json" } ] }
            """);
        box.RepoFile("a.md", "x");
        box.RepoFile("c.json", """{ "token": "ghp_abcdefghijklmnopqrstuvwxyz0123456789" }""");

        Assert.Throws<CommitInvalidException>(() => MakeEngine(box).Apply(box.Repo, dryRun: false));
        Assert.Empty(Directory.GetFileSystemEntries(box.Home));
    }

    [Fact]
    public void Apply_without_a_commit_keeps_the_previous_commit_and_pending_is_recomputed()
    {
        using var box = new Sandbox();
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {} }""");
        StateStore.Save(box.Host(), new State { Commit = "old", Pending = ["stale note"] });

        MakeEngine(box).Apply(box.Repo, dryRun: false);

        State saved = StateStore.Load(box.Host());
        Assert.Equal("old", saved.Commit);
        Assert.Empty(saved.Pending);
    }

    [Fact]
    public void Switching_a_destination_from_file_to_merge_keeps_the_new_content()
    {
        using var box = new Sandbox();
        box.RepoFile("c.json", """{ "a": 1 }""");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "c.json", "dest": "~/c.json" } ] }""");
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "merges": [ { "file": "~/c.json", "fragment": "c.json" } ] }""");

        ApplyReport report = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.True(report.Ok);
        Assert.Equal(1, JsonMerge.ParseObject(box.ReadHome("c.json"), "t")["a"]!.GetValue<int>());
        Assert.Equal(["merge:~/c.json"], StateStore.Load(box.Host()).Targets.Keys);
    }

    [Fact]
    public void Removing_a_t3_merge_adds_restart_pending_only_when_the_file_changed()
    {
        using var box = new Sandbox();
        box.RepoFile("t3.json", """{ "mcpServers": { "fs": { "transport": { "type": "stdio", "command": "x" } } } }""");
        const string withMerge = """{ "agent": {}, "merges": [ { "file": "~/.t3/userdata/settings.json", "fragment": "t3.json", "validate": "t3-settings" } ] }""";
        box.RepoFile("fleetcfg.jsonc", withMerge);
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {} }""");

        ApplyReport removed = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Equal([Engine.T3RestartPending], removed.Pending);

        // The same removal after the owner already deleted the server by hand changes nothing, so no restart.
        box.RepoFile("fleetcfg.jsonc", withMerge);
        MakeEngine(box).Apply(box.Repo, dryRun: false);
        box.HomeFile(".t3/userdata/settings.json", "{}");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {} }""");

        ApplyReport noop = MakeEngine(box).Apply(box.Repo, dryRun: false);

        Assert.Empty(noop.Pending);
    }

    [Fact]
    public void On_a_windows_host_a_case_only_rename_keeps_one_record()
    {
        using var box = new Sandbox();
        HostContext windows = box.Host("windows");
        var engine = new Engine(windows, new FixedClock(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)), new FakeProbe());
        box.RepoFile("a.md", "x");
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/A.md" } ] }""");
        engine.Apply(box.Repo, dryRun: false);
        box.RepoFile("fleetcfg.jsonc", """{ "agent": {}, "files": [ { "src": "a.md", "dest": "~/a.md" } ] }""");

        ApplyReport report = engine.Apply(box.Repo, dryRun: false);

        Assert.DoesNotContain(report.Results, r => r.Status == TargetStatus.Removed);
        Assert.Equal(["file:~/a.md"], StateStore.Load(windows).Targets.Keys);
    }
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.EngineTests"
```

Expected: the build fails with `error CS0246: The type or namespace name 'Engine' could not be found` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/Engine.cs`

```csharp
namespace Fleetcfg;

public sealed record ApplyReport(
    bool DryRun,
    IReadOnlyList<TargetResult> Results,
    IReadOnlyList<string> Pending,
    IReadOnlyList<string> SecretNames)
{
    /// <summary>False if any target was refused or failed.</summary>
    public bool Ok => Results.All(r => r.Status is not (TargetStatus.Refused or TargetStatus.Failed));
}

/// <summary>
/// The M1 engine: manifest + repo snapshot + home folder in, files out. No network, no lock.
/// The caller (M2 "run") holds ~/.fleetcfg/run.lock around Apply.
/// </summary>
public sealed class Engine(HostContext host, TimeProvider clock, IToolProbe probe)
{
    public const string T3RestartPending = "t3: restart pending";

    public HostContext Host => host;

    /// <summary>Loads and validates the manifest, then plans. Throws ManifestException (incl. SchemaTooNew, CommitInvalid). Writes nothing.</summary>
    public Plan Plan(string repoDir, State previous)
    {
        Manifest m = ManifestLoader.Load(repoDir);
        var tools = new ToolResolver(host, m.Tools, probe);
        return Planner.Build(repoDir, m, host, previous, tools);
    }

    /// <summary>Load state, plan, apply, and save state unless dryRun. commit is recorded in state.json (M2 passes the SHA).</summary>
    public ApplyReport Apply(string repoDir, bool dryRun, string? commit = null)
    {
        State previous = StateStore.Load(host);
        Plan plan = Plan(repoDir, previous);
        return Apply(plan, previous, dryRun, commit);
    }

    public ApplyReport Apply(Plan plan, State previous, bool dryRun, string? commit = null)
    {
        DateTimeOffset now = clock.GetUtcNow();
        // Start from a copy of the previous state so fields owned by M2-M5 survive this run untouched.
        State next = StateStore.ForHost(StateStore.Clone(previous), host);
        next.Commit = commit ?? previous.Commit;
        next.AppliedAt = now;
        var ctx = new ApplyContext(host, new Backups(host, now), next, dryRun);
        var results = new List<TargetResult>();
        var pending = new List<string>();

        // Removals first: when a destination changes kind (file -> merge), the old owner lets go before the new one writes.
        foreach (Removal rm in plan.Removals)
        {
            TargetResult r = Guard(rm.Id, () => rm.Kind switch
            {
                TargetIds.File => FileApplier.Remove(rm, ctx),
                TargetIds.Merge => MergeApplier.Remove(rm, ctx),
                TargetIds.Skill => SkillApplier.Remove(rm, ctx),
                _ => new TargetResult(rm.Id, TargetStatus.Skipped, $"unknown kind {rm.Kind}"),
            });
            results.Add(r);
            if (rm.Recorded.Validate == T3SettingsValidator.Name && r.Message == MergeApplier.KeysRemoved)
                AddPending(pending, T3RestartPending);
        }

        foreach (TargetPlan t in plan.Targets)
        {
            TargetResult r = t.Applies
                ? Guard(t.Id, () => t switch
                {
                    FileTarget f => FileApplier.Apply(f, ctx),
                    MergeTarget mg => MergeApplier.Apply(mg, ctx),
                    SkillTarget s => SkillApplier.Apply(s, ctx),
                    _ => throw new InvalidOperationException($"unknown target type {t.GetType().Name}"),
                })
                : new TargetResult(t.Id, TargetStatus.Skipped, t.NotApplicable);
            results.Add(r);
            if (t is MergeTarget { Validate: T3SettingsValidator.Name }
                && r.Status is TargetStatus.Created or TargetStatus.Updated)
                AddPending(pending, T3RestartPending);
        }


        next.Results = results;
        next.Pending = pending;
        if (!dryRun) StateStore.Save(host, next);
        return new ApplyReport(dryRun, results, pending, plan.SecretNames);
    }

    private static void AddPending(List<string> pending, string note)
    {
        if (!pending.Contains(note)) pending.Add(note);
    }

    /// <summary>An I/O failure on one target (locked file, permissions) never stops the others.</summary>
    private static TargetResult Guard(string id, Func<TargetResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new TargetResult(id, TargetStatus.Failed, e.Message);
        }
    }
}
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.EngineTests"
dotnet test
```

Expected: the class run shows `total: 10`, `failed: 0`. The full suite shows `total: 156`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/Engine.cs tests/Fleetcfg.Tests/EngineTests.cs
git commit -m "feat(engine): orchestrate plan, apply and state save"
```

---

## Task 16: CLI: `apply --from-dir --home --dry-run`

The command table that M2–M5 extend, plus exit codes and the human-readable report. `Program.cs` becomes one line. M0's `--version` moves into `Cli.Run`, so both CI smoke steps keep passing.
- **Exit codes (DECISIONS R3):** codes below 70 mean the binary worked and something else didn't: the config, a target, the host, or later the network or the hub. M2–M5 add theirs in 6–69. Codes of 70 and above mean the binary itself failed. `ExitCodes.IsBinaryFailure` is the one test M2's revert counter uses, and it also counts negative Windows crash statuses.
- **Exceptions:** `Cli.Run` maps an I/O or permission exception outside any one target to `HostIo` (5), and any other exception to `Internal` (70).
- **Run lock:** `apply` takes `~/.fleetcfg/run.lock` (`RunLock`) unless it's a dry run, and exits `Busy` (4) without writing if another run holds it. M2's `run`, `exec` and `install` take the same lock.

**Files**
- create `src/Fleetcfg/Cli.cs`
- create `src/Fleetcfg/RunLock.cs`
- modify `src/Fleetcfg/Program.cs`
- test `tests/Fleetcfg.Tests/CliTests.cs`

**Step 1: write the failing test.**

`tests/Fleetcfg.Tests/CliTests.cs`

```csharp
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
}
```

**Step 2: run it and watch it fail.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.CliTests"
```

Expected: the build fails with `error CS0103: The name 'ExitCodes' does not exist in the current context` because the type doesn't exist yet.

**Step 3: write the minimal implementation.**

`src/Fleetcfg/Cli.cs`

```csharp
namespace Fleetcfg;

/// <summary>
/// Exit codes shared by every command. Below 70: the binary worked and something about the config, the host, the
/// network or the hub didn't. 70 and above: the binary itself failed. M2's revert counter counts only those (R3).
/// M2–M5 add their own codes in 6–69.
/// </summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int TargetErrors = 1;   // some target refused or failed; the others were applied
    public const int Invalid = 2;        // usage error or invalid commit; nothing written
    public const int NeedsUpgrade = 3;   // agent.schema newer than this binary; nothing written
    public const int Busy = 4;           // another fleetcfg run holds ~/.fleetcfg/run.lock; nothing written
    public const int HostIo = 5;         // an I/O or permission error outside any one target (state.json, the lock)
    public const int Internal = 70;      // unhandled exception: a bug in this binary

    /// <summary>
    /// True for a binary failure: 70 or above (incl. Task Scheduler's time-limit result and Linux's 128+signal),
    /// or negative (a Windows crash status such as 0xC0000005 read as a signed int).
    /// </summary>
    public static bool IsBinaryFailure(int code) => code >= Internal || code < 0;
}

/// <summary>Services a command needs. Tests replace all of them; Program uses Default.</summary>
public sealed record CliServices(
    Func<string?, HostContext> DetectHost,
    TimeProvider Clock,
    IToolProbe Probe)
{
    public static CliServices Default { get; } = new(HostContext.Detect, TimeProvider.System, new ProcessToolProbe());
}

public static class Cli
{
    /// <summary>M2-M5 add their commands here ("run", "status", "exec", "selftest", "install", "uninstall").</summary>
    private static readonly Dictionary<string, Func<string[], TextWriter, TextWriter, CliServices, int>> Commands = new()
    {
        ["apply"] = Apply,
    };

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, CliServices? services = null)
    {
        services ??= CliServices.Default;
        if (args is ["--version"])
        {
            stdout.WriteLine(BuildInfo.Version);
            return ExitCodes.Ok;
        }
        if (args.Length == 0 || !Commands.TryGetValue(args[0], out var command))
        {
            stderr.WriteLine(Usage);
            return ExitCodes.Invalid;
        }
        try
        {
            return command(args[1..], stdout, stderr, services);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"fleetcfg: {e.Message}");
            return ExitCodes.HostIo;
        }
        catch (Exception e)
        {
            stderr.WriteLine($"fleetcfg: internal error: {e}");
            return ExitCodes.Internal;
        }
    }

    public const string Usage = """
        usage:
          fleetcfg --version
          fleetcfg apply --from-dir <repo> [--home <dir>] [--dry-run]
        """;

    private static int Apply(string[] args, TextWriter stdout, TextWriter stderr, CliServices services)
    {
        string? fromDir = null;
        string? home = null;
        bool dryRun = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--from-dir" when i + 1 < args.Length:
                    fromDir = args[++i];
                    break;
                case "--home" when i + 1 < args.Length:
                    home = args[++i];
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                default:
                    stderr.WriteLine($"apply: unexpected argument '{args[i]}'");
                    stderr.WriteLine(Usage);
                    return ExitCodes.Invalid;
            }
        }
        if (fromDir is null)
        {
            stderr.WriteLine("apply: --from-dir is required");
            stderr.WriteLine(Usage);
            return ExitCodes.Invalid;
        }

        HostContext host = services.DetectHost(home);
        var engine = new Engine(host, services.Clock, services.Probe);
        using RunLock? held = dryRun ? null : RunLock.TryAcquire(host);
        if (!dryRun && held is null)
        {
            stderr.WriteLine($"apply: another fleetcfg run holds {RunLock.PathFor(host)}; nothing written");
            return ExitCodes.Busy;
        }
        ApplyReport report;
        try
        {
            report = engine.Apply(Path.GetFullPath(fromDir), dryRun);
        }
        catch (SchemaTooNewException e)
        {
            stderr.WriteLine(e.Message);
            return ExitCodes.NeedsUpgrade;
        }
        catch (ManifestException e)
        {
            stderr.WriteLine(e.Message);
            return ExitCodes.Invalid;
        }

        Print(report, host, stdout);
        return report.Ok ? ExitCodes.Ok : ExitCodes.TargetErrors;
    }

    public static void Print(ApplyReport report, HostContext host, TextWriter w)
    {
        w.WriteLine($"fleetcfg apply{(report.DryRun ? " (dry run, nothing written)" : "")}  home={host.Home}  host={host.Hostname}");
        foreach (TargetResult r in report.Results)
            w.WriteLine($"  {r.Status.ToString().ToLowerInvariant(),-9}  {r.Id}{(r.Message is null ? "" : "  " + r.Message)}");
        foreach (string p in report.Pending)
            w.WriteLine($"  pending    {p}");
        var counts = report.Results.GroupBy(r => r.Status).OrderBy(g => g.Key)
            .Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
        w.WriteLine($"{report.Results.Count} targets: {string.Join(", ", counts)}");
    }
}
```

`src/Fleetcfg/RunLock.cs`

```csharp
namespace Fleetcfg;

/// <summary>
/// ~/.fleetcfg/run.lock, held open with FileShare.None while a run mutates the home. Every mutating entry point
/// (apply now; run, exec and install from M2) takes it. The engine itself never locks, so a parent that already
/// holds the lock can call it. The file is never deleted.
/// </summary>
public sealed class RunLock : IDisposable
{
    private readonly FileStream _stream;

    private RunLock(FileStream stream) => _stream = stream;

    public static string PathFor(HostContext host) => Path.Combine(host.StateDir, "run.lock");

    /// <summary>The lock, or null if another fleetcfg process holds it. Other I/O errors propagate.</summary>
    public static RunLock? TryAcquire(HostContext host)
    {
        Directory.CreateDirectory(host.StateDir);
        try
        {
            return new RunLock(new FileStream(PathFor(host), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException) when (File.Exists(PathFor(host)))
        {
            return null;
        }
    }

    public void Dispose() => _stream.Dispose();
}
```

`src/Fleetcfg/Program.cs`: replace M0's version, which handled only `--version`, with:

```csharp
return Fleetcfg.Cli.Run(args, Console.Out, Console.Error);
```

**Step 4: run it and watch it pass.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.CliTests"
dotnet test
```

Expected: the class run shows `total: 22`, `failed: 0`. The full suite shows `total: 178`, `failed: 0`.

**Step 5: commit.**

```
git add src/Fleetcfg/Cli.cs src/Fleetcfg/RunLock.cs src/Fleetcfg/Program.cs tests/Fleetcfg.Tests/CliTests.cs
git commit -m "feat(cli): add apply --from-dir --home --dry-run"
```

---

## Task 17: M1 acceptance test over a fixture repo

This is the design's M1 acceptance, run end to end through `Cli.Run` against a fixture repo and a fake home.
- **Fixture repo:** two files, skills going to `agents` and `claude`, a Claude settings merge and a t3 merge.
- **Fake home:** holds a hand-written `statusLine` value and a T3 server owned by the user. The `statusLine` value is deliberately compact, with odd spacing and a `\u00e4` escape, so the test proves those bytes survive every apply exactly.
- **No-op run:** before the second apply, every file in the fake home gets a sentinel modification time. The test then checks both the bytes and the times, so "rewritten with the same content" counts as a failure. `state.json` is left out, because it's rewritten on every run by design.

**Files**
- test `tests/Fleetcfg.Tests/M1AcceptanceTests.cs`

**Step 1: write the acceptance test.**

`tests/Fleetcfg.Tests/M1AcceptanceTests.cs`

```csharp
namespace Fleetcfg.Tests;

/// <summary>
/// The M1 acceptance test from the design, end to end through the CLI, on a fixture repo and a fake home:
/// a second apply writes nothing; dropping one key and one skill removes only those; a hand-added key stays
/// byte-identical; a bad T3 fragment leaves the file byte-identical.
/// </summary>
public class M1AcceptanceTests : IDisposable
{
    private readonly Sandbox _box = new();
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));

    private const string Manifest = """
        {
          "agent": { "version": "0.1.0", "schema": 1 },
          "hosts": { "testhost": ["command-center"] },
          "files": [
            { "src": "instructions/AGENTS.md", "dest": "~/.codex/AGENTS.md", "when": { "tools": ["codex"] } },
            { "src": "instructions/AGENTS.md", "dest": "~/.claude/rules/fleetcfg-agents.md", "when": { "tools": ["claude"] } }
          ],
          "skills": { "src": "skills", "to": { "agents": "~/.agents/skills", "claude": "~/.claude/skills" } },
          "merges": [
            { "file": "~/.claude/settings.json", "fragment": "fragments/claude-settings.json", "when": { "tools": ["claude"] } },
            { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3-settings.json", "validate": "t3-settings" }
          ]
        }
        """;

    private const string ClaudeFragment = """
        {
          "permissions": { "defaultMode": "acceptEdits", "allow": ["Bash(git status:*)"] },
          "enabledPlugins": { "superpowers@claude-plugins-official": true }
        }
        """;

    private const string T3Fragment = """
        {
          "mcpServers": {
            "github": {
              "enabled": true,
              "transport": {
                "type": "http",
                "url": "https://api.githubcopilot.com/mcp/",
                "headers": [ { "name": "Authorization", "value": "Bearer ${GITHUB_PAT}", "sensitive": false } ]
              }
            }
          }
        }
        """;

    // Written by "the user" before fleetcfg ever ran. Its exact text must survive every apply.
    // Hand-written on purpose in a shape fleetcfg's writer would never produce: compact, odd spacing, an escape.
    private const string HandAddedValue = "{\"type\":\"command\",  \"command\": \"~/bin/st\\u00e4tus.sh\"}";

    public M1AcceptanceTests()
    {
        _box.RepoFile("fleetcfg.jsonc", Manifest);
        _box.RepoFile("instructions/AGENTS.md", "# Shared instructions\n");
        _box.RepoFile("skills/alpha/SKILL.md", "---\nname: alpha\n---\nAlpha.\n");
        _box.RepoFile("skills/beta/SKILL.md", "---\nname: beta\n---\nBeta.\n");
        _box.RepoFile("skills/beta/scripts/run.sh", "echo beta\n");
        _box.RepoFile("skills/SOURCES.md", "vendored skill sources\n");
        _box.RepoFile("fragments/claude-settings.json", ClaudeFragment);
        _box.RepoFile("fragments/t3-settings.json", T3Fragment);

        Directory.CreateDirectory(_box.HomePath(".codex"));
        _box.HomeFile(".claude/settings.json", "{\"statusLine\":" + HandAddedValue + "}\n");
        _box.HomeFile(".t3/userdata/settings.json", """
            {
              "mcpServers": {
                "users-own": { "transport": { "type": "http", "url": "https://example.test/mcp" } }
              }
            }
            """);
    }

    public void Dispose() => _box.Dispose();

    private (int Code, string Out, string Err) Apply()
    {
        var services = new CliServices(_ => _box.Host("linux", "testhost"), _clock, new FakeProbe());
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = Cli.Run(["apply", "--from-dir", _box.Repo, "--home", _box.Home], stdout, stderr, services);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>Path relative to home, to bytes, for every file under home except fleetcfg's own state folder.</summary>
    private Dictionary<string, byte[]> Snapshot() =>
        Directory.EnumerateFiles(_box.Home, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(_box.Home, f).StartsWith(".fleetcfg", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetRelativePath(_box.Home, f).Replace('\\', '/'), File.ReadAllBytes);

    private static void AssertSameTree(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after)
    {
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach ((string rel, byte[] bytes) in before)
            Assert.True(bytes.AsSpan().SequenceEqual(after[rel]), $"{rel} changed");
    }

    private string ClaudeSettings => _box.ReadHome(".claude/settings.json");

    [Fact]
    public void First_apply_converges_the_home()
    {
        var (code, output, err) = Apply();

        Assert.True(code == ExitCodes.Ok, output + err);
        Assert.Equal("# Shared instructions\n", _box.ReadHome(".codex/AGENTS.md"));
        Assert.Equal("# Shared instructions\n", _box.ReadHome(".claude/rules/fleetcfg-agents.md"));
        foreach (string root in new[] { ".agents/skills", ".claude/skills" })
        {
            Assert.True(SkillDirs.IsManaged(_box.HomePath($"{root}/alpha")));
            Assert.Equal("echo beta\n", _box.ReadHome($"{root}/beta/scripts/run.sh"));
        }
        Assert.Contains(HandAddedValue, ClaudeSettings); // byte for byte
        Assert.Contains("\"defaultMode\": \"acceptEdits\"", ClaudeSettings);
        string t3 = _box.ReadHome(".t3/userdata/settings.json");
        Assert.Contains("users-own", t3);
        Assert.Contains("Bearer ${GITHUB_PAT}", t3);
        Assert.Contains("pending    t3: restart pending", output);
        // first takeover of the two pre-existing settings files was backed up
        Assert.Equal(2, Directory.EnumerateFiles(_box.HomePath(".fleetcfg/backups"), "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void Second_apply_writes_nothing()
    {
        Apply();
        var before = Snapshot();
        _clock.Now = _clock.Now.AddMinutes(5);
        // Sentinel times tell "not written" apart from "rewritten with the same bytes".
        // (state.json under ~/.fleetcfg is rewritten on every run by design, so it is left out.)
        var sentinel = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (string rel in before.Keys) File.SetLastWriteTimeUtc(_box.HomePath(rel), sentinel);

        var (code, output, _) = Apply();

        Assert.Equal(ExitCodes.Ok, code);
        AssertSameTree(before, Snapshot());
        Assert.All(before.Keys, rel => Assert.Equal(sentinel, File.GetLastWriteTimeUtc(_box.HomePath(rel))));
        Assert.DoesNotContain("created", output);
        Assert.DoesNotContain("updated", output);
        Assert.Contains("8 targets: 8 unchanged", output);
    }

    [Fact]
    public void Dropping_one_key_and_one_skill_removes_only_those()
    {
        Apply();
        _box.RepoFile("fragments/claude-settings.json", """
            {
              "permissions": { "allow": ["Bash(git status:*)"] },
              "enabledPlugins": { "superpowers@claude-plugins-official": true }
            }
            """);
        SkillDirs.DeleteTree(Path.Combine(_box.Repo, "skills", "beta"));
        var before = Snapshot();

        var (code, output, _) = Apply();

        Assert.Equal(ExitCodes.Ok, code);
        Assert.DoesNotContain("defaultMode", ClaudeSettings);
        Assert.Contains("Bash(git status:*)", ClaudeSettings);
        Assert.Contains(HandAddedValue, ClaudeSettings); // byte for byte
        Assert.False(Directory.Exists(_box.HomePath(".agents/skills/beta")));
        Assert.False(Directory.Exists(_box.HomePath(".claude/skills/beta")));
        Assert.True(Directory.Exists(_box.HomePath(".claude/skills/alpha")));
        Assert.Contains("removed    skill:~/.claude/skills/beta", output);

        // everything except the Claude settings file and the beta folders is byte-identical
        var after = Snapshot();
        foreach ((string rel, byte[] bytes) in before)
        {
            if (rel == ".claude/settings.json" || rel.Contains("/beta/")) continue;
            Assert.True(bytes.AsSpan().SequenceEqual(after[rel]), $"{rel} changed");
        }
    }

    [Fact]
    public void Bad_t3_fragment_leaves_the_t3_file_byte_identical_and_still_applies_the_rest()
    {
        Apply();
        byte[] t3Before = _box.ReadHomeBytes(".t3/userdata/settings.json");
        _box.RepoFile("fragments/t3-settings.json", T3Fragment.Replace("\"sensitive\": false", "\"sensitive\": true"));
        _box.RepoFile("instructions/AGENTS.md", "# Shared instructions v2\n");

        var (code, output, _) = Apply();

        Assert.Equal(ExitCodes.TargetErrors, code);
        Assert.Contains("refused    merge:~/.t3/userdata/settings.json", output);
        Assert.True(t3Before.AsSpan().SequenceEqual(_box.ReadHomeBytes(".t3/userdata/settings.json")));
        Assert.Equal("# Shared instructions v2\n", _box.ReadHome(".codex/AGENTS.md"));
    }
}
```

**Step 2: run it.**

```
dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.M1AcceptanceTests"
```

Expected: `total: 4`, `failed: 0`. **This task adds no production code**, because Tasks 1–16 already implement the behaviour. This test proves that the parts work together. To confirm it can fail, comment out the two-line prune `foreach` (`foreach (string old in recorded?.Leaves ?? [])`) in `MergeApplier.Apply`. `Dropping_one_key_and_one_skill_removes_only_those` then fails, which was verified. Revert that change before you continue.

**Step 3: run the full suite.**

```
dotnet test
```

Expected: `total: 182`, `failed: 0`. On Windows with neither Developer Mode nor admin rights, `SkillDirsTests.Links_are_neither_copied_nor_followed_when_deleting` reports as skipped, because it can't create a symbolic link. On Linux, `SkillApplierTests.A_failed_delete_keeps_the_ownership_record` is skipped, because it needs Windows file locking.

**Step 4: commit.**

```
git add tests/Fleetcfg.Tests/M1AcceptanceTests.cs
git commit -m "test: add M1 acceptance test over a fixture repo"
```

---

## Task 18: AOT smoke fixture in CI

Unit tests run on the JIT. The design requires CI to build both AOT binaries. This task makes CI also *run* them against a fixture that exercises every JSON path: the manifest with comments and trailing commas, the fragments, the t3 validator and `state.json`. A missing source-generation registration would then fail in CI instead of on a host.

**Files**
- create `tests/fixtures/smoke-repo/fleetcfg.jsonc`, `tests/fixtures/smoke-repo/instructions/AGENTS.md`, `tests/fixtures/smoke-repo/skills/hello/SKILL.md`, `tests/fixtures/smoke-repo/fragments/claude-settings.json` and `tests/fixtures/smoke-repo/fragments/t3-settings.json`
- modify `.github/workflows/ci.yml` (from M0 Task 2): add one step to each of the two AOT jobs, `aot-win-x64` and `aot-linux-x64`

**Step 1: create the fixture.**

`tests/fixtures/smoke-repo/fleetcfg.jsonc`

```jsonc
{
  // CI smoke fixture: exercised by the published AOT binary, so every JSON path runs without reflection.
  "agent": { "version": "0.1.0", "schema": 1 },
  "files": [
    { "src": "instructions/AGENTS.md", "dest": "~/.claude/rules/fleetcfg-agents.md" },
  ],
  "skills": { "src": "skills", "to": { "claude": "~/.claude/skills" } },
  "merges": [
    { "file": "~/.claude/settings.json", "fragment": "fragments/claude-settings.json" },
    { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3-settings.json", "validate": "t3-settings" },
  ],
}
```

`tests/fixtures/smoke-repo/instructions/AGENTS.md`

```markdown
# Smoke instructions
```

`tests/fixtures/smoke-repo/skills/hello/SKILL.md`

```markdown
---
name: hello
description: smoke-test skill
---
Say hello.
```

`tests/fixtures/smoke-repo/fragments/claude-settings.json`

```json
{ "permissions": { "defaultMode": "acceptEdits" } }
```

`tests/fixtures/smoke-repo/fragments/t3-settings.json`

```json
{
  "mcpServers": {
    "smoke": {
      "enabled": true,
      "transport": {
        "type": "stdio",
        "command": "npx",
        "args": ["-y", "smoke-server"],
        "env": [ { "name": "SMOKE_TOKEN", "value": "${SMOKE_TOKEN}", "sensitive": false } ]
      }
    }
  }
}
```

**Step 2: run it locally against an AOT build** (PowerShell on navistudio; `out/` is in M0's `.gitignore`):

```powershell
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
dotnet publish src/Fleetcfg -c Release -r win-x64 -o out
./out/fleetcfg.exe --version
$h = Join-Path $env:TEMP "fleetcfg-smoke-$(Get-Random)"
./out/fleetcfg.exe apply --from-dir tests/fixtures/smoke-repo --home $h
./out/fleetcfg.exe apply --from-dir tests/fixtures/smoke-repo --home $h
```

Expected:
- `--version` prints `0.0.0-dev`.
- The first apply prints `4 targets: 4 created` and a `pending    t3: restart pending` line.
- The second apply prints `4 targets: 4 unchanged`.
- The publish shows no `IL2026` or `IL3050` warnings. These would fail the build, because warnings are errors.

**Step 3: add the check to CI.** M0's `ci.yml` has no matrix. It has two AOT jobs, and both publish to `out`. In each job, add the step below directly after the existing `Smoke test the native binary` step. `RUNNER_TEMP` exists on both runners, including inside the `debian:12` container. Git Bash, which `shell: bash` uses on the Windows runner, takes a Windows path as is.

In `aot-win-x64`:

```yaml
      - name: Apply the smoke fixture twice
        shell: bash
        run: |
          home="$RUNNER_TEMP/smoke-home"
          ./out/fleetcfg.exe apply --from-dir tests/fixtures/smoke-repo --home "$home"
          ./out/fleetcfg.exe apply --from-dir tests/fixtures/smoke-repo --home "$home" | tee second.txt
          grep -q "4 targets: 4 unchanged" second.txt
```

In `aot-linux-x64`:

```yaml
      - name: Apply the smoke fixture twice
        shell: bash
        run: |
          home="$RUNNER_TEMP/smoke-home"
          ./out/fleetcfg apply --from-dir tests/fixtures/smoke-repo --home "$home"
          ./out/fleetcfg apply --from-dir tests/fixtures/smoke-repo --home "$home" | tee second.txt
          grep -q "4 targets: 4 unchanged" second.txt
```

Expected: after the push, the `ci` run is green. Both AOT jobs show the new step passing, and M0's existing `--version` smoke step still passes.

**Step 4: commit.**

```
git add tests/fixtures/smoke-repo .github/workflows/ci.yml
git commit -m "ci: run the AOT binaries against the smoke fixture"
```

---

## Done when

- **Unit and acceptance tests:** `dotnet test` passes with `failed: 0` on Windows and on Linux. M0's CI `test` job already runs on both `ubuntu-latest` and `windows-latest` (DECISIONS R4). Every class from Tasks 1–17 has to run, including the four `M1AcceptanceTests`:
  - `First_apply_converges_the_home`
  - `Second_apply_writes_nothing`
  - `Dropping_one_key_and_one_skill_removes_only_those`
  - `Bad_t3_fragment_leaves_the_t3_file_byte_identical_and_still_applies_the_rest`
- **Observed count:** when this plan was written, the run showed `total: 182`. On Windows, none were skipped. On Linux, 1 was skipped: the locked-file test, which needs Windows. A higher total from tests added later is fine. A class or acceptance test that's missing or skipped on its own platform is not.
- **CI:** in `ci`, the `test` job and both AOT jobs (`aot-win-x64` and `aot-linux-x64`) are green, including the Task 18 smoke step.
- **Manual gate:** running `fleetcfg apply --from-dir <real config repo> --home <copy of a real home> --dry-run` on the owner's machine prints a plan the owner agrees with. This is the manual gate before M2 runs it for real.

---

## Design issues

### Settled by `DECISIONS.md` and how M1 follows them

| # | Ruling | In this plan |
|---|---|---|
| O1 | When a `when` turns false: files and merges stay, skills are pruned | Unchanged: Planner, Task 11. |
| O2, R1 | Literal `env`/`headers` values are allowed if they pass the secret-like scan. `oauth.clientSecret` stays reference-only. | `T3SettingsValidator` (Task 6), using `SecretScan.LooksLikeSecret` (Task 5). |
| O3 | The manifest's `hub` is authoritative | `ManifestLoader.Load` rejects a `hub` that isn't an absolute http(s) URL (Task 7). `FCFG_HUB` is applied by M2/M4, not by the engine. |
| O4, O6 | No `paths` check; no backup retention | Nothing to build. |
| O5 | Restart-pending persistence | M4. The engine reports `t3: restart pending` only for the run that changed a t3 file, and a removal that took managed keys out now counts as a change (Task 15). |
| O7 | camelCase enum strings, set now | `CamelCaseEnumConverter<T>` on `TargetStatus` (Task 3). The `state.json` test asserts `"status": "created"`. |
| O8 | `IsPresent` and `Resolve` differ on purpose | `IsPresent` follows the design text (see issue 1). |
| O9, O10, O12 | Accepted | O9 is enforced more strictly: a `mcpServers` that isn't an object is a commit error, and an empty one declares nothing (Task 4). |
| O11 | M0 sets the test runner | `plan-m0.md` Task 1 does. Task 0 here only checks it. |
| R3 | Only binary failures (exit ≥ 70) count toward a revert | M1's exit-code table (Task 16): 0–5 are defined, M2–M5 add theirs in 6–69, `Internal` is 70, and `ExitCodes.IsBinaryFailure` is the one test M2 uses. |
| R6 | Check astra's review against the current file | See **Review disposition** below. |
| R7 | Every child process has its own timeout and is killed with `entireProcessTree: true` | M1 starts one child: `ProcessToolProbe`'s `--version` call (Task 8). It has a 10-second limit and is killed with its whole tree. It also stops waiting if a grandchild keeps the output pipes open after the tool exits, which would otherwise hang the run. |

### Still open

1. **`IsPresent` is narrower than in round 3, to match the design text.**
   - *M1 does:* for `when.tools`, a tool counts as present when its CLI is on PATH or `~/.<tool>` exists. It no longer resolves `candidates`, so `when` never runs a tool.
   - *Consequence:* a tool that can only be found through a candidate path, such as T3's bundled `~/.t3/tools/codex/*/bin/codex.exe` with no `~/.codex`, doesn't count as present.
   - *Fix if that ever matters:* put the tool's folder on PATH, or name the folder in `when.hosts`. The design should keep its current wording.
2. **What "byte-identical" covers.** The design's acceptance says "a hand-added key stays byte-identical". M1 guarantees this for a *top-level* member that fleetcfg doesn't manage: `statusLine`, for example, keeps its exact bytes through every update and prune.
   - *Limit:* a member that contains a managed leaf, such as `permissions` when the fragment sets `permissions.defaultMode`, is written in canonical form. A key the user added *inside* that member keeps its value but loses its formatting the first time fleetcfg changes the member.
   - *Why stop there:* keeping bytes at every depth means a hand-written JSON editor. Member-level preservation covers how people actually edit these files.
   - *Fix:* the design's M1 acceptance should read "a hand-added top-level key stays byte-identical; hand-added keys inside a managed object keep their values".
3. **Secret-scanning push protection (O10) and the test fixtures.** Three test files contain fake token-shaped strings such as `ghp_abcdefghijklmnopqrstuvwxyz0123456789`, because that's how the secret scan is tested.
   - *Risk:* GitHub's push protection matches high-confidence patterns, and classic `ghp_` tokens carry a checksum, so these fakes are unlikely to be flagged.
   - *If a push is blocked anyway:* build the strings in the test from two halves (`"gh" + "p_" + …`) instead of allowing the secret in the GitHub UI.
4. **F5 (the desktop-mode env fallback) doesn't touch the engine.** Setting user environment variables belongs with `service.env` writing in M4. The engine's only output for it is `Plan.SecretNames`, which M4 already consumes.

---

## Review disposition

These are astra's findings from `review-astra-on-m1.md`, numbered in the order they appear there (B = blocking, N = nit). Per DECISIONS R6, each was checked against this plan as it stood after round 4. Every regression test named here is in the task's test file and is counted in the totals above.

| # | Finding | Disposition | Reason / regression test |
|---|---|---|---|
| B1 | A managed update re-serializes the whole settings file; the test seed was already canonical and CRLF-normalized | **Fixed** (with the contract stated) | Top-level members the merge didn't touch are written from their original bytes (Task 4's `Serialize` overload, used by Task 13). Task 17 now seeds a compact value with odd spacing and a `\u00e4` escape, and compares raw text with no CRLF normalization after the first apply and after a prune. Members that hold managed leaves stay canonical: see design issue 2. Tests: `JsonMergeTests.Untouched_top_level_members_keep_their_original_bytes`, `MergeApplierTests.Hand_written_members_keep_their_bytes_through_update_and_prune`. |
| B2 | An empty `mcpServers` became one owned leaf for the whole server map | **Fixed** | An empty object declares nothing (Task 4), so `{}` drops the managed servers and keeps the user's. Test: `MergeApplierTests.Empty_server_map_prunes_only_the_managed_servers`. |
| B3 | A `mcpServers` that is an array or scalar validated as zero servers | **Fixed** | `JsonMerge.Leaves` rejects it, and the planner reports it as a commit error (Task 11). The run then exits 2 before any write, so the live bytes and the ownership records are unchanged. Tests: a `JsonMergeTests` theory and a `PlannerTests` row (`must be an object`). |
| B4 | A file→merge switch at one path deleted the new file; the same path in two kinds wasn't a duplicate | **Fixed** | The engine runs removals before targets (Task 15). The planner rejects a second entry for the same destination whatever its kind (Task 11, `already a target`). Tests: `EngineTests.Switching_a_destination_from_file_to_merge_keeps_the_new_content`, plus a `PlannerTests` row. |
| B5 | Skill removal dropped the record before the delete, so a failed delete was never retried | **Fixed** | The record is dropped only after the folder is gone (Task 14). The regression test also showed that a partial delete could remove the `.fleetcfg` marker, so the retry skipped the folder as unmanaged. `DeleteTree` now deletes the marker last (Task 10). Test: `SkillApplierTests.A_failed_delete_keeps_the_ownership_record` holds a file open (Windows), checks that the record survives, releases the file, and checks that the retry removes the folder. |
| B6 | The planner ignored case on both OSes while `state.json` keys were exact | **Fixed** | `HostContext.PathComparer` (case-insensitive on Windows only) is used by the planner, by `StateStore.Load` and by `ApplyContext.Own` (Tasks 1, 3, 11, 12). Tests: `PlannerTests.Case_only_rename_is_a_removal_on_linux_and_the_same_target_on_windows`, `EngineTests.On_a_windows_host_a_case_only_rename_keeps_one_record`. |
| B7 | A manual `apply` bypassed M2's `run.lock` | **Fixed** | `RunLock` is now in M1 (Task 16). `apply` takes it unless it's a dry run, and exits `Busy` (4) with nothing written. The engine stays lock-free, so a parent that holds the lock can call it. M2's `run`, `exec` and `install` take the same lock (Contract notes). Test: `CliTests.Apply_exits_4_and_writes_nothing_while_another_run_holds_the_lock`. It runs in one process: `FileShare.None` also conflicts between two handles in the same process, on Windows and Linux alike. |
| B8 | Removing a whole t3 merge didn't set the restart-pending note | **Fixed** | A merge record keeps its `validate` name (Task 3). A removal reports `managed keys removed` only when it changed the file (Task 13), and the engine adds `t3: restart pending` in that case (Task 15). Test: `EngineTests.Removing_a_t3_merge_adds_restart_pending_only_when_the_file_changed` checks both the changed case and the already-removed-by-hand case. |
| B9 | Path checks were lexical; links could lead a copy or a delete outside the tree | **Fixed** | A segment may not contain `:`. `Expand` and `RepoPath.Resolve` check the final full path against their root (Task 1). `SkillDirs` never copies or follows a link, and `DeleteTree` removes a link itself without touching its target or that target's attributes (Task 10). Tests: `PathsTests` rows `~/C:/Windows/x` and `a/C:/x`, and `SkillDirsTests.Links_are_neither_copied_nor_followed_when_deleting`, which uses a real symbolic link to a sibling folder. |
| B10 | JSON `null` reached the code as a null collection or item and caused a `NullReferenceException` | **Fixed** | Both source-generated contexts set `RespectNullableAnnotations`, `ManifestLoader` checks list elements and `when` lists explicitly (Task 7), and `StateStore.Load` drops null entries (Task 3). Tests: three `ManifestLoaderTests` rows (`files: null`, `files: [null]`, `hosts: [null]`), and `CliTests.Null_entries_in_the_manifest_exit_2`. |
| B11 | Task 16's dispatch table dropped M0's `--version` | **Already fixed** (round 4) | `Cli.Run` answers `--version` with `BuildInfo.Version` before dispatch. Test: `CliTests.Version_flag_prints_the_build_version`. Both AOT binaries print `0.0.0-dev` (Task 18, Step 2). |
| N1 | `Second_apply_writes_nothing` can't tell a no-op from a rewrite with the same bytes | **Fixed** | Before the second apply, the test sets a sentinel modification time on every file in the home, then checks both the bytes and the times. `state.json` is left out on purpose, with a comment, because it's rewritten on every run. |
| N2 | The fixed test count in "Done when" goes stale | **Fixed** | "Done when" now names the required suites and the four acceptance tests. The count is reported as observed evidence, including the platform-specific skips. |
| R7 | Child-process timeouts (ruling added during round 5) | **Applied** | Task 8's probe already killed the whole tree on timeout. It now also bounds the wait for output, so a grandchild holding the pipes can't hang it. |
| R3 | Exit-code table (coordinator's ruling, not one of astra's findings) | **Applied** | `ExitCodes` (Task 16) defines `Busy` 4 and `HostIo` 5 below 70, `Internal` 70, and `IsBinaryFailure` (≥ 70 or negative). `Cli.Run` maps an unexpected I/O exception to 5 and any other exception to 70. Tests: `CliTests.Exceptions_outside_a_target_map_to_host_io_or_internal`, `CliTests.Only_70_and_above_or_a_crash_status_is_a_binary_failure`. |
