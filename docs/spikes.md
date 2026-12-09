# M0 spike results

Five spikes run before any fleetcfg code depends on their answers. The runbook is `docs/council/plan-m0.md`. Fill each table as its task runs. "n/a" is a valid entry; an empty cell means the check has not run.

This file is public. Write every private address as a placeholder (`<nas-lan-ip>`, `<mini-lan-ip>`, `<nas-tailnet-ip>`, `<mini-tailnet-ip>`, `<docker-gateway>`, `<docker-desktop-dns>`, `<edge-addr>`, `<navistudio-lan-ip>`), and put the literal value in `local/addresses.md`, which git ignores. CI fails on a private IPv4 address anywhere under `docs/`.

## Decisions

Filled in last (plan-m0 Task 13). One sentence per row, stated as a fact.

| Decision | From | Result |
|---|---|---|
| `FCFG_EDGE_ADDR` | S1 | `<edge-addr>`: the edge's address on mini's LAN. The fence works (2026-12-06). |
| What delivers a rotated key to a running app | S1 | Setting the key. Fleet redeploys every app the key is granted to as part of the set; no restart or redeploy by anyone else is needed. Seen on the `/keys` page; `fleet-key set` was not run. |
| Windowless approach on Windows | S2 | One console exe with the `consoleAllocationPolicy=detached` manifest. It had no console on all three hosts, and all three are on a build that supports the policy. The WinExe twin also works and is not needed. |
| Does the task time limit kill child processes | S2 | No, on all three hosts. Task Scheduler ends the task's own process only (ruling R7). |
| Rename-swap of a running exe | S2 | Works on all three hosts. Overwriting the running exe is refused, renaming it is allowed, and the new file runs while the old process finishes. Deleting the renamed file while it still runs is refused, so M3 must not delete `.prev` in the run that created it. |
| Workers start the task by themselves after a reboot | S2 |  |
| Containers reach the internal names unaided | S3 | Yes on fleet-mini and on Docker Desktop. **No on the NAS**: the name does not resolve there, and no address of the NAS leads a local container to the edge. Open: leave NAS containers out of v1, or fix the host. |
| `linux-arm64` build needed now | S4 | No. Both Linux hosts are `x86_64`. |
| `mcpServers` change needs a T3 restart | S5 |  |
| `service.env` change needs a T3 restart | S5 |  |
| Process whose start time means "T3 has restarted" (ruling O5) | S5 |  |
| Desktop T3 resolves `${NAME}` from `service.env` (ruling F5) | S5 |  |
| Desktop T3 resolves `${NAME}` from the user environment after a relaunch (F5 fallback) | S5 |  |
| An updater relaunch of desktop T3 keeps the old environment (ruling R5) | S5 |  |
| Plugin commands are safe to run from a task | S5 |  |

## Design changes

One line per sentence of the design that a result changed, with the spike that changed it. "None" if none.

- Hub section, "Rotation" (S1): "`fleet-key set`, then whichever Fleet action delivers the new value" becomes "set the key; Fleet redeploys the hub with the new value by itself". The M4 acceptance line loses "(and the restart or redeploy S1 identified)". Task 13 applies this to the design.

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

Echo app `fcfg-echo` on Fleet host `mini`, port 20900. Steps 1–5 ran on 2026-12-06. The owner approved the canary key on 2026-12-07 and set a new value on 2026-12-08 (step 6). The app was removed afterwards (step 7); the owner can delete the key `FCFG_CANARY`.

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

- `<edge-addr>` is an address on mini's LAN (`<lan-b>/24`), and Forgejo answers on port 443 there, so it belongs to whatever runs the edge. Which device that is was not established: on 2026-12-08 a container on the NAS had no route to it (see S3), and the network controller lists no client with that address. The edge reaches mini's raw port over that LAN.
- `<navistudio-lan-ip>` is navistudio's own address on `<lan-a>/24`: a raw-port request arrives with the caller's real LAN address.
- `X-Forwarded-For` is useless to the hub. Through the edge it is always `<docker-gateway>`, a Docker bridge address on the machine that runs the edge, whichever host called. On the raw port it is whatever the client sends. The hub cannot learn the calling host's address from any header; it has only the host name in the request body.
- `<edge-addr>` is an ordinary LAN address. If it changes, a fenced hub refuses every request until `FCFG_EDGE_ADDR` is updated. Give it a fixed lease before M4.
- Seen in passing: from navistudio the edge also answers on `<edge-addr>:443` (Forgejo's API replied there for `git.int.graf3x.com`). The earlier measurement said the NAS refuses that name on its `<lan-a>/24` address; at `<edge-addr>` it is served. Not tested from a machine that is off the tailnet.

| Rotation step | `sha256_8` | `container_started` |
|---|---|---|
| 0. Key requested, not approved (2026-12-06) | `"set": false` | 2026-12-07T02:23:59Z |
| 0a. Owner approved the request; app found stopped, then `start_app` (2026-12-08) | `b3a4bd1d` (set, 32 characters) | 2026-12-08T21:55:32Z |
| 1. Before (after a `deploy_app` that added a restart policy) | `b3a4bd1d` (set, 32 characters) | 2026-12-08T21:56:08Z |
| 2. Owner set a new value on the `/keys` page, no agent action | `8d1127c0` (set, 33 characters) | 2026-12-08T23:24:16Z |
| 3. After `restart_app` | not run: step 2 already changed it | n/a |
| 4. After `deploy_app` (only if step 3 did not change it) | not run | n/a |

A new value for a Fleet key reaches a running app after: **nothing more. Setting the key is the whole rotation.** Fleet redeploys every app the key is granted to as part of the set, and the app's container is created again with the new value.

The evidence is Fleet's own ops log, which records each step:

| Time (UTC) | Ops log entry | What the echo showed |
|---|---|---|
| 2026-12-07 04:37 | "owner key FCFG_CANARY generated and granted to fcfg-echo", "key FCFG_CANARY for fcfg-echo approved" | |
| 2026-12-07 04:38 | "deployed fcfg-echo holding owner keys FCFG_CANARY", with no deployer named | not read at the time; `b3a4bd1d` when read on 2026-12-08 |
| 2026-12-08 21:56 | "deployed fcfg-echo holding owner keys FCFG_CANARY", by the owner's account (the agent's `deploy_app` that added the restart policy) | `b3a4bd1d`, unchanged |
| 2026-12-08 23:24 | "owner key FCFG_CANARY set …; redeployed fcfg-echo" and, in the same second, "deployed fcfg-echo holding owner keys FCFG_CANARY", with no deployer named | `8d1127c0`, `container_started` 23:24:16Z |

- **Approving a requested key** makes Fleet deploy the app by itself, one minute later. Nobody else deployed it then.
- **Setting a new value** makes Fleet redeploy the app by itself. The owner saw "fcfg-echo: ok - redeployed" when setting the value, and the log shows exactly one deploy at that time, recorded as part of the set. So there was no second, separate redeploy to confuse the reading. Fleet's log shows the same pairing for another app's keys on 2026-12-07.
- **Not tested:** `fleet-key set` on the mini-PC. Both sets were made on the `/keys` page. The log wording ("set …; redeployed …") belongs to the set itself, so the command line very likely does the same, but nobody ran it here.
- **Not tested:** whether `restart_app` alone would deliver a new value. It never came to that, and nothing depends on it.
- **Cost of a rotation:** the app's container is replaced, so the hub is down for some seconds each time a key it holds is set. Agents get an error for that cycle and succeed on the next.
- The edge requests still arrived from `<edge-addr>` two days and one Docker restart on mini later.

Why the app was found stopped on 2026-12-08: its container had exited with code 137 about 36 hours earlier, and another app on mini showed "Up 36 hours" at the same moment. Docker on mini restarted then, and the spike's `compose.yaml` had no restart policy, so the echo stayed down until `start_app`. `deploy/hub/compose.yaml` already has `restart: unless-stopped`; keep it.

Bundle changes Fleet required, if any: none. The bundle in `spikes/s1/` deployed as written, with the key request still open (the variable is empty until the owner approves). The restart policy was added later, for the reason above; Fleet did not ask for it.

## S2 · Scheduled task instead of a daemon

The `main` phase ran on all three hosts on 2026-12-06, 18:22–18:31 PST, from the published `spike-m0` assets, started with `-Detach`. Times below are local time of day. The reboot and the `afterboot` phase have not run yet: the tasks are still registered on lainskylake and minisserver and fire once a minute until then. navistudio was cleaned up.

| Check | navistudio | lainskylake | minisserver |
|---|---|---|---|
| `windows` (the registry name says "Windows 10" on Windows 11) | Pro 25H2, build 26200.8875 | Enterprise 26H2, build 26300.10075 | Pro 25H2, build 26200.9974 |
| `manifestPolicySupported` | true | true | true |
| `elevated` | false | false | false |
| `autoAdminLogon` | `0` | not set | `1` |
| `register` (three exit codes) | 0, 0, 0 | 0, 0, 0 | 0, 0, 0 |
| `runs.console` count / attached / visible | 3 / 1 / False,True | 3 / 1 / False | 3 / 1 / False,True |
| `runs.detached` count / attached / visible | 3 / 0 / False | 3 / 0 / False | 3 / 0 / False |
| `runs.winexe` count / attached / visible | 3 / 0 / False | 3 / 0 / False | 3 / 0 / False |
| Windows seen on screen | not watched | not watched | not watched |
| `hang.detached` `hangStarted` / `nextTickAt` | 18:26:01 / 18:29:01 | 18:26:01 / 18:28:01 | 18:26:01 / 18:29:01 |
| `hang.detached` parent before / after, child after | true / false, child true | true / false, child true | true / false, child true |
| `hang.winexe` `hangStarted` / `nextTickAt` | 18:26:01 / 18:29:01 | 18:26:01 / 18:28:01 | 18:26:01 / 18:28:01 |
| `hang.winexe` parent before / after, child after | true / false, child true | true / false, child true | true / false, child true |
| `lastResultAfterKill` (detached / winexe) | 0 / 0 | 0 / 0 | 0 / 0 |
| `nextTickRanAfterKill` (detached / winexe) | true / true | true / true | true / true |
| `rename.overwriteRunningExe` | refused | refused | refused |
| `rename.renameWhileRunning` | ok | ok | ok |
| `rename.deletePrevWhileRunning` | refused | refused | refused |
| `rename.newBinaryRanAfterSwap` / `oldProcessFinished` | true / true | true / true | true / true |
| `firstRunAfterBoot` (seconds, per variant) | not rebooted | waiting for the reboot | waiting for the reboot |

What the table says:

- Every check passes on every host except "the limit kills the child". The hung run's child process outlived the 2-minute limit on all three hosts, for both windowless variants. Ruling R7 already covers this.
- The measure is valid on all three hosts: the control had a console (`attached` 1), and both candidates had none (`attached` 0, console handle `0x0`). Nobody watched a screen. On navistudio and minisserver the control's own console window reported itself visible in at least one run; on lainskylake it never did.
- After the limit ended the hung run, the next normal run started two or three minutes after the hung one began. Which of the two depends on where the kill falls against the one-minute schedule.
- `lastResultAfterKill` is 0 because a normal run had already finished by the time it was read. It says nothing about the kill.
- Step 3 of the runbook (the S5 briefs D1–D3 on lainskylake before its reboot) was not run. It needs the owner's T3 steps from Task 12 Part A first. S5 will ask for its own T3 restart on lainskylake.

## S3 · Bootstrap with no credentials

Ran on 2026-12-08 against `grafex/agent-config` at commit `6d60d002` and the `spike-m0` prerelease. No token, no git and no tailnet setup inside any container.

| Place | Branch API | Tarball | Release asset | Checksum | Notes (`gitOnPath`, `resolv.conf`) |
|---|---|---|---|---|---|
| navistudio | ok | ok (449 bytes, 3 entries, manifest present) | ok | ok | git on PATH |
| lainskylake | ok | ok (449 bytes, 3 entries, manifest present) | ok | ok | git on PATH |
| minisserver | unreachable on 2026-12-08 | | | | to be rerun |
| Container on navistudio (Docker Desktop) | ok | ok | ok | n/a | `CHECK pass`. `nameserver <docker-desktop-dns>`, Docker Desktop's own resolver |
| Container on fleet-mini (`fcfg-probe-mini`) | ok | ok | ok | n/a | `CHECK pass`. `nameserver 127.0.0.11`, which forwards to the host's resolver; search domain is the tailnet's |
| Container on grafexnas (`fcfg-probe-nas`) | **FAIL**: name not found | not reached | ok | n/a | `CHECK fail (3)`. `nameserver 127.0.0.11 \| options ndots:0` |

Bundle changes Fleet required, if any: none. Both bundles deployed as written. Fleet also accepted `dns:` and `extra_hosts:` in `compose.yaml` during the tests below.

**Result: pass everywhere that ran, except containers on the NAS.** A container on the NAS reaches GitHub but not `git.int.graf3x.com`. Three attempts, all from a Fleet container on the NAS:

| Attempt | What happened |
|---|---|
| Docker's default resolver (the design's assumption) | The name does not resolve (NXDOMAIN). The NAS's own resolver does not know `*.int.graf3x.com`. |
| `dns: [100.100.100.100]` | The name resolves to `<nas-tailnet-ip>`, but port 443 there answers with the NAS's own web server (`Server: nginx`, a certificate for another name, 404), not the edge. |
| `extra_hosts` pointing the name at `<edge-addr>` | "No route to host". |

From a NAS container, port 443 on `<nas-lan-ip>` and on the Docker gateway also reach that same nginx. So no address tried from there leads to the edge, and no compose option fixes it. Everything a container on the NAS would need sits behind the edge: the config repo and the hub.

What this means:

- The design's sentence "Containers must use their host's DNS resolver (Docker's default)" holds on mini and on Docker Desktop. It is not enough on the NAS.
- `fleetcfg exec` in a container on the NAS cannot fetch config or reach the hub today. That needs a decision before M5's acceptance test names the NAS: either leave the NAS out of container support in v1, or fix the host so that its containers can resolve and reach the edge. It is not something fleetcfg's code can solve.
- Nothing in M2 or M3 is contradicted. The anonymous release download worked in every place, the NAS included.
- The unpacker in `src/Fleetcfg/SnapshotCache.cs` matches what Forgejo sends: one `pax_global_header` entry, one enclosing directory named after the repo (`agent-config/`, with no commit id in the name), then plain files.

## S4 · AOT baseline

| Place | Probe result | OS / kernel | Architecture | glibc |
|---|---|---|---|---|
| navistudio | `RESULT pass`, exit 0 | Windows 10.0.26200 | x64 | n/a |
| lainskylake | `RESULT pass`, exit 0 | Windows 10.0.26300 | x64 | n/a |
| minisserver | unreachable on 2026-12-08 | | | n/a |
| Container on navistudio | `RESULT pass`, exit 0 | Debian 12 on kernel 6.18.58.1-microsoft-standard-WSL2 | x86_64 | 2.36 |
| Container on fleet-mini | `RESULT pass`, exit 0 | Debian 12 on kernel 6.8.0-151-generic | x86_64 | 2.36 |
| Container on grafexnas | `RESULT fail (2)`: the binary ran and did JSON and an HTTPS download from GitHub; the two Forgejo steps failed for the S3 reason, so gzip and tar did not run there | Debian 12 on kernel 4.4.302+ | x86_64 | 2.36 |

- SDK version in CI: 10.0.404 on both runners (the `spikes` workflow run that built `spike-m0`).
- Probe size, win-x64 / linux-x64: 5,430,272 / 6,593,976 bytes.
- Tar entry types Forgejo sends besides files and directories: one `GlobalExtendedAttributes` entry named `pax_global_header`, first in the archive. Nothing else.
- Output on bare `debian:12-slim` (no libssl3): `OK glibc: 2.36`, `OK jsonc-inline`, then `No usable version of libssl was found` and the process dies with exit code 139. No `RESULT` line and no exception.

**Result: pass.** Native AOT does HTTPS, gzip, tar and source-generated JSON with comments on Windows and in Debian 12 containers. Both Linux hosts are `x86_64`, so `linux-x64` is enough and no `linux-arm64` build is needed. The NAS runs a 4.4 kernel and the binary starts and does HTTPS there.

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
