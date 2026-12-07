# Round 2 — fable

Read: `round1-astra.md`, `round1-opus.md`, my own round 1, and `ROUND2.md`.

**New facts, checked from navistudio on 2026-12-06** (they decide points 2, 3 and 6):

- Fleet's edge (Caddy on the NAS) listens only on the tailnet address. A request to the NAS's LAN address on 443 with the right name gets no connection. So `https://<app>.int.graf3x.com` really is tailnet-only.
- The edge has no port 80. Anything reached through it needs TLS in the client.
- Raw Fleet ports are closed over the tailnet and open on the LAN (round 1). So opus's `http://fleet-mini:20xxx` cannot be reached by tailnet hosts as things stand, and through the edge the hub sees the edge as its peer, not a `100.x` address.
- Forgejo answers anonymous API calls and currently has no public repos.

## Disputed points

**1. Runtime model: one-shot run on the OS timer, no watchdog process.** Unchanged, and opus agrees.
Headless hosts do not separate the two models: a per-user task with an interactive token does not start until that user has a session, and that is equally true of astra's daemon and watchdog tasks. T3 on those hosts lives in the same session, so if `delegate_task` reaches a host after a reboot, the timer can fire there too. Spike S2 records this for lainskylake and minisserver.
Astra's point that a bad release must recover without relying on itself did move me. Add this: the *old* process does the swap, then runs the new binary once and waits. If that run fails or times out, the old process swaps back. The first run of a new version is judged by the known-good one, with no second program.

**2. How config reaches hosts: (d), a variant of (b). The config repo is public on the tailnet-only Forgejo, and the agent downloads a tarball over HTTPS instead of running git.**
Two calls: the branch API for the commit id, then `/archive/<sha>.tar.gz`, unpacked with the BCL. Opus moved me off the git CLI: no git on hosts or in container images is a real setup saving. I did not move to (c), because a mirror in the hub puts the hub on the path of every config change and adds a mirror loop, a tar endpoint and a release proxy to it. With (d) the hub stays secrets and status only, and the first three milestones need no hub.
Clicks: tick "public" when creating each repo. "Public" on this Forgejo means visible to the tailnet, since the edge is tailnet-only.
Fallback: if the owner wants either repo private, use (c). Not (a): it makes a cold host depend on the hub before its first fetch and forces host-rendered profiles for every container.

**3. Hub on the LAN: (a) plus one check. Reach the hub only through the edge name, and have the hub answer `/v1/*` only when its peer is the edge.**
(a) alone is not enough, because the raw port stays open on the LAN. (b) as written does not apply: no client arrives with a `100.x` source. The check is one configured address and one `if`, provided the container sees the real peer address (spike S1, 15 minutes).
If S1 fails: (d), with the owner's explicit yes, because it serves keys over plain HTTP to any LAN device. Never (c). Also drop `publish: access` from opus's bundle: an app that holds keys should have no public route at all.

**4. Manifest format: JSONC.** I change my position; opus's argument moved me. One parser (System.Text.Json) then covers the manifest, fragments, state and the hub API, and Tomlyn leaves v1 along with its AOT check. Tomlyn comes back only if the Codex target does.

**5. Codex `config.toml` merge: not in v1. Last milestone, and built only when the owner names a key they need.**
What the owner loses: fleet-wide Codex defaults when Codex runs outside T3 (model and reasoning defaults, approval and sandbox mode, `[features]` flags, profiles) and Codex-native MCP servers outside T3. Inside T3, Codex still gets instructions, skills, MCP servers and its marketplace. Keeping it in v1 (astra) puts the hardest engine in the design ahead of the first shipped milestone.

**6. Nix: no flake, module or Nix package in v1. "The Linux binary runs inside a Nix-built image" is the whole requirement.**
I drop my round-1 flake milestone. Opus's point and the brief's host list (no NixOS machine) moved me. Astra's Nix installer with GC roots and automatic generation builds is the largest piece of new machinery in any of the three files.
Static or glibc: try static musl first, but the spike must include an HTTPS request, since the edge is TLS-only (opus assumed no TLS). That means static OpenSSL as well and a CA bundle in the image. If the one-hour spike S3 fails, ship the glibc-floor build with a system libssl, and give Nix images a six-line `autoPatchelfHook` snippet in the README.

**7. chezmoi look in milestone 0: yes, one hour, with pass criteria written first.**
A "no" costs an hour; a "yes" would delete milestones 1 to 3. Criteria: (1) a key removed from the repo is removed from T3's `settings.json` while hand-added keys survive; (2) the write is safe on Windows while T3 is running; (3) it runs every 5 minutes from a per-user task with no window; (4) status can reach the hub. I expect it to fail (1) without explicit tombstone lists, so I expect we build. Its `run_onchange_` scripts are the right model for our ensures either way.

**8. Other points.**

- *Opus, hub address.* `http://fleet-mini:20xxx` is unreachable from the tailnet (see facts). The hub address is `https://fleetcfg-hub.int.graf3x.com`.
- *Opus, secrets acceptance test.* T3 reads `service.env` only when its launcher starts, so "the MCP server works after a hub redeploy" also needs a T3 restart. The test should say so.
- *Astra, transport.* Host-level `tailscale serve` on the controller to a loopback Fleet port is a manual step on a host with no SSH, outside what Fleet manages. The edge already exists.
- *Astra, scope.* Three executables, a watchdog-upgrade handshake, generation-pointer container profiles and a daemon that follows them add up to more than the original design in places.
- *Astra, worth adopting.* (1) The hub exports only named keys, never its whole environment. (2) Check which Fleet action delivers a rotated key, redeploy or restart (added to S1). (3) Acceptance tests should prove the consumer loads the result, not only that a file was written. (4) Re-running the installer must leave exactly one job.
- *Keyed arrays (opus and astra keep them).* I still own each `mcpServers.<name>` entry whole in v1. Low stakes; I will not hold the plan up over it.
- *Missing everywhere.* Nobody confirmed the NAS's CPU architecture, or that the three Windows hosts are on 24H2 or later. Both go into S2.

## Milestone-0 spikes

| # | Spike | Time | Decides |
|---|---|---|---|
| S1 | Echo app on Fleet: peer address through the edge and direct from the LAN; rotate a canary key and see whether a restart or a redeploy delivers it. | 20 min | Point 3; the rotation runbook. |
| S2 | Sleeper `.exe` as a per-user task on all three Windows hosts through `delegate_task`: registers without elevation, no window every 5 minutes, the time limit kills the tree, the running file can be rename-swapped, the task fires after a reboot. Record Windows build and NAS architecture. | 1 h | Point 1; windowless twin or not. |
| S3 | Static musl AOT probe making an HTTPS request to `git.int.graf3x.com` from Debian, Alpine and a Nix-built image. | 1 h | Point 6; static or glibc. |
| S4 | Create both repos public. From each host and from a plain container on one Windows and one Linux host: anonymous branch API call, tarball download, release asset download. | 20 min | Point 2; (d) or fallback (c). |
| S5 | chezmoi against the four criteria in point 7. | 1 h | Build or adopt. |
| S6 | Does T3 pick up `mcpServers` changes without a restart? Do `claude plugin install` and `codex plugin marketplace add` run without prompts from a task? | 30 min | How much "restart pending" matters; M5 shape. |

## Merged milestone list

| # | Ships | Acceptance test |
|---|---|---|
| M1 | Local engine: `fleetcfg apply --from-dir <repo> [--dry-run]`. Files, skills with markers, JSON managed keys with pruning, takeover backup, atomic writes, the two T3 checks. | On a fixture and a fake home, a second apply writes nothing; dropping one managed key and one skill removes only those; a hand-added key stays byte-identical. |
| M2 | Install and pull: release CI (win-x64, linux-x64), `install.ps1`, `install.sh`, the 5-minute timer, tarball fetch from Forgejo. | On a clean Windows host and a clean Linux VM, the one-liner with no arguments; a pushed skill appears within 5 minutes with no window; running the installer again leaves exactly one job. |
| M3 | Self-update and hang recovery: version pin, selftest, rename-swap, first run judged by the old process, time limit. | A pin bump moves every host within 10 minutes; a broken release is never left in place and the next good pin succeeds; a run that sleeps forever is killed and the next tick succeeds. |
| M4 | Hub: one container on Fleet, `POST /v1/sync` (status in, secrets out), status page, the peer check. | After a key is set and granted, `service.env` holds it within one cycle and a T3 MCP server using `${NAME}` works after a T3 restart; a direct request to the raw LAN port gets 403; a disabled host's row turns red within 30 minutes. |
| M5 | Plugins and containers: ensures, generated Claude plugin installs, `fleetcfg exec`. | With an empty plugin cache, an enabled plugin is installed on all three Windows hosts and loads in the next session; a host with only an old Codex reports `skipped`; a `debian:12-slim` container and a Nix-built image each start their command with skills in place and the secret in the environment. |
| M6 | Optional, each on a named need: Codex `config.toml` keys, T3 restart when idle, three metrics and one alert rule. | A Codex key is added, changed and removed with every comment byte-identical and Codex loads the file. |

Order note: self-update stays third, before the hub, so that every later milestone reaches hosts without anyone touching them. If S4 forces fallback (c), M4 moves ahead of M2 and the hub serves the snapshot.

## What I would sign without further debate

One binary on a timer. One single-container hub behind the Fleet edge, with the peer check. Public config repo fetched as a tarball. JSONC manifest. No watchdog program, no policy file, no sidecar, no signing, no Nix packaging, no Codex TOML in v1.
