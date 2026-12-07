# M0 spike results

Five spikes run before any fleetcfg code depends on their answers. The runbook is `docs/council/plan-m0.md`. Fill each table as its task runs. "n/a" is a valid entry; an empty cell means the check has not run.

This file is public. Write every private address as a placeholder (`<nas-lan-ip>`, `<mini-lan-ip>`, `<nas-tailnet-ip>`, `<mini-tailnet-ip>`, `<docker-gateway>`, `<edge-addr>`, `<navistudio-lan-ip>`), and put the literal value in `local/addresses.md`, which git ignores. CI fails on a private IPv4 address anywhere under `docs/`.

## Decisions

Filled in last (plan-m0 Task 13). One sentence per row, stated as a fact.

| Decision | From | Result |
|---|---|---|
| `FCFG_EDGE_ADDR` | S1 | `<edge-addr>`: the NAS's address on mini's LAN. The fence works (2026-12-06). |
| What delivers a rotated key to a running app | S1 |  |
| Windowless approach on Windows | S2 |  |
| Does the task time limit kill child processes | S2 |  |
| Rename-swap of a running exe | S2 |  |
| Workers start the task by themselves after a reboot | S2 |  |
| Containers reach the internal names unaided | S3 |  |
| `linux-arm64` build needed now | S4 |  |
| `mcpServers` change needs a T3 restart | S5 |  |
| `service.env` change needs a T3 restart | S5 |  |
| Process whose start time means "T3 has restarted" (ruling O5) | S5 |  |
| Desktop T3 resolves `${NAME}` from `service.env` (ruling F5) | S5 |  |
| Desktop T3 resolves `${NAME}` from the user environment after a relaunch (F5 fallback) | S5 |  |
| An updater relaunch of desktop T3 keeps the old environment (ruling R5) | S5 |  |
| Plugin commands are safe to run from a task | S5 |  |

## Design changes

One line per sentence of the design that a result changed, with the spike that changed it. "None" if none.

## Measured before the spikes (navistudio, 2026-12-06)

- `*.int.graf3x.com` resolves to `<nas-tailnet-ip>`, the NAS's tailnet address. Caddy answers there on 443 only. Port 80 is closed. The NAS's LAN address `<nas-lan-ip>:443` refuses the same name.
- The internal names are not in public DNS (NXDOMAIN from 1.1.1.1 and 8.8.8.8).
- Raw Fleet ports are closed over the tailnet (mini:20100, mini:20440, nas:20002) and open on the LAN (`<nas-lan-ip>:20002`).
- fleet-mini's direct address is `<mini-lan-ip>`, on `<lan-b>/24`; its tailnet address is `<mini-tailnet-ip>`. The NAS is on `<lan-a>/24`.
- Forgejo is 15.0.11 and answers anonymous API calls. `grafex` is a user, not an organisation.
- A plain Docker Desktop container on navistudio resolves and reaches `git.int.graf3x.com` over HTTPS.
- Windows AOT: builds with SDK 10.0.115 once `vswhere.exe` is on `PATH`. `<ApplicationManifest>` is embedded in the native exe.
- Linux AOT: builds in `debian:12` with SDK 10.0.404 and glibc 2.36. The agent skeleton is 1.8 MB and links only libc and libm. The probe is 6.6 MB.
- Bare `debian:12-slim` has no libssl3: the process aborts at its first HTTPS call with "No usable version of libssl was found". No exception reaches the program.
- A GitHub archive starts with a `pax_global_header` entry, which `TarReader` reports with type `GlobalExtendedAttributes`.
- S2's `main` phase on navistudio (build 26200): three tasks registered without elevation; the control had a console and both windowless candidates had none; the 2-minute limit ended a hung run and the next run started by itself. The hung run's child process outlived the limit: Task Scheduler ended the process, not its tree. No one was watching the screen.
- Rename-swap on navistudio: overwrite of a running exe refused; rename allowed; the new file at the old name ran; the old process finished; deleting the renamed old file while it ran was refused.
- xUnit v3 on the .NET 10 SDK needs `"test": { "runner": "Microsoft.Testing.Platform" }` in `global.json`.
- `claude plugin list --json`, `claude plugin marketplace list` and `codex plugin marketplace list` exit 0 with standard input closed (run directly, not from a task).
- T3 on navistudio runs inside the desktop app: `t3 status --json` reports `service.installed: false`, `settings.json` has no `mcpServers` key, and `~/.t3/service.env` does not exist.

## S1 · Edge fence and key rotation

Echo app `fcfg-echo` on Fleet host `mini`, port 20900. Steps 1–5 ran on 2026-12-06. The rotation (step 6) waits for the owner to approve the canary key.

The forwarding headers were the same in every edge request: `X-Forwarded-For: <docker-gateway>`, `X-Forwarded-Proto: https`, `X-Forwarded-Host: fcfg-echo.int.graf3x.com`, `Via: 1.1 Caddy`, `Host: fcfg-echo.int.graf3x.com`.

| Request | From | `remote_addr` | Forwarding headers seen |
|---|---|---|---|
| A: `https://fcfg-echo.int.graf3x.com/` (run 1) | navistudio | `<edge-addr>` | the five above |
| A (run 2) | navistudio | `<edge-addr>` | the same |
| A (run 3) | navistudio | `<edge-addr>` | the same |
| A | lainskylake | `<edge-addr>` | the same |
| A, after `restart_app` | navistudio | `<edge-addr>` | the same (`container_started` changed) |
| B: `http://<mini-lan-ip>:20900/` | navistudio | `<navistudio-lan-ip>` | none (`Host: <mini-lan-ip>:20900`) |
| B with a forged `X-Forwarded-For` | navistudio | `<navistudio-lan-ip>` | `X-Forwarded-For` exactly as the client sent it |
| C: `http://<mini-tailnet-ip>:20900/` | navistudio | no connection (`000`) | n/a |

Fence result: **works, with E = `<edge-addr>`.** Every edge request had that one `remote_addr`, the raw-port request had a different one, and a forged header did not change it.

- `<edge-addr>` is the NAS's own address on mini's LAN (`<lan-b>/24`). Forgejo answers on port 443 at that address, so it is the machine that runs the edge. The edge reaches mini's raw port over that LAN.
- `<navistudio-lan-ip>` is navistudio's own address on `<lan-a>/24`: a raw-port request arrives with the caller's real LAN address.
- `X-Forwarded-For` is useless to the hub. Through the edge it is always `<docker-gateway>`, a Docker bridge address on the NAS, whichever host called. On the raw port it is whatever the client sends. The hub cannot learn the calling host's address from any header; it has only the host name in the request body.
- `<edge-addr>` is an ordinary LAN address of the NAS. If it changes, a fenced hub refuses every request until `FCFG_EDGE_ADDR` is updated. Give it a fixed lease before M4.
- Seen in passing: from navistudio the edge also answers on `<edge-addr>:443` (Forgejo's API replied there for `git.int.graf3x.com`). The earlier measurement said the NAS refuses that name on its `<lan-a>/24` address; on its `<lan-b>/24` address it does not. Not tested from a machine that is off the tailnet.

| Rotation step | `sha256_8` | `container_started` |
|---|---|---|
| 0. Key requested, not approved (2026-12-06) | `"set": false` | 2026-12-07T02:23:59Z |
| 1. Before | | |
| 2. Owner set a new value, no other action | | |
| 3. After `restart_app` | | |
| 4. After `deploy_app` (only if step 3 did not change it) | | |

A new value for a Fleet key reaches a running app after:

Bundle changes Fleet required, if any: none. The bundle in `spikes/s1/` deployed as written, with the key request still open (the variable is empty until the owner approves).

## S2 · Scheduled task instead of a daemon

| Check | navistudio | lainskylake | minisserver |
|---|---|---|---|
| `windows` | | | |
| `manifestPolicySupported` | | | |
| `elevated` | | | |
| `autoAdminLogon` | | | |
| `register` (three exit codes) | | | |
| `runs.console` count / attached | | | |
| `runs.detached` count / attached | | | |
| `runs.winexe` count / attached | | | |
| Windows seen on screen | | not watched | not watched |
| `hang.detached` `hangStarted` / `nextTickAt` | | | |
| `hang.detached` parent before / after, child after | | | |
| `hang.winexe` `hangStarted` / `nextTickAt` | | | |
| `hang.winexe` parent before / after, child after | | | |
| `lastResultAfterKill` | | | |
| `nextTickRanAfterKill` | | | |
| `rename.overwriteRunningExe` | | | |
| `rename.renameWhileRunning` | | | |
| `rename.deletePrevWhileRunning` | | | |
| `rename.newBinaryRanAfterSwap` / `oldProcessFinished` | | | |
| `firstRunAfterBoot` (seconds, per variant) | not rebooted | | |

## S3 · Bootstrap with no credentials

| Place | Branch API | Tarball | Release asset | Checksum | Notes (`gitOnPath`, `resolv.conf`) |
|---|---|---|---|---|---|
| navistudio | | | | | |
| lainskylake | | | | | |
| minisserver | | | | | |
| Container on navistudio (Docker Desktop) | | | | n/a | |
| Container on fleet-mini (`fcfg-probe-mini`) | | | | n/a | |
| Container on grafexnas (`fcfg-probe-nas`) | | | | n/a | |

Bundle changes Fleet required, if any:

## S4 · AOT baseline

| Place | Probe result | OS / kernel | Architecture | glibc |
|---|---|---|---|---|
| navistudio | | | | n/a |
| lainskylake | | | | n/a |
| minisserver | | | | n/a |
| Container on navistudio | | | | |
| Container on fleet-mini | | | | |
| Container on grafexnas | | | | |

- SDK version in CI:
- Probe size, win-x64 / linux-x64:
- Tar entry types Forgejo sends besides files and directories:
- Output on bare `debian:12-slim` (no libssl3):

## S5 · T3 reload and plugin commands

The `mcpServers` entry exactly as T3's settings screen wrote it:

```json
```

| Question | navistudio (desktop app) | lainskylake (service) |
|---|---|---|
| T3 process to time against (`t3Processes`: name, path) | | |
| `spike=` with `FCFG_SPIKE` unset | | |
| New marker reaches a new thread without a restart | | |
| T3 rewrote `settings.json` after the edit / marker survived | | |
| `service.env` value seen: new thread, no restart | | |
| `service.env` value seen: after a T3 restart | | |
| Second value seen: new thread, no restart | | |
| Second value seen: after a T3 restart | | |
| T3 kept an entry written by file (not through the screen) | n/a | |
| F5 fallback: user variable seen, new thread, no restart | | n/a |
| F5 fallback: user variable seen, after a relaunch from the Start menu | | n/a |
| R5: updater canary set on (date); T3 root process `started=` at that time | | n/a |
| R5: canary visible after an updater relaunch (yes / no / still open) | | n/a |

F5 answer. Desktop T3 on navistudio resolves `${NAME}` from `service.env` (yes / no):

| Command (from a scheduled task, input closed) | navistudio exit / s | minisserver exit / s |
|---|---|---|
| `claude plugin list --json` | | |
| `claude plugin marketplace list` | | |
| `claude plugin marketplace add anthropics/claude-plugins-official` | | |
| `claude plugin install frontend-design@claude-plugins-official --scope user` (first) | | |
| the same (second) | | |
| `codex plugin marketplace list` | | |
| `codex plugin marketplace add cursor/plugins` (first) | | |
| the same (second) | | |

One full entry of `claude plugin list --json`:

```json
```

Full output of `codex plugin marketplace list`:

```text
```
