# Review of `plan-m0.md` (opus, round 4)

I reviewed `plan-m0.md` as it stood at 15:58 on 2026-12-06, against the design, `DECISIONS.md` and `plan-m1.md`. I took the scaffold (Tasks 1–2) exactly as written and replayed all of M1 on top of it:
- M0's `Directory.Build.props`, both project files, `BuildInfo.cs`, `Program.cs` and `BuildInfoTests.cs`, unchanged, plus only the three settings M1 Task 0 adds;
- all 150 tests pass on Windows and in `mcr.microsoft.com/dotnet/sdk:10.0`;
- both AOT binaries publish with no warnings and print `0.0.0-dev`.

**The scaffold is sound.** The findings below are about the spike runbook. There are 2 blocking findings and 7 nits.

## BLOCKING

**B1. S2's "next tick recovers" check will usually report a false failure.**
- *Where:* Task 7, `s2-windows.ps1`, the hang test (the lines after `$hangStart`); the result is used in Task 10's pass table.
- *Problem:* `mode.txt` stays `hang` until `T0+270`, but the tasks fire every minute. Walk through the timings:
  1. The first hang starts at `a`, somewhere in `(T0, T0+60]`, and is killed at about `a+120`.
  2. A *second* hang instance starts at `a+180`, or at `a+120` if it wins the race with the kill. Either way that is before `T0+270`, so it reads `hang` too. It runs until about `a+300`.
  3. Under `IgnoreNew`, the first `ok` run then lands at about `a+360`. That's after the check at `T0+370` whenever `a > T0+10`, so `nextTickRanAfterKill` comes out `false` even though Task Scheduler behaved correctly.
- *Side effect:* the second hang instance also spawns a second child that nobody tracks.
- *Fix:* write `ok` to `mode.txt` right after recording the pids (at `T0+90`). The first hang instance has already read its mode, so the next instance after the kill runs `ok`.
  - Keep the 180 s wait, then compute `nextTickRanAfterKill` as "a `mode=ok` line later than the parent's kill time", using the first log line after `parentAliveAfterLimit` turns `false`.
  - Drop the extra 100 s wait.

**B2. S5 doesn't test the fallback that F5 depends on.**
- *Where:* Task 12 Part A, step 6. Also `s5-t3.ps1`.
- *Problem:* DECISIONS F5 says that if desktop T3 never reads `service.env`, fleetcfg sets the exported names as *user environment variables*, and the value applies when T3 is next relaunched. Rows 1–4 answer whether desktop T3 reads `service.env`, but nothing checks whether desktop T3 resolves `${FCFG_SPIKE}` from its own process environment after a relaunch. If it doesn't, M4 builds a fallback that does nothing. ROUND4 asks for S5 to answer F5 explicitly.
- *Fix:* add two rows.
  - **Row 5:** `[Environment]::SetEnvironmentVariable('FCFG_SPIKE','three','User')`, without touching `service.env`. The owner quits T3, then reopens it from the Start menu, not from an already-open terminal, so the new process inherits the updated user environment. Then open a new thread and record `spike=`.
  - **Row 6:** the same with `four`, and no relaunch. This records whether the new value needs a relaunch.
  - Have `-Action remove` also clear the user variable, and add a Decisions row "Desktop T3 resolves `${NAME}` from the user environment after a relaunch" (S5).

## NIT

**N1. The fake MCP server hangs every new session that starts it.**
- *Where:* Task 12 step 2, and the brief texts D1–D3.
- *Problem:* the server is `…; [Console]::In.ReadToEnd()`. It never answers MCP `initialize`, so each new T3 thread on navistudio, and each delegate session on lainskylake, waits out the MCP startup timeout. On lainskylake that delegate channel is the *only* way into the host for the rest of S5.
- *Fix:* end the one-liner with `exit 0` instead of reading stdin. The log line is written at spawn, which is all the spike measures, and an exiting server fails fast instead of stalling the session.

**N2. `s5-t3.ps1` rewrites T3's whole `settings.json`.**
- *Where:* Task 7, `s5-t3.ps1`, the `add` and `remove` actions, which go through `ConvertFrom-Json`/`ConvertTo-Json` in Windows PowerShell 5.1 (`powershell.exe`).
- *Problem:* every rewrite reformats the file, `\u`-escapes characters such as `<`, `>` and `'`, and normalises numbers. Part A step 7 does this to the owner's real navistudio settings. There is a backup, but a diff of T3's file is useless afterwards, and the D3 check ("did T3 rewrite the file?") has to compare against PowerShell's formatting, not T3's.
- *Fix:* say this in the step text, and in D3 compare parsed content, not hashes. Alternatively, write the entry with the same text-replace approach the `marker` action already uses.

**N3. The S2 background run may not survive the delegate command.**
- *Where:* Task 10 step 2.
- *Problem:* `Start-Process` is used from a delegate. Whether a child process outlives the agent's command depends on that agent's shell tool. If the tool kills the job tree, the 11-minute run dies silently and the 15-minute wait ends in "no result".
- *Fix:* `s5-plugins.ps1` already solves this by running itself as a one-off scheduled task. Reuse that pattern for `-Phase main`, which also matches the real deployment model.

**N4. The probe's tar code is the model for M2, but it doesn't contain directory entries.**
- *Where:* Task 6, `UnpackAsync`.
- *Problem:* file entries are checked against the destination root, but `Directory.CreateDirectory(Path.Combine(root, relative))` for directory entries is not, so `wrapper/../../x/` escapes. The Handoff tells M2 to follow this approach.
- *Fix:* apply the same `StartsWith(root)` check to directories and reject rooted names. Add one sentence to the Handoff that M2's unpacker must check containment for every entry type.

**N5. CI never runs the unit tests on Windows.**
- *Where:* Task 2, `ci.yml`, job `test`, which runs on `ubuntu-24.04` only.
- *Problem:* M1–M4 have Windows-only paths: the `.exe`/`.cmd` lookups for `PATH:name`, the rename-swap (M3), the `service.env` ACL (M4) and the scheduled-task XML (M2). Today these are verified only on navistudio.
- *Fix:* `strategy: { matrix: { os: [ubuntu-24.04, windows-latest] } }` on the `test` job. That's 3 lines, and it's the only matrix M1 needs.

**N6. `xunit.v3` isn't pinned.**
- *Where:* Task 1 step 3, `dotnet add tests/Fleetcfg.Tests package xunit.v3`.
- *Problem:* the command resolves to whatever is newest on the day it runs. Everything was verified with 4.0.4, and a major version could change the MTP setup.
- *Fix:* add `--version 4.0.4`. M1 Task 0 asks for the same.

**N7. The Decisions labels don't match, and the design-issues list is stale.**
- *Where:* the Decisions table that Task 4 writes into `docs/spikes.md`, and Task 13 step 1.
- *Problem:* the two tables name the same rows differently: "What delivers a rotated key…" against "Rotation step", and "`mcpServers` change needs a T3 restart" against "Settings change needs…". Design issues 1–6 are now settled by DECISIONS F1–F6, but the list still reads as open.
- *Fix:* use one set of labels, add the B2 row, and replace the design-issues list with "settled: see DECISIONS F1–F8". F8 is still waiting on the owner, and Task 3 step 1 already asks for it.

## Checked and fine

- **Scaffold matches M1 Task 0:** `global.json` with the MTP runner, `fleetcfg.slnx` holding only the two projects, the paths, `Version` in `Directory.Build.props`, and `InternalsVisibleTo`. M0's `BuildInfoTests.cs` keeps its own `using Xunit;`, and next to M1's global using that line builds with no warning under warnings-as-errors.
- **CI:** both AOT jobs publish to `out`, so `plan-m1.md` Task 18 now appends one `shell: bash` step to each, using `RUNNER_TEMP`.
- **Consistent with DECISIONS F1–F4 and F7:** the hub host is `mini` in the S1 bundle, `debian:12-slim` is a negative case only, the hosts' resolver is tested in S3, the spikes are planned to take a day, and S5 answers whether desktop T3 reads `service.env`.
- **No over-engineering in the scaffold.** The spike apparatus is big, but each part maps to one design question, and Task 13 deletes it.
