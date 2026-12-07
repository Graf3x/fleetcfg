# Coordinator rulings on round-3 design issues

Each ruling resolves an issue raised in `plan-m1.md` ("Design issues") or `plan-m2-m5.md` ("Design issues"). Where a ruling changes the design, the design doc has been updated to match.

| # | Issue | Ruling |
|---|---|---|
| O1 | A target whose `when` becomes false | Keep M1's behaviour: files and merges stay in place, and their ownership record is kept. A skill that is no longer selected for this host is pruned (marked folders only). This sentence is now in the design. |
| O2 | The env rule rejects all literals | Allow a literal `env`/`headers` value if it passes the secret-like scan, so `NODE_ENV=production` is fine. Secret-like literals are still rejected. |
| O3 | `hub` is defined twice | The manifest's `hub` is authoritative, so moving the hub is a push. The binary compiles in only the config repo URL. `FCFG_HUB` and `FCFG_REPO` env vars override both, for tests. |
| O4 | `paths` frontmatter check | Skip it (YAGNI). |
| O5 | Restart-pending lasts one run | M4 owns this. The note persists while `service.env`'s mtime is newer than the T3 launcher process's start time. If the start time can't be read, show the note for 24 hours. |
| O6 | Backup retention | Skip for v1. |
| O7 | Enum casing in `state.json` and `/v1/sync` | Use camelCase strings now, in M1 (`unchanged`, `refused`, …), before any host writes state. |
| O8 | `IsPresent` vs `Resolve` | Accepted as written. The design now says the two differ on purpose. |
| O9 | `mcpServers.<name>` owned whole at any depth | Accepted. |
| O10 | The secret scan is a heuristic | Accepted. Also turn on GitHub secret-scanning push protection for `Graf3x/fleetcfg`, the only GitHub repo (`agent-config` is on Forgejo) (a one-time setting, listed in the M2 runbook). |
| O11 | `global.json` test runner | M0 scaffolding must set `"test": { "runner": "Microsoft.Testing.Platform" }`. |
| O12 | Reserved destination `~/.claude/CLAUDE.md` | Accepted as a one-off. |
| A1 | Crash between the two renames | Accept the risk. Recovery is to re-run the install line (through `delegate_task` on remote hosts). No stable launcher, because that is the watchdog again. `install` must repair a missing `bin/fleetcfg` from `.prev` or by downloading again. |
| A2 | Sync contract fields | Adopt astra's section 4.1: request `names`, and add the optional desired commit/version fields. A row shows `stale`/`unknown` when the host can't prove HEAD. |
| A3 | Observable time boundaries | Accepted. Acceptance tests record tick start, apply completion and render time. |
| A4 | Who owns the container pin | Containers follow their image. `exec` never self-updates; it reports a pin mismatch as a note. |

## Rulings on the design issues in plan-m0.md

| # | Issue | Ruling |
|---|---|---|
| F1 | S4 runs only as Fleet containers | Accepted. Record glibc for the container image only. |
| F2 | Internal names aren't in public DNS | The design now says containers must use their host's resolver (Docker's default), and S3 verifies this on a Linux host. |
| F3 | `debian:12-slim` lacks libssl3 and CA certs | The documented Dockerfile snippet installs `libssl3 ca-certificates`. The M5 acceptance image is `debian:12-slim` plus those two packages. |
| F4 | Which Fleet host runs the hub | Pin the hub to `mini`, the same host S1 tests. |
| F5 | NaviStudio has no launcher that reads `service.env` | DEPENDS ON S5. If desktop T3 never reads `service.env`, then on desktop-mode hosts fleetcfg also sets the exported names as user environment variables (`Environment.SetEnvironmentVariable(…, User)`) and reports `t3: restart pending`. That is acceptable because the tailnet is the boundary and these are single-user machines. Service-mode hosts keep using `service.env` only. |
| F6 | `dotnet test` form in plan-m2-m5 | Fix it in plan-m2-m5: use `dotnet test --project tests/Fleetcfg.Tests …`. |
| F7 | Spike time leaves out waits on the owner | Accepted. M0 is planned to take a day. |
| F8 | The public repo carries internal addresses | The owner chose to scrub addresses only: before the first push to GitHub, replace IPs and LAN ranges in docs with placeholders (`<nas-lan-ip>`, `<lan-a>/24`, `<tailnet-ip>`). Hostnames and `*.int.graf3x.com` names stay. M0 Task 3 gains a scrub step, and CI adds a check that fails if a private IPv4 literal appears under `docs/`. |

## Round-5 rulings (from the round-4 reviews)

| # | Issue | Ruling |
|---|---|---|
| R1 | `oauth.clientSecret` literal (opus) | It stays reference-only. The design now says the literal allowance covers `env` and `headers` only. |
| R2 | Hub build context (fable B1) | `release.yml` builds and pushes `ghcr.io/graf3x/fleetcfg-hub:<version>` (public). `deploy/hub/compose.yaml` uses `image:`, not `build:`. One pipeline, and no Fleet build from source. |
| R3 | The revert counts config errors (fable B7) | The 3-failure revert counts only *binary* failures: a crash, an unhandled exception, or a time-limit kill (exit codes ≥ 70, defined in M1's exit-code table). Config, network and hub errors never trigger a revert. |
| R4 | Windows tests never run in CI (fable B8) | M0's CI test job runs on both `ubuntu-latest` and `windows-latest`. |
| R5 | F5 fallback and updater-relaunched T3 (fable issue 9) | Accepted as a limitation. On desktop-mode hosts the pending note says "quit and start T3 Code from the Start menu". S5 records whether an updater relaunch keeps the old environment. |
| R6 | astra's M1 review was written against the pre-edit version | Opus checks each finding against the current file. Fix the ones that still apply, and mark the rest "already fixed" with a reason. |
| R7 | Task Scheduler's time limit doesn't kill child processes (S2 measured this on navistudio) | Option (a): the design no longer claims a tree kill. Every child the agent starts has its own timeout, enforced with `Process.Kill(entireProcessTree: true)`. A child outlives its run only if the agent itself hangs mid-command. A kill-on-close Job Object is deferred until stray processes are actually seen. |

## Rulings on astra's M1 code review (`d05806e`)

| # | Finding | Ruling |
|---|---|---|
| R8 | 1. A refused replacement deletes the working file | Fix. Validate the new target first; delete the old one and move ownership only once the new one is ready. Dry-run and apply must report the same result. |
| R8 | 2. A skipped file and an active merge own the same path | Fix. The collision check also covers ownership records kept under O1. A new owner of a retained path is `refused`, so nothing is deleted. |
| R8 | 3. A file inside a managed skill folder | Fix. The planner refuses targets whose destination is an ancestor or descendant of another target's or a retained record's destination. |
| R8 | 4. Containment is checked on paths, not after following links | Deferred. Single user, and fleetcfg only removes what it created itself. Revisit if a junctioned config folder is ever reported. |
| R8 | 5. A skill backup drops links and empty folders | Fix. On takeover, move the existing folder into the backup intact with `Directory.Move` instead of copying it. |
| R8 | 6. An atomic write can loosen file permissions | Fix on Linux and macOS only: the temp file gets the target's `UnixFileMode` (`0600` for a new file that may hold secrets). Windows keeps the profile's inherited ACLs. |
| R8 | 7. Nested hand-written values get reformatted | Change the design, not the code. Only top-level siblings are byte-identical; nested siblings keep their values but may be reformatted. The M1 acceptance wording is updated to match. |
| R8 | 8. A duplicate property or an empty member name exits 70 | Fix. Both are config errors (exit below 70, never a strike under R3). Validate the fragments before any write so no write happens without a ledger entry. Reject empty member names rather than supporting `/`. |
| R8 | 9. A malformed `state.json` record crashes the run or picks the wrong removal | Fix, minimally. On load, drop any record that is invalid (bad id or kind, null leaf, unsafe destination) and note it. A dropped record has no authority to prune. |
| R8 | 10. The T3 validator accepts a non-string arg and interpolated `clientSecret` | Fix. Every arg must be a string, and `oauth.clientSecret` must be exactly one `${NAME}` reference (R1). Headers keep interpolation. |
| R8 | 11. The tool probe treats a failed launch as success | Deferred to M5, where ensures first use the resolver. |

## Rulings on astra's re-check of the R8 fixes (`37dc1de`)

From here on, a review finding is BLOCKING only if a realistic config, or a realistic failure such as a locked file or a crash, makes it do one of three things: lose or corrupt user data, put a config error in the binary-failure exit class, or leave the host silently out of sync. Everything else is a NIT.

| # | Finding | Ruling |
|---|---|---|
| R9a | Per-OS declarations sharing one id (`file:~/x` for both Windows and Linux) refuse their own updates | Fix. This is a normal pattern. An id is retained only when none of its declarations applies on this host. |
| R9b | A skipped declaration releases the old owner | Fix. Only the declaration that applies can hand the destination over, and the old owner is released only on `created`, `updated` or `unchanged`. |
| R9c | An empty `{}` merge replacing a plain-text file reports `unchanged` | NIT, deferred. Contrived, nothing is lost, and the next run reports `refused`. |
| R9d | A failed skill takeover leaves the live path empty | Fix. Stage the replacement before moving the old folder, and move the backup back if the final rename fails. |
| R9e | Replacing a T3 merge with a file loses the restart signal | Fix, simply. Any successful write that changes the bytes of T3's `settings.json` sets `t3: restart pending`, whatever kind of target made it. |
| R9f | An empty member name inside an array element is accepted | Fix. Member-name validation goes through arrays and wholly owned objects. |
| R9g | One bad leaf (`[42]`) throws away the whole ledger | Fix. Read records one at a time and drop only the bad one. |
| R9h | `"clientSecret": null` is accepted | Fix. A clientSecret that is present must be exactly one reference. |

## Rulings on astra's final M1 re-check (`d36d0a8`)

All seven R9 fixes were confirmed: each original reproduction now passes, and each proving test fails when its fix is reverted. **M1 is accepted.**

| # | Finding | Ruling |
|---|---|---|
| R10a | `state.json` is locked during a file-to-merge handover, the user hand-edits the file, then a retry rebuilds from `{}` | Deferred (NIT). This needs three rare things together: a handover commit, a failed ledger save, and a hand edit in between. Revisit if it's ever seen. |
| R10b | A duplicate field inside one ledger record empties the ledger | Deferred (NIT). Only fleetcfg writes `state.json`, so this can only come from hand corruption, and the worst outcome is one stale managed key. |

## Spike results that M2 can already use

- **S2 (main phase, three hosts):** the detached-console manifest is windowless on every host, so M2 ships **one** console exe and no `fleetcfgw` twin. Rename-swap of the running exe works. M3 must not delete `.prev` in the same run that created it. The time limit doesn't kill children (R7), so 2.3 needs no Job Object.
- **S1 (steps 1–5):** the fence works, and `FCFG_EDGE_ADDR` is the NAS's address on mini's LAN (the literal is in `local/addresses.md`). The rotation result is still pending.

## Rulings on fable's M2 review (`75c2626`)

| # | Finding | Ruling |
|---|---|---|
| R11a | BLOCKING: during an outage, a host with one standing refused target falls back to `LastGoodSha`. That rolls managed files back to an older commit while the run reports exit 0. | Fix. Fall back to the snapshot the ledger was last applied from (`state.Commit`), if it is cached. Use `LastGoodSha` only when it isn't. A host that has never been fully OK still uses its cached applied snapshot. |
| R11b | NIT 1 promoted (silent drift): on a warm host, a commit whose archive is rejected (a symlink, a name Windows can't use) stays "stale" with exit 0 and no reason. | Fix. Keep the reason and the head SHA in status, and exit 6 (fetch class, below 70). Keep applying the snapshot from R11a. |
| R11c | NIT 4 promoted (one-liner idempotency): `fleetcfg install` returns Busy at once while a scheduled run is in progress. | Fix. `install` waits up to 30 s for the run lock, the same as the scripts. |
| R11d | NIT 3: extracted files aren't flushed before the snapshot is published. | Fix, because it's cheap: `Flush(true)` each extracted file before `Directory.Move`. Prune `.stage-*`/`.install-*` folders older than one hour. |
| — | NIT 2 (linger hint), NIT 5 (CI doesn't run the scripts' update path) | Skip. |

## Rulings on opus's M3 review (`8644504`)

| # | Finding | Ruling |
|---|---|---|
| R12a | BLOCKING: a pin that fails or can't be reached stops all config sync, and after a revert the restored binary never syncs again | Fix. A `ReleaseException` from `Prepare` records the note and still runs `ApplySnapshot` with the current binary. The schema gate still stops a schema that's too new. If the update failed, the run exits 7 even when the apply succeeded. |
| R12b | BLOCKING: transient or config-caused candidate failures blacklist a good release, and a launch failure counts as a binary failure | Fix. Set `FailedPin` only for a checksum mismatch, or a selftest exit ≥70 from a process that actually started. Selftest exits 1–69 mean "retry next run". `BoundedProcess` reports a launch failure separately (IOException), not as 70. A launch failure at selftest means retry. At trial, swap back with no strike and no `FailedPin`. |
| R12c | NIT 3: a dropped download's plain IOException escapes `Prepare` with exit 5 and no note | Fix, it's cheap: wrap it as a retryable `ReleaseException`. |
| R12d | NIT 1: the trial limit is a fixed 2 minutes | Deferred to M5. Revisit when ensures run inside the trial; hub sync in M4 is fast. |
| — | NIT 2 (the install scripts fetch `releases/latest`), NIT 4 (leftover `.retired`/`.older` files) | Skip. Releases are only marked latest after CI passes, and the first run moves the host to the pin anyway. |

## Rulings on fable's M4 review (`6cf07bb`)

| # | Finding | Ruling |
|---|---|---|
| R13a | BLOCKING B1: when the hub omits a requested name, the secret is silently revoked and the row stays green | Fix. This supersedes plan 4.2's revoke-on-omission. When a valid reply lacks a requested name, the agent keeps the existing assignment and adds `secret delivery failed: NAME` to pending and to RunNote. It revokes a name only when the plan no longer references it. The hub records which requested names it could not serve and paints that row red on the same post. |
| R13b | BLOCKING B2: on the first Fleet deploy the hub crash-loops because `./data` isn't writable by UID 1654 | Fix the simplest way: remove `USER $APP_UID` from the hub Dockerfile so the container runs as root. Container root on a tailnet-only box is acceptable. Add a fresh bind mount to the CI hub smoke test and remove the chown step from the runbook. |
| R13c | BLOCKING B3: a renamed or retired host stays red for ever | Fix. Drop rows not seen for 7 days, both at load and on each `Receive`. |
| R13d | BLOCKING B4: after a hub restart, a stale `hub unavailable` note is replayed and paints the row red | Fix. The agent doesn't replay that note: a post that arrives proves the hub is up. |
| R13e | NIT 1: an unknown charset in a 200 reply exits 70 | Promoted, because it's class (b). `HubClient.Sync` maps any exception to the hub-unavailable path (below 70). |
| R13f | NIT 5: a zero-length or corrupt `status.json` crash-loops the hub | Promoted, because a power loss on mini makes it realistic. Treat an unreadable file as empty, keep the bad copy as `status.json.bad`, and fsync on save. |
| R13g | NIT 2: `publish` doesn't depend on `hub-image` | Fix, it's cheap. The release only publishes once the hub image is built and pushed. |
| — | NITs 3 and 4, and the remaining NIT 5 items | Skip for now. |

## Rulings on the M5 implementation (`fbc977d`)

| # | Item | Ruling |
|---|---|---|
| R14a | Deviation 2: `exec` doesn't start the workload when apply exits 1, so a transient plugin-install failure keeps a container from starting | Override it. `exec` always starts the workload once the apply attempt is over, whatever the apply result was, including an unexpected exception. It prints a one-line warning to stderr for any result other than ok. Problems show up in status and on the hub, never as a container that won't start. |
| R14b | Deviation 3: an unresolved tool is `skipped`, and a resolved tool that can't launch is `failed` (below 70) | Accepted. |
| R14c | The S5 seam for plugin install and marketplace add | Accepted. The real manifest declares no Codex marketplace ensure until S5 confirms the forms. |

## Rulings on astra's M5 review (`fbc977d`)

| # | Finding | Ruling |
|---|---|---|
| R15-1 | An ensure's worker outlives its deadline after the wrapper exits while still holding the pipes | Deferred, in line with R7. The run itself is bounded. A daemonizing child is left as a stray, and a Job Object or process group comes only if strays are actually seen. |
| R15-2 | PID 1 ignores SIGTERM during the apply before handoff | Fix. `exec` registers SIGTERM/SIGINT (`PosixSignalRegistration`) from the start. A stop before handoff cancels preparation and exits 143 without starting the workload. Once handoff happens, the workload owns signals as it does today. |
| R15-3 | A version probe reads the workload's stdin | Fix. Redirect and close stdin for every probe. |
| R15-4 | `exec` writes its preparation output to stdout | Fix. In `exec`, all fleetcfg output goes to stderr. |
| R15-5 | stderr is merged into presence checks | Fix. Presence checks and plugin JSON read stdout only. |
| R15-6 | An ensure that doesn't apply suppresses one that does | Fix, same principle as R9a. Evaluate `when` before deduplicating. |
| R15-7 | A malformed `extraKnownMarketplaces` entry exits 70 | Fix. Validate the type and report it as a config error, below 70. |
| R15-8 | An empty program token in `check`/`run` exits 70 | Fix. Reject it during manifest validation. |
| R15-9 | A one-shot container never reports its ensure results to the hub | Fix. After apply and before handoff, `exec` sends one more status-only POST with a 5-second limit. Failure is ignored. |
| R15-10 | `execvpe` falls back to the shell on ENOEXEC | Deferred. The workload is the container's own command, and this matches how shells behave. |
| R15-11 | NIT: a `1200h` timeout exits 70 | Promoted because it falls into exit class (b). Cap ensure timeouts at 1h during validation. |
