# Implementation plan · M2–M5

All paths below resolve under `S:\source\fleetcfg\`. Execute test and git commands from that root. M0 supplies the .NET 10 solution, nullable/warnings-as-errors build, xUnit runner and two AOT CI jobs. For each numbered task, add each red test, run the listed filter, make its smallest implementation change, rerun the filter, then run the full project before committing the named files. Keep each case or implementation bullet a separate short edit. Network unit tests use a canned `HttpMessageHandler`; use temporary homes, real fixture bytes and injected `TimeProvider`. Real scheduler, Fleet and public release checks are acceptance tests, outside the unit suite.

## M1 integration

In namespace `Fleetcfg` register verbs in `Cli.Commands` (`src/Fleetcfg/Cli.cs`); `Program.cs` keeps its single call to `Cli.Run`. Use `CliServices` to inject the host, clock and tool probe. Use `BuildInfo.Version` for CLI, update and status reporting.

| Stage | M1 call and responsibility |
|---|---|
| Bootstrap | `ManifestLoader.ReadAgent(repoDir)` returns `AgentSection.Version` and `Schema`. Compare schema with `ManifestLoader.SupportedSchema`. Full parsing is `ManifestLoader.Load(repoDir)`. Both receive a directory. |
| Plan | Construct `new Engine(host, clock, probe)` with `HostContext.Detect(homeOverride)` or an injected host. Under the run lock, load `previous = StateStore.Load(host)` and build `plan = engine.Plan(repoDir, previous)`. Selftest stops here. |
| Sync and apply | Send `plan.SecretNames`; benign env/header literals are never requested. Apply once with `engine.Apply(plan, previous, dryRun: false, commit: sha)`. Inspect `ApplyReport.Ok`, `Results`, `Pending`. For a refused target the engine may have committed other targets. Advance last-good only on success. |
| State | Add nullable/defaulted properties to `State` in `src/Fleetcfg/State.cs`; its internal `StateJsonContext` also lives there. After apply, reload the ledger before adding outer-cycle metadata with `StateStore.Save(host, state)`. `State.Commit` records the engine attempt; use a separate last-good SHA for the applied status and cache. |
| Ensure | Iterate `plan.Manifest.Ensures`, use `new WhenEvaluator(host, plan.Roles, plan.Tools).WhyNot(e.When)` and `plan.Tools.Resolve(e.Tool)`. A `ToolResolution` with null `Path` reports `SkipReason`. Use applicable `MergeTarget.Fragment` for generated registrations. |
| Errors | Map `SchemaTooNewException` to `ExitCodes.NeedsUpgrade` if update cannot resolve it, invalid manifests to `ExitCodes.Invalid`, and per-target errors to `ExitCodes.TargetErrors`. M1’s R3 exit-code table reserves ≥70 for binary failures. Normalize unexpected termination to this range before classifying it; never forward arbitrary tool or workload exit codes as agent failures. |

M2–M5 share M1’s local apply entry point. Its ownership ledger is separate from the compact sync DTO. Every task’s first red is a compile error such as CS0246/CS0103 when a type/member does not exist, or a missing test fixture for script/bundle tasks unless the step names an existing behavior that fails. Once compilation succeeds, verify the named behavioral assertion fails before implementing the change.

## M2 · Fetch, install and run

### 2.1 · Materialize one immutable Forgejo snapshot

**Files** · Create `src/Fleetcfg/SnapshotCache.cs`; test `tests/Fleetcfg.Tests/SnapshotCacheTests.cs`.

1. Red tests: `HeadThenArchive` checks both anonymous URIs and unwraps Forgejo's enclosing directory; `SameShaSkipsArchive` counts HTTP requests; `CorruptOrUnsafeTarKeepsPrevious` covers truncated gzip, traversal, rooted path, link targets and duplicate members; `ColdAndWarmOutage` checks cold failure and warm stale fallback. Generate the archive in memory with `TarWriter` and serve it with the stub handler.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~SnapshotCacheTests`; expect missing cache or an extra download.
3. Implement `FetchAsync(HttpClient http, Uri repository, string cacheRoot, string? lastGoodSha, CancellationToken ct)` returning SHA, path and stale status. Default repo `https://git.int.graf3x.com/grafex/agent-config`; `FCFG_REPO` replaces the entire base. From its scheme, authority and trimmed owner/repo path build `{origin}/api/v1/repos{path}/branches/main` and `{origin}{path}/archive/<sha>.tar.gz`. Read `commit.id` with `JsonDocument` and validate a full hex SHA. Test an override with a different authority, port, owner **and** repo. **DEPENDS ON S3**: use the actual anonymous archive route and fix visibility, routing or CA before release if S3 fails.
   - Stream through `GZipStream` then `TarReader` into a fresh sibling staging dir. Skip tar metadata entries such as Forgejo’s GlobalExtendedAttributes before identifying the wrapper; cover that PAX header in HeadThenArchive. Strip exactly one common wrapper. Accept directories and regular files only. Reject absolute, drive-qualified, backslash or `..` paths and different wrappers; confirm canonical destination is under staging, and create with `FileMode.CreateNew`. Require root manifest. Close handles then `Directory.Move` into `repo/<sha>`. On failure discard only this staging dir.
   - A cached SHA still yields a path for a full apply. Advance last-good only after successful application; keep current and last-good and prune only verified SHA-named directories. HTTP/archive errors fall back to the prior snapshot and report stale. A cold failure makes no target writes.
4. Repeat step 2. Expect all rows green with identical old cache bytes after interruption.
5. `git add -- src/Fleetcfg/SnapshotCache.cs tests/Fleetcfg.Tests/SnapshotCacheTests.cs` then `git commit -m "feat: fetch anonymous config snapshots by revision"`.

### 2.1a · Build the real process fixture before the first cross-process test

**Files** · Create `tests/Fleetcfg.TestHelper/Fleetcfg.TestHelper.csproj`, `tests/Fleetcfg.TestHelper/Program.cs` and `tests/Fleetcfg.Tests/TestHelperTests.cs`. Modify `fleetcfg.slnx` and `tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj`.

1. Write `HelperRunsAfterCopyAndRename`. Copy the helper alone into a temporary path containing spaces, rename it as the installed agent, pass arguments including an empty string and a literal quote, and compare the recorded JSON array. Check a chosen exit code reaches the parent. On Windows this exercises a real PE.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~TestHelperTests`. Expect a missing helper at the asserted path.
3. Create a net10.0 console app and add it to the solution. Give the tests a `ProjectReference` with `ReferenceOutputAssembly="false"`. Before tests run, publish the helper as a **single-file, framework-dependent** app for the SDK host RID and copy the executable into `$(TargetDir)testhelper/`. Make this a test-project build target (skip design-time builds), e.g. `dotnet publish tests/Fleetcfg.TestHelper -c <configuration> -r <sdk-host-rid> --self-contained false -p:PublishSingleFile=true -o <test-output>/testhelper` from the repo root. Resolve from `AppContext.BaseDirectory`, append `.exe` on Windows; test execution itself never restores packages or calls the network.
   - Implement `argv <file> [args...]` (write exact remaining args via JSON), `hold-lock <path>` (open exclusively, emit/flush READY, wait for stdin EOF), `spawn-child <pidfile>` (start this executable in sleeper mode, publish both PIDs, then wait), `sleep`, `exit <n>` and `env <name>` (test-only expected value or absence, return success/failure without printing it). Use a unique temp home per test and kill fixture-owned survivors in teardown.
   - For installer tests, `install` and `run` append their argument arrays to the file named by the harness in `FCFG_TEST_CALLS`. For trial tests accept `run --trial --from-dir <path>`, record argv and use a harness setting to exit with a chosen code, throw, or sleep. These switches exist only in the helper project.
4. Repeat step 2 on Windows and Linux. Run the renamed helper with only its own single-file executable in the temp install directory.
5. `git add fleetcfg.slnx tests/Fleetcfg.TestHelper tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj tests/Fleetcfg.Tests/TestHelperTests.cs` then `git commit -m "test: build a cross-platform process fixture"`.

### 2.2 · Serialize runs and report applied state

**Files** · Create `src/Fleetcfg/RunCycle.cs`, `src/Fleetcfg/RunLock.cs`; modify `src/Fleetcfg/Cli.cs` and `src/Fleetcfg/State.cs`; test `tests/Fleetcfg.Tests/RunCycleTests.cs` with `tests/Fleetcfg.TestHelper/Program.cs`. Verify or correct the inherited R4 test matrix in `.github/workflows/ci.yml`.

1. Write `UnchangedShaRepairsDrift`, `HeldLockDoesNoIo`, `OfflineRepairReportsStale`, `FailedNewShaPreservesGood` and `StatusNeverCallsNetwork` against temp roots and fake HTTP. For actual contention wait for `hold-lock` to report READY, invoke scheduled run and manual mutating apply, assert zero writes until release. Both paths use the same lock. Under R4 the M0 `test` job runs the suite independently on `ubuntu-latest` and `windows-latest`; retain that matrix in subsequent milestones. Use explicit xUnit platform skips (e.g. `Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows ACL")`). If the inherited workflow still has a single OS, update that same test job to matrix.os = [ubuntu-latest, windows-latest] and runs-on: matrix.os. Check CI test reports for an actual executed pass on the matching OS for Windows SID/task, ACL, running-exe rename, PowerShell install and user-env cases, plus Linux modes, shell install and exec on Ubuntu. A skipped counterpart on the other runner is expected.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~RunCycleTests`; expect unknown `run` or a second apply skipped.
3. Hold `~/.fleetcfg/run.lock` via `FileStream` with `FileShare.None` for scheduled runs and mutating `apply`, release by disposing. Keep the file at a stable path; never delete an in-use lock. Only contention is a successful scheduled skip; report permission and disk errors. An overlapping manual apply fails clearly before writing. `exec` waits boundedly or fails before launching.
   - Fetch, read bootstrap, check schema, then call M1. Preserve per-target errors and distinguish attempted SHA from fully applied SHA. Same-SHA runs repair drift. `status` prints local state or “never applied” without a fetch. Add one rollover at 1 MiB in `log.txt`. No settings contents, tool stdout or secret values in logs.
4. Repeat step 2 and `dotnet test --project tests/Fleetcfg.Tests` to verify M1 ownership and pruning.
5. `git add -- src/Fleetcfg/RunCycle.cs src/Fleetcfg/RunLock.cs src/Fleetcfg/Cli.cs src/Fleetcfg/State.cs tests/Fleetcfg.Tests/RunCycleTests.cs .github/workflows/ci.yml` then `git commit -m "feat: reconcile every scheduled run and report local state"`.

### 2.3 · Register one bounded user job

**Files** · Create `install/fleetcfg-task.xml`, `install/fleetcfg.service`, `install/fleetcfg.timer`, `src/Fleetcfg/Schedule.cs`, `src/Fleetcfg/app.manifest` (S2 branch); modify `src/Fleetcfg/Cli.cs` and `src/Fleetcfg/Fleetcfg.csproj` (embed templates; enable generated interop if selected), `tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj` (copy the XML fixture); test `tests/Fleetcfg.Tests/ScheduleTests.cs`.

1. Write `TaskUsesCurrentSidAndEscapedExe`, `TriggersAndLimitAreExplicit`, `RegistrarUsesStableTaskNameAndForceFlag`, `AbsentUninstallSucceeds` and `UserTimerUsesLinger`. Parse rendered XML for a home with spaces and ampersand. Capture argv with a fake registrar.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~ScheduleTests`; expect missing registrar/templates.
3. Render the following via `XDocument` element values. Substitute current user SID, absolute exe path and local start timestamp one minute ahead. Write the temporary XML as UTF-16 with matching declaration, as registered by S2. Register `schtasks /Create /TN fleetcfg /XML <tempfile> /F` without elevation; uninstall via `/Delete /TN fleetcfg /F`. Tolerate a confirmed absent task on uninstall.

```xml
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Triggers>
    <LogonTrigger><UserId>SID</UserId></LogonTrigger>
    <TimeTrigger><Repetition><Interval>PT5M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition><StartBoundary>START</StartBoundary></TimeTrigger>
  </Triggers>
  <Principals><Principal id="User"><UserId>SID</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT15M</ExecutionTimeLimit>
  </Settings>
  <Actions Context="User"><Exec><Command>EXE</Command><Arguments>run</Arguments></Exec></Actions>
</Task>
```

   - **DEPENDS ON S2**: use detached-console manifest if invisible on all three hosts. Otherwise publish the same project again with `-p:OutputType=WinExe -p:AssemblyName=fleetcfgw` and register `fleetcfgw.exe run`. Ship the S2-tested twin and console executable together under one release pin, with both hashes; 2.4 installs/repairs both, 3.2 stages, trials and restores the pair together. Verify both outputs report the same version. If the measured time limit needs a kill-on-close Windows Job Object, set `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in `src/Fleetcfg/Fleetcfg.csproj` **in this task before the first LibraryImport** and exercise the native path on Windows; otherwise `5.3` enables it when first needed.
   - Write units to `~/.config/systemd/user`. Run `systemctl --user daemon-reload` and `systemctl --user enable --now fleetcfg.timer`. Try `loginctl enable-linger <user>`; if denied, report the exact `sudo loginctl enable-linger <user>` prerequisite. Uninstall disables/stops only these two units, removes files, reloads the user manager. Linger belongs to the user.

```ini
# fleetcfg.service
[Unit]
Description=Apply fleet configuration
[Service]
Type=oneshot
ExecStart="%h/.fleetcfg/bin/fleetcfg" run
TimeoutStartSec=15min
TimeoutStopSec=10s
KillMode=control-group
```

```ini
# fleetcfg.timer
[Unit]
Description=Apply fleet configuration every five minutes
[Timer]
OnBootSec=1min
OnUnitActiveSec=5min
AccuracySec=1s
[Install]
WantedBy=timers.target
```

4. Repeat step 2. In disposable user profiles, install twice, export `schtasks /Query /TN fleetcfg /XML` and `systemctl --user cat fleetcfg.timer fleetcfg.service`; check settings against the fixture.
5. `git add -- install src/Fleetcfg tests/Fleetcfg.Tests/ScheduleTests.cs tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj` then `git commit -m "feat: schedule one bounded sync per user"`.

### 2.4 · Ship bootstrap scripts and release assets

**Files** · Create `install/install.ps1`, `install/install.sh`, `.github/workflows/release.yml`, `docs/install-runbook.md` and `tests/Fleetcfg.Tests/BootstrapTests.cs`. Use the fixture `tests/Fleetcfg.TestHelper/Program.cs`.

1. Write `VerifiedAssetRegistersThenRuns`, `WrongOrAmbiguousSumPreservesExistingExe` and `ReinstallRepairsMissingCanonicalPath` for both native scripts. In the child process environment set `FCFG_HOME` to a fresh temp home, `FCFG_RELEASE_BASE` to a local fixture directory, and `FCFG_TEST_CALLS` to its argv log. Copy the single-file helper there under the release asset name(s), generate `SHA256SUMS` from its bytes, and execute each script as in the one-liner via stdin. Assert only the fake home changes, no network or real scheduler is touched, and the verified helper received exactly `install` then `run`. Also test a bad digest and missing files.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~BootstrapTests`; expect absent scripts or missing `install` and `run` calls.
3. Create `.github/workflows/release.yml` on `v*` tags. Copy the publish/smoke steps from M0’s two separate `aot-win-x64` and `aot-linux-x64` jobs in `.github/workflows/ci.yml`. Use explicit RIDs; the two uploaded assets come from each job’s `out` directory. In the tag workflow copy the two-OS test job as well; release depends on both RID builds and both test results. In task 4.3 extend this same tag workflow with public hub image publication (R2). Keep the single default `<Version>` in `Directory.Build.props` and pass `-p:Version=<tag minus v>` to both publishes. Check both native `--version` outputs. The release job publishes `fleetcfg-win-x64.exe`, `fleetcfg-linux-x64`, `SHA256SUMS` and both scripts. Set CLI version from tag without `v`. Linux uses Debian 12. **DEPENDS ON S4**: if probes pass, ship x64 against glibc 2.36 with libssl3 and CA roots; if a target needs another arch/dependency, record the actual blocker, address it and rerun its native probe before declaring support.
   - Both scripts read `FCFG_HOME` (default actual user home) and `FCFG_RELEASE_BASE` (default `https://github.com/Graf3x/fleetcfg/releases/latest/download`). A local absolute directory means copy by exact basename; HTTPS means fetch the asset and sums to temp files. Require exactly one matching hash (`Get-FileHash -Algorithm SHA256` / `sha256sum`). A latest-tag race fails verification and leaves the installed file alone. Stage verified file(s) beside their destinations; on Linux set 0755. Serialize the short replacement against `run.lock` so an active updater cannot alter the same .prev file. Test the installer/agent lock on both OSes and release before invoking the installed CLI. On missing canonical binary, restore the previous verified installation or install a newly checksum-verified download; support the twin pair when S2 selects it. Do not depend on launching a missing executable for repair.
   - PowerShell uses terminating errors and checks `$LASTEXITCODE`; sh uses `set -eu`. Run installed CLI `install` and foreground `run`. Existing headless Windows hosts receive the same release one-liner through T3. **DEPENDS ON S3**: anonymous release download must work on each supported machine; correct public release visibility or routing if it fails.
   - In the M2 runbook record GitHub push protection for `Graf3x/fleetcfg`. The config repo is on Forgejo and M1 scans its managed fragments. Apply O10 to an additional GitHub repo if the owner identifies one. Record the owner’s F8 visibility decision before publishing endpoint examples.
4. Repeat step 2. M2 acceptance: run the design's public one-liner twice on clean Windows and Linux, push a skill, check both skill folders on the next five-minute tick, verify one job/no visible window, and repeat the push after an auto-logon worker reboot. In Windows CI run the real-SID and installer cases; in Linux CI run the shell installer; require reported execution on their matching runners.
5. `git add -- install/install.ps1 install/install.sh .github/workflows/release.yml docs/install-runbook.md tests/Fleetcfg.Tests/BootstrapTests.cs` then `git commit -m "build: publish verified one-command installers"`.

## M3 · Release pin and recovery

### 3.1 · Gate, verify and preflight

**Files** · Create `src/Fleetcfg/ReleaseUpdate.cs`, `src/Fleetcfg/BoundedProcess.cs`; modify `src/Fleetcfg/RunCycle.cs`, `src/Fleetcfg/Cli.cs`; test `tests/Fleetcfg.Tests/ReleaseUpdateTests.cs`.

1. Write `NewSchemaReadsOnlyPin`, `HashMustMatchExactRid`, `SelftestLeavesHomeByteIdentical`, `BadPinSuppressedUntilPinChanges` and `NetworkFailureRetries`. Mock release HTTP and child execution.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~ReleaseUpdateTests`; expect full parse before bootstrap, or failed selftest still activates.
3. Parse bootstrap first. Accept only exact release versions. Construct GitHub `releases/download/v<version>/<asset>`; verify exact basename and SHA-256, stage on same volume, set Linux execution mode. Run `candidate selftest --from-dir <snapshot>` with argv and two-minute process-tree deadline. Selftest calls M1 in dry-run, with no broker, update, ensures or writes. Suppress confirmed bad pin in state; clear on changed pin. A transport outage retries. An unsupported schema stays unapplied until an eligible agent runs.
4. Repeat step 2, then run the native artifact's `selftest` against a temp fixture and verify identical bytes.
5. `git add -- src/Fleetcfg/ReleaseUpdate.cs src/Fleetcfg/BoundedProcess.cs src/Fleetcfg/RunCycle.cs src/Fleetcfg/Cli.cs tests/Fleetcfg.Tests/ReleaseUpdateTests.cs` then `git commit -m "feat: verify pinned releases before activation"`.

### 3.2 · Trial the new process and restore the previous one

**Files** · Create `src/Fleetcfg/ReleaseTrial.cs`; modify `src/Fleetcfg/ReleaseUpdate.cs`, `src/Fleetcfg/RunCycle.cs`, `src/Fleetcfg/Cli.cs` and `src/Fleetcfg/State.cs`; test `tests/Fleetcfg.Tests/ReleaseTrialTests.cs`. On the S2 fallback create `install/finish-update.ps1`. Use `tests/Fleetcfg.TestHelper/Program.cs` for real trial outcomes.

1. Write `OldProcessJudgesCandidate`, `TrialTimeoutKillsTreeBeforeRename`, `TrialUsesParentLock`, `TrialSuccessAppliesOnce`, `SecondMoveFailureRestoresFirst`, `ThreeBinaryFailuresRestorePrevious`, `OrderlyExitBreaksStreak` and `ConfigErrorsDoNotCountTowardRevert`. Exercise codes 0, 1, 2, 3, 69 and 70 with the helper, real crash and killed sleeper with an outstanding attempt marker, and network/hub errors. Assert the prior binary remains available, but only three consecutive binary failures trigger the backstop; rejected config never suppresses the release pin. Also test live Windows exe rename.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~ReleaseTrialTests`; expect blocked trial or broken candidate still active.
3. Keep canonical `fleetcfg[.exe]`, `fleetcfg.prev[.exe]` and a staged candidate. If S2 selects the twin, stage and verify both members before moving either; preserve the previous pair, and roll back all completed moves in reverse order on failure. Use the actual scheduled twin for the trial on that branch. Persist pending version before activation. For one executable the flow is:

```csharp
File.Move(current, previous);
try { File.Move(candidate, current); }
catch { File.Move(previous, current); throw; }
// Parent is still running from "previous".
var trial = await runTrial(current, snapshot, cancellationToken);
if (trial.BinaryFailure) // crash, unhandled exception, unable to launch executable, or deadline kill
{
    // Trial helper has stopped and waited for its child and descendants.
    File.Delete(current); // trial child has exited; parent's executable is previous
    File.Move(previous, current);
}
```

   - The old parent holds the run lock while invoking `run --trial --from-dir <snapshot>` directly. The child skips recursive update and lock acquisition and executes exactly one normal apply. After exit the parent reloads the child's state; bound its deadline below the remaining outer budget. A confirmed binary failure during this supervised trial restores the previous version immediately. A handled config, network or hub failure returns its operational result; keep the candidate and retry normal work on the next tick. Do not blacklist a healthy binary for bad input.
   - **R3, after activation:** use M1’s exit-code boundary: orderly results below 70 (including target refusal, invalid config, network/hub outage and needs-upgrade) clear the entire streak. Only normalized binary failures ≥70 count. At the start of each post-swap scheduled attempt under the lock, recover any uncleared prior attempt marker as one interrupted attempt, then check for three consecutive failures before starting more work. Persist a fresh in-progress marker **before** calling the worker. On any orderly exit atomically clear that marker and reset the count for <70 or increment it once for ≥70. A crash/OS timeout may leave no numeric exit code; the marker accounts for it once on next start. Apply these rules only to the trialed version, and never to a lock-contention skip, config rejection or workload command exit. On the third binary failure restore .prev, record/suppress the failed pin and let the next tick start the restored version. Check sequences `70,1,70` (one) and `70,killed,70` (revert).
   - **DEPENDS ON S2**: if live rename succeeds, use this path. If unsupported, implement/test a short-lived helper from `install/finish-update.ps1` that waits for the old exec to exit, excludes other runs, does the same moves and supervises the trial. No persistent watchdog. If power loss leaves canonical path missing, use installer repair through T3.
4. Repeat step 2. M3 acceptance: good pin reaches hosts within ten minutes; deliberately failing selftest never activates; crashing trial restores previous; hanging run and child die at 15 minutes and next eligible tick succeeds.
5. `git add -- src/Fleetcfg install tests/Fleetcfg.Tests/ReleaseTrialTests.cs` then `git commit -m "feat: trial agent updates and revert failed releases"`.

## M4 · One Fleet broker and T3 delivery

### 4.1 · Define sync contracts and persist status

**Files** · Create `src/Fleetcfg/SyncWire.cs` (link from hub project), `src/Fleetcfg.Hub/HubApp.cs`, `src/Fleetcfg.Hub/EdgeFence.cs`, `src/Fleetcfg.Hub/StatusStore.cs`, `src/Fleetcfg.Hub/Program.cs` and `src/Fleetcfg.Hub/Fleetcfg.Hub.csproj` and add it to `fleetcfg.slnx`; modify `tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj` for hub reference; test `tests/Fleetcfg.Tests/HubSyncTests.cs`, `tests/Fleetcfg.Tests/StatusStoreTests.cs`.

1. Write `OnlyRequestedDeclaredNonemptyKeysReturned`, `RawLan403EvenWithForwardedHeader`, `MappedIpv4MatchesEdge`, `EmptyEdgeDisablesFence`, `BadEdgeFailsStartup`, `RowTurnsRedAfterThirtyMinutes`, `PersistentMismatchRedOnSecondPost`, `ConcurrentPostsSurviveReload` and `NoSecretInPersistedStatusOrPage`. Reference Microsoft.AspNetCore.TestHost 10.x in the test project. Expose a public `HubApp.Build(WebApplicationBuilder builder, TimeProvider clock, string statusPath)` returning the configured app. In tests pass a TestServer-enabled builder, fake clock and temp storage. Through `TestServer.SendAsync` set `context.Connection.RemoteIpAddress` for the request and assert actual endpoint responses with raw JSON; also table-test `EdgeFence.Allows(IPAddress? peer, IPAddress? edge)` via public behavior or a public pure function. Keep all hub wire types internal and grant no hub InternalsVisibleTo. The test project references the agent’s internal wire types via its existing friend assembly; do not compile a copy of SyncWire.cs in tests.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter "FullyQualifiedName~HubSyncTests|FullyQualifiedName~StatusStoreTests"`; expect missing endpoint or raw-LAN canary returned.
3. Wire types (separate from the ownership ledger). `names` supplies the missing requested-name field. The request reports the previous completed apply because this sync precedes the current apply. The optional desired values describe the current observed pin and SHA.

```csharp
using System.Text.Json.Serialization;
namespace Fleetcfg.Wire;

internal sealed record SyncResult(string Target, string Outcome, string? Message = null);
internal sealed record SyncRequest(string Host, string Os, string Version, string? Commit,
    SyncResult[] Results, string[] Pending, string[] Names,
    string? DesiredCommit = null, string? DesiredVersion = null);
internal sealed record SyncReply(Dictionary<string, string> Secrets);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SyncRequest))]
[JsonSerializable(typeof(SyncReply))]
internal partial class SyncJson : JsonSerializerContext { }
```

   - Route `POST /v1/sync` with generated type info, validate required fields, return `Results.Json(reply, SyncJson.Default.SyncReply)` and `Cache-Control: no-store`. Export only explicit `FCFG_SECRET_<NAME>` mappings, requested and nonempty. Project only safe, value-free diagnostics (allowlisted messages/reasons, never tool output or settings) and truncate Message to 200 characters before sending, storing or rendering. Test escaping, length and absence of a canary. Project M1 TargetStatus values as camelCase strings on the wire (e.g. unchanged, refused); test a nonempty result against literal JSON. On stale/offline fallback send desiredCommit=null and the stale note; render stale/unknown rather than claiming a matching HEAD. Report malformed requests as 400, no payload logging.
   - Check the immediate `Connection.RemoteIpAddress` before all `/v1/*`. Normalize IPv4-mapped IPv6; if configured edge differs or peer is absent return 403. Empty edge config disables fence; malformed nonempty config fails startup. Ignore forwarded identity headers. **DEPENDS ON S1**: use measured edge address when distinguishable; otherwise set empty and record owner-accepted LAN exposure.
   - Serialize the persisted status dictionary with a separate source-generated `JsonSerializerContext`. Persist server receipt time, version, commit, result summary, pending and desired fields under serialized update + atomic rename to `./data/status.json`. Load at startup. Render `GET /` HTML-encoded, refresh periodically; red immediately for errors or age >30 minutes. Show the first known desired/actual mismatch as pending because sync precedes apply; mark red on a second consecutive post with the same unmet expected SHA/version. Clear the streak on match, unknown HEAD, or changed expected value. Persist the last comparison with the status row. Unknown desired values stay unknown.
4. Repeat step 2. Advance fake clock past boundary, reload store and verify status independent of new posts.
5. `git add -- src/Fleetcfg/SyncWire.cs src/Fleetcfg.Hub fleetcfg.slnx tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj tests/Fleetcfg.Tests/HubSyncTests.cs tests/Fleetcfg.Tests/StatusStoreTests.cs` then `git commit -m "feat: exchange named secrets and fleet status"`.

### 4.2 · Merge named secrets into the T3 environment

**Files** · Create `src/Fleetcfg/HubClient.cs`, `src/Fleetcfg/ServiceEnvironment.cs`; modify `src/Fleetcfg/RunCycle.cs` and `src/Fleetcfg/State.cs`; test `tests/Fleetcfg.Tests/HubClientTests.cs`, `tests/Fleetcfg.Tests/ServiceEnvironmentTests.cs`.

1. Write `OnlyActiveOwnedReferencesRequested`, `InvalidPlanNeverFetchesSecrets`, `UnownedSpansAndCrlfPreserved`, `RotateAndRemoveOwnedNames`, `ReservedNamesRefused`, `SameContentNoRewrite`, `OutagePreservesBytesAndOwnership`, `MissingRequestedNameIsReportedWithoutRevokingItsAssignment`, `TempAndFinalArePrivate`. Add `AllowedSingleLineValueIsDoubleQuoted`, `UnsupportedValuePreservesLiveFileAndReportsOnlyName` and `DesktopUnchangedUserValueAvoidsBroadcast`. Cover accepted punctuation plus rejection of whitespace, quotes, line breaks and non-ASCII. Run the S5 canary using the actual desktop/service launcher.
2. Run `dotnet test --project tests/Fleetcfg.Tests --filter "FullyQualifiedName~HubClientTests|FullyQualifiedName~ServiceEnvironmentTests"`; expect raw parse/rewrite to drop unrelated settings or incorrect permissions.
3. Extract names from selected, validated managed T3 transport env/header/OAuth references. Use `plan.SecretNames` and `plan.Manifest.Hub`. Only the repo URL is compiled in. The test override `FCFG_HUB` takes precedence over the manifest. A missing/invalid hub yields an unavailable-broker result without a guessed URL. Verify a manifest-only hub move on the next push. Use generated transport types. Only a valid successful reply authorizes removal; transport/HTTP/malformed JSON errors preserve existing delivery/ownership and allow other config to converge. Reject unexpected response names.
   - Preserve unowned bytes, comments and line endings. Treat existing unmanaged content as opaque. Replace, append or remove only unambiguously identified managed assignments; on ambiguous boundaries or an incomplete quoted assignment leave the file untouched and report the conflict. Record names only. Remove previously owned assignments absent from the current plan after a valid response. Keep existing assignments for requested names omitted by the broker and report each missing name (R13a). Refuse `PATH`, `T3CODE_HOME` and `T3_BOOT_SERVICE_UNIT` case-insensitively. Never log the value.
   - Serialize exactly `NAME="value"` with no escapes. Validate the **entire** requested delivery before writing: an identifier and a nonempty ASCII value matching `\A[A-Za-z0-9_./+=:@-]+\z`. Example: `CANARY="abc_12-xy+z/1=.v:a@b"`. For an unsupported value leave the prior file, user env and ownership intact; report only its name. Extend this grammar only after S5 demonstrates that exact form with real T3.
   - Create unique temp beside destination **with private permissions before writing bytes**. Linux `new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }`. Windows use `FileSystemAclExtensions.Create` on `FileInfo` with `FileMode.CreateNew` and a protected DACL. Guard platform-specific APIs for warnings-as-errors:

```csharp
using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
var sid = identity.User ?? throw new IOException("Missing user SID");
var acl = new System.Security.AccessControl.FileSecurity();
acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
    sid, System.Security.AccessControl.FileSystemRights.FullControl,
    System.Security.AccessControl.AccessControlType.Allow));
```

   - Flush UTF-8 bytes, close, rename with overwrite; on failure retain old file and ownership. On identical content verify permissions without replacing it. Use `report.Pending.Contains(Engine.T3RestartPending)` for managed-settings changes. Persist the last relevant input-change UTC time (env mtime, or the successful managed settings write time). On later runs merge the note back after M1 rewrites its per-run Pending list. Compare with the start time of the **T3 launcher for this user** (desktop app in desktop mode). Keep pending while the relevant input is newer; clear once a later effective launcher start is observed; if S5 confirms that desktop updater relaunch inherits stale env, keep the desktop note across that relaunch. If start time is unavailable, retain the note until 24 hours after the original change. No-op ticks must never extend that fallback window.
   - **DEPENDS ON S5 (F5/R5)**: use `t3 status --json`; `service.installed: false` identifies desktop, unknown mode never triggers registry writes. Use S5’s recorded `t3Processes` per host/launcher (on NaviStudio, the current user's `T3 Code (Beta).exe` under the recorded desktop install path). If desktop reads service.env, keep file-only delivery. Otherwise also set/remove only validated exported Windows user variables. Compare `Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User)` before setting; unchanged values skip the write and its broadcast. Preserve existing values on outage. Service-mode hosts use only service.env. Display **“quit and start T3 Code from the Start menu”** in the desktop pending note; an updater relaunch may inherit the old environment even with a newer process timestamp. Record that S5 limitation. Do not restart T3 automatically.
   - Add clock/launcher tests for persistence across no-op applies, later launcher start, and the exact 24-hour fallback; test both S5 branches with a fake per-user environment writer. Assert service mode, unavailable broker and unowned names cause no registry writes.
4. Repeat step 2 on both OSes with real permissions assertions. Confirm the canary works after manual launcher relaunch without printing its value.
5. `git add -- src/Fleetcfg/HubClient.cs src/Fleetcfg/ServiceEnvironment.cs src/Fleetcfg/RunCycle.cs src/Fleetcfg/State.cs tests/Fleetcfg.Tests/HubClientTests.cs tests/Fleetcfg.Tests/ServiceEnvironmentTests.cs` then `git commit -m "feat: deliver broker secrets to the T3 launcher"`.

### 4.3 · Package the Fleet app and prove key rotation

**Files** · Create `deploy/hub/fleet.yaml`, `deploy/hub/compose.yaml`, `deploy/hub/Dockerfile`, `.dockerignore`, `docs/hub-runbook.md` and `tests/Fleetcfg.Tests/HubBundleTests.cs`. Modify `.github/workflows/release.yml` and `src/Fleetcfg.Hub/HubApp.cs`.

1. Use text assertions for `BundlePinsMiniAndUsesTaggedPublicImage`, `NoBuildContextOrPublicRoute`, `HealthzUsesPublishedPort`, `EachDeclaredKeyHasOnePrefixedMapping` and `StatusPathIsPersistent`. Inspect the tag workflow for the matching publish target. These unit tests need neither Docker nor a YAML parser; run compose validation separately with synthetic env values.
2. Red/green: `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~HubBundleTests`. First red: bundle absent. For the deployment check use `docker compose -f deploy/hub/compose.yaml config --quiet`.
3. **R2**: build the hub in the existing `release.yml` tag pipeline on a checked-out tree. After green Windows/Linux tests, build with `docker build -f deploy/hub/Dockerfile -t ghcr.io/graf3x/fleetcfg-hub:<version> .` and push that tag. Strip the leading `v` from the validated release tag. Give the publishing job `contents: read` and `packages: write` and use `docker/login-action` for `ghcr.io` with the GitHub actor/token. Publish the package as public (owner sets GHCR visibility on first publication), and confirm an anonymous pull before deployment. Add `**/bin`, `**/obj` and `.git` to root `.dockerignore`. Pin the actual tested tag in compose; 0.3.0 illustrates the syntax. Fleet pulls it on `mini`. Select an unused port as in S1; keep it aligned in fleet.yaml, health probe and compose. Declare only the real exports.

```yaml
# deploy/hub/fleet.yaml
name: fleetcfg-hub
host: mini
ports: [20491]
web: 20491
keys: [MCBOX_TOKEN]
health:
  http: http://127.0.0.1:20491/healthz
```

```yaml
# deploy/hub/compose.yaml
services:
  hub:
    image: ghcr.io/graf3x/fleetcfg-hub:0.3.0


    ports:
      - "20491:8080"
    environment:
      ASPNETCORE_URLS: http://+:8080
      FCFG_SECRET_MCBOX_TOKEN: ${MCBOX_TOKEN}
      FCFG_EDGE_ADDR: ""  # set to measured IP if S1 distinguishes the edge
    volumes:
      - ./data:/app/data
    restart: unless-stopped
```

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Fleetcfg.Hub/Fleetcfg.Hub.csproj -c Release -o /out --no-self-contained
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
ENTRYPOINT ["dotnet", "Fleetcfg.Hub.dll"]
```

   - **DEPENDS ON S1**: when immediate peers differ, set `FCFG_EDGE_ADDR` to the edge address in the deployed bundle, call `/v1/sync` through the edge and require direct LAN 403. Otherwise leave it empty and record that LAN clients can retrieve exported keys by name. Omit `publish:`. The Deploy job uses the public image tag already verified by release CI. Grant the writable data mount to the runtime UID.
   - Expose `GET /healthz` returning 200 when the app is ready. Runbook: set each key, obtain the owner’s grant (`ask_owner` / `fleet-key allow <NAME> fleetcfg-hub` as appropriate) and deploy the key-bearing bundle through the tailnet Fleet MCP path. Fleet requires only the bundle, versioned public image and grants. No build repo or source checkout is involved. Rotate a canary via the S1-verified restart/redeploy, recreate the container and verify persisted status.
4. Repeat step 2. From a clean Docker credential context pull the tagged image, deploy it on mini, check Fleet health, verify the canary after T3 relaunch, and test direct LAN behavior according to S1. Stop and re-enable a known task to check stale and recovery transitions.
5. `git add -- deploy/hub .dockerignore .github/workflows/release.yml src/Fleetcfg.Hub/HubApp.cs docs/hub-runbook.md tests/Fleetcfg.Tests/HubBundleTests.cs` then `git commit -m "feat: deploy the secrets broker as a Fleet app"`.

## M5 · Tool registration and container entrypoint

### 5.1 · Execute ensures with bounded child lifetime

**Files** · Create `src/Fleetcfg/EnsureRunner.cs`. Modify `src/Fleetcfg/BoundedProcess.cs`, `src/Fleetcfg/RunCycle.cs` and `src/Fleetcfg/State.cs`. Test `tests/Fleetcfg.Tests/EnsureRunnerTests.cs`. Use `tests/Fleetcfg.TestHelper/Program.cs` for the sleeping process tree.

1. Write `CheckHitSkipsInstall`, `MissingMatchRunsOnce`, `UsageErrorSkips`, `OldOrMissingCliSkips`, `CheckOperationalErrorIsReported`, `HungTreeIsGoneBeforeNextEnsure`, `ArgumentsAreLiteral`, `SameShaDailyCheckUsesClock` and `FailedEnsureRetries`. Use fake process transcripts for normal cases. For the timeout integration test start a test helper that spawns a sleeping child, publish both PIDs to a temp file, then hold the handles. Assert both processes exit within a bounded window. Never test the tree kill against an unrelated PID.
2. Red/green: `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~EnsureRunnerTests`. First red: matching check still calls install, or a spawned child survives timeout.
3. Use M1's resolved **executable** and version eligibility, not config-directory presence. Expand `{tool}` only as the program token. Pass each manifest argument as one `ArgumentList` entry with `UseShellExecute=false` and `CreateNoWindow=true`. Honor declared timeout; classify a known unsupported-subcommand diagnostic as skipped. A successful list missing `match` triggers `run`; a well-defined negative presence check can do the same. Distinguish unexpected errors/permissions from absence; include a sanitized diagnostic and fail that target. Re-check after a successful install.
   - Use redirected stdout and stderr, start reading both before waiting, close stdin, and give the whole operation one deadline. Never log raw output or secret-bearing argv. Kill the command and its live descendants before waiting after timeout. Keep cleanup bounded if the OS denies termination. The scheduler’s 15-minute limit is the outer backstop.

```csharp
using var budget = CancellationTokenSource.CreateLinkedTokenSource(caller);
budget.CancelAfter(timeout);
using var p = Process.Start(startInfo) ?? throw new IOException("Launch failed");
p.StandardInput.Close();
var stdout = p.StandardOutput.ReadToEndAsync();
// Keep reads active until exit, even when the deadline fires.
var stderr = p.StandardError.ReadToEndAsync();
try
{
    await Task.WhenAll(p.WaitForExitAsync(), stdout, stderr).WaitAsync(budget.Token);
}
catch (OperationCanceledException) when (budget.IsCancellationRequested)
{
    try { p.Kill(entireProcessTree: true); }
    catch (InvalidOperationException) when (p.HasExited) { }
    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or AggregateException)
    {
        throw new IOException("Could not terminate the timed-out tool tree", ex);
    }
    await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    caller.ThrowIfCancellationRequested();
    throw new TimeoutException("Tool command exceeded its deadline");
}
```

   - After timeout verify the owning helper and its live child exited. Use the measured S2 task termination behavior on Windows and the existing service cgroup on Linux. No detached-group launcher is needed.
   - Check ensures on changed commit or when 24 hours have elapsed (`TimeProvider`). Record last **successful** verification and SHA so failure is retried. Treat unsupported tools as skipped with path/version. Continue independent targets after a failed ensure; preserve errors in state.
4. Repeat step 2 on both target OSes. Run ensure tests once with the published binary to catch platform-dependent tool discovery.
5. `git add -- src/Fleetcfg/EnsureRunner.cs src/Fleetcfg/BoundedProcess.cs src/Fleetcfg/RunCycle.cs src/Fleetcfg/State.cs tests/Fleetcfg.Tests/EnsureRunnerTests.cs` then `git commit -m "feat: reconcile tool registrations with bounded commands"`.

### 5.2 · Reconcile actual Claude plugins and Codex marketplaces

**Files** · Create `src/Fleetcfg/PluginEnsures.cs`. Modify `src/Fleetcfg/EnsureRunner.cs`, `src/Fleetcfg/RunCycle.cs`. Test `tests/Fleetcfg.Tests/PluginEnsuresTests.cs`.

1. Write `UncachedPluginAddsMissingSourceThenInstalls`, `KnownSourceDoesNotReAdd`, `InstalledPluginIsNoOp`, `DisabledOrUnownedPluginIgnored`, `CodexPrefersBundledBinary` and `UnsupportedCodexIsSkipped`. Base fixture CLI outputs and marketplace sources on the exact installed CLI versions from S5. Include a similar-looking plugin ID; require an exact match.
2. Red/green: `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~PluginEnsuresTests`. First red: enabled plugin remains absent from an empty cache or CLI called for an unowned plugin.
3. Generate ensures only from selected Claude fragment keys the repo owns. For enabled `<plugin>@<market>` inspect `claude plugin list --json` via `JsonDocument`; if missing and marketplace absent, resolve the declared source and run `claude plugin marketplace add <source>`, then `claude plugin install <id> --scope user`. Confirm installation by listing again; report activation at next session. Check failure is distinct from valid empty list.
   - For declared Codex ensure use the manifest's resolved candidate and configured `plugin marketplace list` / `add` argv. A stale-only Codex is an informational skip, not a failed deployment. Use fresh per-user temp homes in integration and do not change an existing user's marketplaces merely to run tests.
   - **DEPENDS ON S5**: if the measured CLIs work with closed stdin, use those invocation forms. If a CLI prompts, use a verified supported noninteractive flag or declarative source followed by the verified install command. If neither works, report that registration as unsupported with the tool version, and keep M5 acceptance for that tool open. Do not treat a declared flag as proof of installation.
4. Repeat step 2. On all three Windows hosts run the test from a disposable empty plugin cache, confirm the enabled plugin is installed and loads on next session, and confirm a deliberately old-only Codex is skipped.
5. `git add -- src/Fleetcfg/PluginEnsures.cs src/Fleetcfg/EnsureRunner.cs src/Fleetcfg/RunCycle.cs tests/Fleetcfg.Tests/PluginEnsuresTests.cs` then `git commit -m "feat: reconcile Claude plugins and Codex marketplaces"`.

### 5.3 · Apply before starting a container workload

**Files** · Create `src/Fleetcfg/ExecCommand.cs` and `docs/containers.md`. Modify `src/Fleetcfg/Cli.cs`, `src/Fleetcfg/RunCycle.cs` and `src/Fleetcfg/Fleetcfg.csproj`. Test `tests/Fleetcfg.Tests/ExecCommandTests.cs` using `tests/Fleetcfg.TestHelper/Program.cs`.

1. Write `ExecPreservesArgvExitAndWorkingDirectory`, `ChildSeesSkillsAndOnlyGrantedSecrets`, `HubDownWarnsAndStartsWithoutRequestedSecrets` (seed a stale inherited value), `BadConfigDoesNotLaunch`, `ExecReleasesLockBeforeWorkload`, `MissingCommandIsUsageError` and `PinMismatchDoesNotRequestReleaseOrReplaceWritableBinary`. Call a real harmless echo/exit helper in a child process with a fake home; use a fake handler for Forgejo and broker, never print real environment values.
2. Red/green: `dotnet test --project tests/Fleetcfg.Tests --filter FullyQualifiedName~ExecCommandTests`. First red: `exec` unrecognized or literal arguments are split.
3. Route `exec -- <cmd> [args...]` through fetch, validate, sync and apply in that order. Use the same selected snapshot/ownership code as `run`; release the run lock **before** entering the workload. On a cold missing snapshot, schema incompatibility, or failed apply, exit with a clear error. If only the broker is down, warn once without names/values as needed, start the command without those secrets; remove all requested names from a copy of inherited env before adding only the values granted this cycle. Preserve the ordinary parent environment. No secret value enters argv or logs.
   - For the first generated P/Invoke add `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in the agent csproj (keep the property if S2 already added it). Build a Release AOT binary with warnings as errors. On supported glibc Linux use `execvpe` for PATH lookup and a null-terminated UTF-8 argv/envp. Just before exec, restore the workload's normal SIGPIPE disposition with libc `signal(SIGPIPE, SIG_DFL)` (Linux SIGPIPE=13, SIG_DFL=0); check for SIG_ERR. Exercise PATH search, a broken pipe, spaces, empty args and workload exit status. On exec failure report errno (ENOENT → 127, exec failure → 126). Signatures belong to a partial class:

```csharp
[System.Runtime.InteropServices.LibraryImport("libc", SetLastError = true,
    StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf8)]
private static partial int execvpe(string file, nint argv, nint envp);
[System.Runtime.InteropServices.LibraryImport("libc", SetLastError = true)]
private static partial nint signal(int signum, nint handler);
```

   - For each UTF-8 vector allocate strings with `Marshal.StringToCoTaskMemUTF8`, allocate `(count + 1) * IntPtr.Size` bytes for pointers, write strings' pointers and a final zero. Dispose on failed exec. Native success never returns. On Windows launch with `ProcessStartInfo.ArgumentList` and the calculated environment, wait, return child exit code. Test Linux PID preservation and container stop signal with a real helper. `exec` must not try to rename the image's read-only binary; exec never self-updates, even with a writable install: skip release checks and downloads and report a pin mismatch as a note (and an incompatible schema blocks startup).
   - Document the supported pinned release-asset installation with the following workload stage. Substitute the real tag at build time and verify its digest from release SHA256SUMS (Dockerfile frontend with ADD --checksum). This requires no agent image publication.

```dockerfile
FROM debian:12-slim
RUN apt-get update && apt-get install -y --no-install-recommends libssl3 ca-certificates
ADD --chmod=0755 --checksum=sha256:<asset-sha256> https://github.com/Graf3x/fleetcfg/releases/download/v<version>/fleetcfg-linux-x64 /usr/local/bin/fleetcfg
ENTRYPOINT ["fleetcfg", "exec", "--"]
```

   - In the Nix-built image example use `autoPatchelfHook`, `stdenv.cc.cc.lib` and `runtimeDependencies = [ (lib.getLib openssl) ];`, install the same pinned Linux asset to `$out/bin/fleetcfg`, supply `cacert` and `SSL_CERT_FILE` and smoke-test HTTPS as the workload UID. Long-lived workloads pick up changes on restart.
4. Repeat step 2, then M5 container acceptance in the documented `debian:12-slim` image with `apt-get update && apt-get install -y --no-install-recommends libssl3 ca-certificates` and Docker’s default host resolver for internal DNS: launch a helper via the real entrypoint and have it assert an expected skill exists, the canary environment value matches in memory, and its PID is 1. Emit only pass/fail. Repeat with an unavailable broker and assert warning + successful start without the canary.
5. `git add -- src/Fleetcfg/ExecCommand.cs src/Fleetcfg/Fleetcfg.csproj src/Fleetcfg/Cli.cs src/Fleetcfg/RunCycle.cs docs/containers.md tests/Fleetcfg.Tests/ExecCommandTests.cs` then `git commit -m "feat: prepare container configuration before workload exec"`.


## Concrete regression fixtures

Add these facts to the named test classes. The first checks the scheduler template; the second pins the JSON field names. Use the test project’s existing agent project reference and its existing `InternalsVisibleTo("Fleetcfg.Tests")` for `SyncJson`. Compile `SyncWire.cs` only in the agent and hub projects; `HubApp.Build` lets endpoint tests exercise the real HTTP route with raw JSON.

```csharp
// tests/Fleetcfg.Tests/ScheduleTests.cs
using System.Xml.Linq;
using Xunit;

public sealed class ScheduleTests
{
    [Fact]
    public void TriggersAndLimitAreExplicit()
    {
        // Set CopyToOutputDirectory=PreserveNewest and Link=fixtures/task.xml
        // for ../../install/fleetcfg-task.xml in the tests project.
        var doc = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "fixtures", "task.xml"));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var task = Assert.Single(doc.Elements(ns + "Task"));
        var triggers = task.Element(ns + "Triggers")!;
        var repeat = triggers.Element(ns + "TimeTrigger")!.Element(ns + "Repetition")!;
        Assert.NotNull(triggers.Element(ns + "LogonTrigger"));
        Assert.Equal("PT5M", (string?)repeat.Element(ns + "Interval"));
        Assert.Null(repeat.Element(ns + "Duration"));
        var settings = task.Element(ns + "Settings")!;
        Assert.Equal("IgnoreNew", (string?)settings.Element(ns + "MultipleInstancesPolicy"));
        Assert.Equal("PT15M", (string?)settings.Element(ns + "ExecutionTimeLimit"));
        Assert.Equal("false", (string?)settings.Element(ns + "DisallowStartIfOnBatteries"));
        Assert.Equal("false", (string?)settings.Element(ns + "StopIfGoingOnBatteries"));
        Assert.Equal("InteractiveToken", (string?)task.Descendants(ns + "LogonType").Single());
    }
}
```

```csharp
// tests/Fleetcfg.Tests/HubSyncTests.cs
using System.Text.Json;
using Fleetcfg.Wire;
using Xunit;

public sealed class HubSyncTests
{
    [Fact]
    public void WireFieldNamesUseExplicitSourceMetadata()
    {
        const string json = """
            {"host":"worker","os":"windows","version":"0.3.0","commit":"abc",
             "results":[],"pending":[],"names":["CANARY"]}
            """;
        var request = JsonSerializer.Deserialize(json, SyncJson.Default.SyncRequest)!;
        Assert.Equal("CANARY", Assert.Single(request.Names));
        Assert.Null(request.DesiredVersion);
        var reply = new SyncReply(new() { ["CANARY"] = "synthetic" });
        using var body = JsonDocument.Parse(JsonSerializer.Serialize(reply, SyncJson.Default.SyncReply));
        Assert.Equal("synthetic", body.RootElement.GetProperty("secrets").GetProperty("CANARY").GetString());
    }
}
```

For timed acceptance checks record the tick start, apply completion and page render separately. A missed status turns red on the first render past 30 minutes.

## Review disposition

| Finding | Disposition | Resolution |
|---|---|---|
| B1 · Fleet build context | Fixed | §4.3 follows R2. Release CI publishes a public versioned GHCR image; Fleet pulls the tag on mini. |
| B2 · Duplicate sync types | Fixed | §4.1 and the wire fixture use the agent’s existing friend access; the hub has a public app factory and no test friend assembly. |
| B3 · Missing process helper | Fixed | §2.1a builds and distributes a real single-file test executable before its five consumers. |
| B4 · Installer test injection | Fixed | §2.4 defines both environment overrides, local-copy behavior, fixture checksums and argv assertions. |
| B5 · Generated native interop | Fixed | §2.3 and §5.3 set AllowUnsafeBlocks at first use and include the AOT build. |
| B6 · Untested env syntax | Fixed | §4.2 specifies one double-quoted form, an ASCII allowlist and value-free failure diagnostics. |
| B7 · Wrong rollback counter | Fixed | §3.2 implements R3, tests orderly errors and binary failures, and counts interrupted attempts once. |
| B8 · Windows tests missing in CI | Fixed | §2.2 verifies R4’s Windows/Linux test matrix and explicit platform skips; §2.4 gates release on both. |
| N1 · Transient mismatch | Fixed | §4.1 distinguishes pre-apply lag from the same mismatch on consecutive posts. |
| N2 · Windowless fallback | Fixed | §2.3 uses the S2 WinExe twin; install, trial and rollback treat both binaries as a pair. |
| N3 · Trial nonce | Fixed | §3.2 specifies a direct parent-locked trial and removes a stopped failed candidate. |
| N4a · Remove installer lock | Rejected | §2.4 keeps the short lock. Concurrent installer and updater renames could otherwise race on the rollback copy. |
| N4b · Avoid separate tag lookup | Fixed | §2.4 fetches latest assets and verifies the exact checksum before replacing anything. |
| N5 · Detached process management | Fixed | §5.1 uses tree kill, bounded cleanup and the scheduler backstop. |
| N6 · Agent copy-source image | Fixed | §5.3 uses the checksummed release asset in the workload image. |
| N7 · exec signal and path | Fixed | §5.3 restores SIGPIPE and calls glibc execvpe. |
| N8 · Desktop restart | Fixed | §4.2 detects desktop mode, skips unchanged user-env writes and carries the R5 Start-menu instruction. |
| N9 · Repo override | Fixed | §2.1 derives both URLs and tests a different authority and repo path. |
| N10 · Scheduler XML test | Fixed | §2.3 uses UTF-16 and separates registrar arguments from the installed-job count. |
| N11 · Wire and fence tests | Fixed | §4.1 tests actual HTTP with an explicit TestServer peer; the DTO fixture covers wire names only. |
| N12 · Bundle and repo details | Fixed | §§2.4 and 4.3 cover Forgejo, a Fleet health route, Docker exclusions and text-only bundle unit tests. |
| N13 · CI reuse | Fixed | §2.4 specifies copying named CI build/test jobs into the release workflow. |
| N14 · Task staging and errors | Fixed | Each task gives its red expectation and staging command; §4.1 carries a sanitized diagnostic of at most 200 characters. |

