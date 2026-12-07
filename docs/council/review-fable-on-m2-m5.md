# Review of `plan-m2-m5.md` (reviewer: fable)

**Version reviewed:** the file as saved 2026-12-06 16:01 PST (400 lines), which is after astra's Part A. It already carries the round-4 items: the `--project` test form, `release.yml` created in M2, M1's real type names, O3, O5, A1, A2, A4, F3, F4 and F5. I found no contradiction with DECISIONS on those.

Checked against: the design, DECISIONS, `plan-m0.md` (scaffold, CI, spike outputs), the Interfaces section of `plan-m1.md`, and Fleet's deploy guide. Two things were run on navistudio: the `--filter "A|B"` form (works on this runner) and the T3 process listing quoted in N8.

8 BLOCKING, 14 NIT.

## BLOCKING

**B1 · §4.3, `compose.yaml` · Fleet cannot build the hub from `context: ../..`.**
Fleet copies only the bundle files into the app folder and allows `build:` only from inside that folder. `../..` does not exist on the Fleet host, so the deploy is refused or builds nothing. `docker compose config --quiet` passes locally and says nothing about Fleet's rules.
Fix: use Fleet's own build. `fleet.yaml` gets a `build:` block naming the repo (`build.repo`), Fleet builds on `mini` from the Forgejo mirror, pins `fleet/fleetcfg-hub:<commit>` in `compose.yaml` and sets `pull_policy: never`. Then `build_app fleetcfg-hub`. Add the owner actions to the runbook: the Forgejo pull mirror of `Graf3x/fleetcfg`, the repo listed in `buildRepos`, and `ask_owner` for each key. A bundle with `keys:` must be deployed through the `mcp__fleet__*` tools on the tailnet. Take the exact `build:` fields from `fleet_deploy_guide` when writing the task.

**B2 · §4.1 and "Concrete regression fixtures" · linking `SyncWire.cs` into the test project breaks the build.**
M0's agent project has `<InternalsVisibleTo Include="Fleetcfg.Tests" />`. The test project then sees `Fleetcfg.Wire.SyncJson` twice, once from the agent assembly and once from its own linked copy. That is warning CS0436, which is an error under `TreatWarningsAsErrors`. The fixture also contradicts step 1, which says to assert with raw JSON so the types stay internal.
Fix: don't link the file into the tests. Use the agent's internal types through the existing `InternalsVisibleTo`. Give the hub no `InternalsVisibleTo` (that would add a third copy and a second `Program`, CS0433). For the endpoint tests, the hub exposes one public `HubApp.Build(...)` method.

**B3 · §2.2, §2.4, §3.2, §5.1, §5.3 · five tasks need a helper executable that no task creates.**
The two-process lock test, the "stub exe recording argv", the trial child, the "helper that spawns a sleeping child" and the "echo/exit helper" all need a real program to start. On Windows a stub must be a real PE file; a script renamed to `.exe` does not run.
Fix: add a task before 2.2 that creates `tests/Fleetcfg.TestHelper/` (a console project, in `fleetcfg.slnx`) with modes `argv <file>`, `hold-lock <path>`, `spawn-child <pidfile>`, `env <name>` and `exit <n>`. Reference it from the test project so the build copies it next to the tests. List it under **Files** in each task that uses it.

**B4 · §2.4 step 1 · the install-script tests cannot be written as described.**
"An injected fixture downloader" has no mechanism. The scripts are piped into `iex` or `sh`, so they take no parameters, and the tests must not use the network.
Fix: both scripts read two environment variables: `FCFG_RELEASE_BASE` (default `https://github.com/Graf3x/fleetcfg/releases/latest/download`; when it is a local folder, copy from it) and `FCFG_HOME` (default the user's home). The tests set both and use the B3 helper as the binary, with a `SHA256SUMS` generated in the test.

**B5 · §5.3 · `LibraryImport` does not compile in the agent project as scaffolded.**
The generator needs `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`; without it the build stops with SYSLIB1062. `Fleetcfg.csproj` is not in 5.3's Files. The same applies to any Job Object P/Invoke in 2.3 or 5.1.
Fix: add the property in the first task that declares a P/Invoke, and list the csproj there.

**B6 · §4.2 step 3 · the `service.env` quoting rules are guesses about T3's parser.**
Single quotes, "another delimiter", multi-line values and the fixture `DEMO='two words # literal'` all assert `parseEnv` behaviour that nobody has measured. "S5 fixtures from T3" do not exist: S5 measures one form, `NAME="value"` with a plain value, end to end on real T3. `parseEnv` is JavaScript inside T3 and cannot be called from xUnit.
Fix: v1 writes only `NAME="value"`, and only for values made of letters, digits and `_ - . / + = : @`. Fleet-generated keys and ordinary API keys fit. Any other value is not written and is reported by name. Delete the multi-line, delimiter and single-quote cases and their tests. If a real key ever falls outside the set, extend S5 with that exact form first.

**B7 · §3.2 step 3 · the three-failure revert counts the wrong thing.**
"Three prior incomplete/failed runs" includes runs that ended with exit 1 (a refused target) or exit 2 (an invalid commit). A bad config push in the 15 minutes after an agent update would then roll back a healthy binary and mark its pin bad, and the pin is not retried until it changes.
Fix: the counter counts runs that did not reach an orderly end (crash, kill, hang). Increment it first thing in `Main`; clear it on every orderly exit, whatever the exit code. The trial run already catches "the new binary cannot apply this commit". Add a test `ConfigErrorsDoNotCountTowardRevert`.

**B8 · §2.2 onward · the Windows-only tests never run in CI.**
M0's `test` job runs on `ubuntu-24.04` only. The ACL test, the task XML rendered with a real SID, the running-exe rename, `install.ps1` and the user-environment writer are Windows-only, so in CI they are absent or pass without doing anything. Three of the five hosts are Windows.
Fix: in 2.2, turn `test` in `ci.yml` into a two-entry matrix (`ubuntu-24.04`, `windows-latest`). Give each OS-specific test an explicit skip on the other OS, so the run shows it as skipped rather than passed.

## NIT

**N1 · §4.1 · every push turns every row red for one cycle.** The sync happens before the apply, so the first post after a push carries the old `commit` and the new `desiredCommit`. Fix: a row is red for a mismatch only when two consecutive posts show it. `KnownMismatchRed` asserts on the second post.

**N2 · §2.3 · the S2 fallback is not what S2 measures.** S2 runs the same program built with `OutputType=WinExe`. The plan's fallback is a separate launcher project that starts the console exe with `CreateNoWindow`. Fix: build the twin the way S2 does (`dotnet publish -p:OutputType=WinExe -p:AssemblyName=fleetcfgw`), have the task run `fleetcfgw.exe run`, and have the updater swap both files. No second project.

**N3 · §3.2 · the trial nonce is over-engineering.** A one-use nonce over stdin, "private trial state" and "a spurious manual `--trial` fails" defend against nobody. Fix: `run --trial --from-dir <snapshot>`, which skips the lock and the update check. Delete a failed candidate instead of moving it to a quarantine path.

**N4 · §2.4 · two parts of the installer are more than one-click needs.** (a) A run lock shared between a shell script and the agent. Fix: rename the old binary aside and move the new one in; S2 shows this works while the old one runs. (b) "Resolve a single tag." Fix: fetch both the asset and `SHA256SUMS` from `releases/latest/download/`; the checksum catches a mixed pair.

**N5 · §5.1 · the detached-descendant handling goes past the design and cannot be built as written.** `System.Diagnostics.Process` cannot start a child in its own process group on Linux. The design asks only that a hung command is killed with its tree at `timeout`. Fix: cut the paragraph, the bounded-buffer overflow rule and the "helper that exits before its descendant" test. Use `Kill(entireProcessTree: true)`; the systemd unit's `KillMode=control-group` and the task's time limit clean up the rest. Also catch `Win32Exception` and `AggregateException` from `Kill`, or a kill failure escapes as the wrong error.

**N6 · §5.3 · the `ghcr.io` copy-source image is not needed.** It adds a `packages: write` permission, a second Dockerfile and an owner action (new packages start private). The design allows "or ADD the release asset". Fix: document `ADD --chmod=0755 https://github.com/Graf3x/fleetcfg/releases/download/v<version>/fleetcfg-linux-x64 /usr/local/bin/fleetcfg`. Drop `deploy/agent/Dockerfile` and the workflow change.

**N7 · §5.3 · two details of `execve`.** (a) The .NET runtime sets SIGPIPE to ignored, and an ignored signal stays ignored across `exec`. Call `signal(SIGPIPE, SIG_DFL)` first, or the workload's pipelines behave differently. (b) `execvpe` does the `PATH` search, so the hand-written resolution can go.

**N8 · §4.2 · three gaps in the desktop-mode and restart-pending text.**
- `Environment.SetEnvironmentVariable(…, User)` broadcasts a settings change to every window and can take seconds. Write only when the stored value differs, and test that an unchanged value causes no write.
- Say how a desktop-mode host is detected: `t3 status --json` reports `service.installed: false` (plan-m0 Handoff).
- Say which process O5 times against. plan-m0 Task 12 now records it per mode (`t3Processes`). On navistudio it is `T3 Code (Beta).exe` under `%LOCALAPPDATA%\Programs\t3-code-desktop\`. That process was running with `--updated`, so the app's updater relaunches it, and a process started that way keeps the old environment. The note should say "quit T3 and open it again from the Start menu".

**N9 · §2.1 · the branch API path is hard-coded while the repo URL is a parameter.** With `FCFG_REPO` set, the code would still call `/api/v1/repos/grafex/agent-config/…`. Fix: build it as `{scheme}://{authority}/api/v1/repos{path}/branches/main`.

**N10 · §2.3 · two points on the task XML.** Write the temp file as UTF-16 with a matching declaration, which is the form S2 registers. `InstallTwiceLeavesOneJob` with a fake registrar proves only that `/F` is passed; rename it, and leave the real check to step 4.

**N11 · §4.1 · two tests don't test what their names say.** `WireNamesRoundTripWithExplicitSourceMetadata` round-trips a record through the serializer and passes without any endpoint. Keep it as a pin on the wire names only. For the fence, `TestServer` leaves `RemoteIpAddress` null, so "a synthetic connection peer" needs a mechanism. Fix: make the rule a pure function, `EdgeFence.Allows(IPAddress? peer, IPAddress? edge)`, and test that directly.

**N12 · §4.3 · small bundle points.** Add `health:` to `fleet.yaml` (for example `http: http://127.0.0.1:20491/healthz`), so Fleet checks the hub after each deploy. Add a `.dockerignore` (`bin`, `obj`, `.git`). Write `HubBundleTests` as text assertions, with no YAML package and no `docker` call in a unit test. O10 says "both GitHub repos", but only `Graf3x/fleetcfg` is on GitHub; `agent-config` is on Forgejo, where M1's secret scan is the guard.

**N13 · §2.4 step 3 · steps cannot be reused across workflows.** "Reuse the build and smoke steps from `ci.yml`" needs a mechanism. Fix: add `workflow_call:` with a `version` input to `ci.yml` and call it from `release.yml`, or copy the two jobs.

**N14 · format, all tasks.** For a reader with no context: step 2's "expect" lines describe behaviour, but the first failure in each task is a compile error, so say that. Step 5 says "stage the listed files"; write the `git add` line. `SyncResult` drops M1's `Message`, so the status page's errors column has no text; carry it, cut to 200 characters.
