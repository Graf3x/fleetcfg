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
