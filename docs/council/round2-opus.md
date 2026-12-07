# Round 2: opus

I read round1-astra, round1-fable and my own round 1. Fable's on-host checks changed two of my positions. Raw Fleet app ports are closed over the tailnet but open on the LAN. The tailnet-only HTTPS edge is `*.int.graf3x.com`, served by Caddy on the NAS. Forgejo allows anonymous reads. My round-1 design had the hub reachable at `http://fleet-mini:20xxx` over the tailnet and the agent avoiding TLS. That design was wrong on both counts, and I drop it along with the static-musl binary it depended on.

## Disputed points

**1. Runtime model: one-shot `fleetcfg run` from the OS timer, with no watchdog process.**
- The OS time limit kills a hung run whatever state the process is in. That answers astra's concern that "a timer can keep ticking inside a stuck process": that concern applies to a daemon, not to a job.
- A bad release has two guards:
  - `selftest`: before the swap, the exact candidate binary runs against the real repo.
  - Revert check: the first thing `Main` does is check "no success in 3 runs since the swap", and if so restore `.prev`.
- Residual risk: a release that hangs before that check. The fix is re-running the install line through `delegate_task`, which is acceptable for five hosts.
- Headless reboots on lainskylake and minisserver:
  - A per-user InteractiveToken task fires only after that user logs on. That is equally true of astra's daemon tasks and of the original design, which already required auto-logon.
  - We should match whatever T3's own service launcher uses on those hosts, because if T3 isn't running, config sync doesn't matter there.
  - Spike S2 records T3's task logon type and tests a reboot.
  - S4U would avoid auto-logon, but registering it probably needs elevation. It's a fallback, not the plan.

**2. How config reaches hosts: (b), with one detail from (d).**
- I'm withdrawing (c). Hub-served snapshots only made sense for a TLS-free static binary, and fable showed the hub must sit behind the HTTPS edge anyway.
- `agent-config` becomes public on the tailnet-only Forgejo: no token, and no hub on the config path. A hub outage then affects only secrets and status, never convergence. That is the best failure property of all four options.
- The detail from (d): the agent downloads `GET /api/v1/repos/grafex/agent-config/commits?limit=1` and `/archive/<sha>.tar.gz` with HttpClient, then unpacks with GZipStream and TarReader, all in the BCL. Containers then need no git binary.
- If the archive API proves awkward in S3, fall back to the `git` CLI. One-click cost is the same either way.

**3. Hub on the LAN: (a), enforced by a fence of the (b) kind, with (d) as the documented fallback.**
- Agents reach the hub only at `https://fleetcfg-hub.int.graf3x.com`.
- The raw port still has to be open for Caddy to proxy it, so on its own (a) doesn't fence the LAN. The hub therefore answers `/v1/*` only when the TCP source address is the edge's own address (the NAS, as Caddy's upstream source).
- My round-1 check against 100.64.0.0/10 would have rejected every real request. Edge traffic doesn't arrive from a tailnet address.
- A TCP source address can't practically be spoofed on a home LAN, so this costs one line.
- If S1 shows the hub can't tell the edge from a LAN client, the owner chooses: accept LAN exposure (d), or use one shared token baked into the install script. No sidecar: (c) is the over-engineering the owner asked us to cut.

**4. Manifest format: TOML. I'm changing my mind, and fable moved me.**
Codex has no drop-in config layer, so a Tomlyn dependency is coming anyway for `config.toml`. Given that, JSONC for the manifest saves no parser and just gives the owner a worse format to hand-edit. Keep `fleetcfg.toml`, read through Tomlyn's untyped model, and keep JSON for fragments. S4 confirms that Tomlyn untyped publishes AOT without warnings.

**5. Codex `config.toml` merge: defer to a late milestone (fable), not v1 (astra).**
What the owner gives up until then: Codex-only settings, such as default model and reasoning effort, approval and sandbox policy, `[features]`, profiles, `notify`, and `[mcp_servers]` for Codex running *outside* T3.
- MCP inside T3 already comes from T3's `mcpServers`, and Codex also gets AGENTS.md, skills and marketplaces in v1. So nothing the owner syncs today is lost.
- Whole-file ownership is not a shortcut: Codex writes `[projects."<path>"]` trust entries into the same file.
- It ships only after the Tomlyn syntax-tree spike passes.

**6. Nix and binaries: a glibc-floor AOT build, and no Nix package in v1.**
Static musl is out: the agent needs TLS for GitHub, Forgejo and the edge, and a static musl binary can't load libssl. Ship win-x64 and linux-x64 built in a debian:12 container, which gives glibc 2.36 and needs libssl3. Add linux-arm64 only when a host needs it.

Nix is not in v1 because no NixOS host is in the inventory. Nix-built containers can `autoPatchelf` the release binary. If one appears later, use fable's M7: a flake that wraps the release binary, plus a ~20-line timer module, with self-update off when the binary is read-only. No `buildDotnetModule`.

Astra's Nix installer with automatic generation building solves a problem the owner doesn't have.

**7. chezmoi in milestone 0: no. I'm withdrawing my own suggestion.**
The question the one-hour look would have answered can be settled on paper. chezmoi `modify_` templates are stateless: they see the current file and the template, not what was applied last. So "delete a key from the fragment and it disappears from the host" would need a hand-rolled removed-keys list in Go templates. Pruning is the core of the product, so that alone rules chezmoi out.

The Windows timer, hub secrets, status reporting and the T3 validator would also still be custom glue. chezmoi would replace roughly one milestone of work, the M1 engine, and add a second language. The merged plan is now small enough that the custom agent is the simpler path.

**8. Other points.**
- **Astra over-builds for the new direction:**
  - It keeps the watchdog.
  - Containers use host-rendered generation pointers. With fable's `exec` reaching the repo and hub through the host, no host-side work per container is needed.
  - It has a Nix flake installer and both container modes in v1.

  Its keyed-ownership and validation points are right, and they're all in M1.
- **Astra's private hub route through the controller's Tailscale Serve is unnecessary.** Fleet's `int` edge already provides it, as fable verified.
- **Keyed arrays: I agree with fable's simplification.** Own each managed `mcpServers.<name>` whole. Keep last-applied tracking so that removing a server or a top-level key prunes it. Local env entries added by hand to a *managed* server are not a real case under one-way sync.
- **Fable's single `POST /v1/sync` call is better than my separate status and secrets routes.** It carries status in and secrets out, in one call and one code path. Adopt it.
- **Fable runs ensures only on commit change.** That misses a cleared plugin cache. Run each `check` on every commit change and also once a day; `run` happens only when `check` fails.
- **Missing everywhere: secret rotation.** Fleet injects keys at deploy time, and astra notes that a container restart may keep the old env. S1 must establish which Fleet action delivers a new value. Until then, the documented rotation is "redeploy fleetcfg-hub".
- **Missing everywhere: alerting.** v1 shows a status page but sends nothing. That's acceptable for v1, but the page's red rows have to be the first thing the owner sees. Push alerts (gauge plus one Grafana rule, or ntfy) are on the deferred list, not forgotten.
- **Owner decisions to confirm** (fable flagged these too):
  - `Graf3x/fleetcfg` on GitHub must be public, so release assets download with no token.
  - `agent-config` must be public on the tailnet-only Forgejo.
  - The repo must therefore never contain secrets. Validation rejects any literal value in a fragment's `env[]` or `headers[]`, as before.

## Merged milestone list (the one I'd sign)

| # | Ships | Acceptance test |
|---|---|---|
| M1 | Local engine: `fleetcfg apply --from-dir <repo> [--dry-run]` covering files, skills (marker), JSON managed-key merge with last-applied pruning, backup on first takeover, atomic temp-and-rename, and the T3 rules (parses; `${…}` must be `sensitive:false`; name regex). CI produces win-x64 and linux-x64 AOT binaries on debian:12. | On a fixture repo and fake home, the second apply writes nothing; deleting a key or skill from the repo removes it from the host while a hand-added key survives; a bad T3 fragment leaves the file byte-identical. |
| M2 | One-line install: `install.ps1` and `install.sh` from GitHub Releases, one per-user task or `systemd --user` timer (5 min, `IgnoreNew`, 15-min limit), anonymous fetch from Forgejo, `fleetcfg run`, `status`. | On clean NaviStudio-like and Linux profiles, the one-liner alone is enough: a skill pushed to `agent-config` appears in both skill folders within 5 min, no window flashes, and re-running the installer creates no duplicate task. |
| M3 | Self-update and hang recovery: `[agent] version` (exact or `latest`), checksum, `selftest`, rename-swap to `.prev`, revert after 3 failed runs. | Bumping the pin moves every host within 10 min; a release whose selftest fails is never swapped in (`update-failed`); a run forced to sleep forever is killed at the limit and the next tick succeeds. |
| M4 | Hub: a plain ASP.NET single-service Fleet app at `fleetcfg-hub.int.graf3x.com`, with `POST /v1/sync` (status in, secrets out), an edge-only fence, a status page, and writing `service.env`. | After `fleet-key set` and `allow` plus a hub redeploy, a host's `service.env` holds the value within one cycle; `curl` to the raw LAN port gets 403; a host with its task disabled turns red within 30 min. |
| M5 | Ensures and containers: built-in Claude plugin and Codex marketplace adapters (T3-bundled binary first, skip on usage error), and `fleetcfg exec -- <cmd>`. | A declared plugin shows installed in `claude plugin list --json` on a fresh host, and a host with only winget codex 0.42 reports `skipped`; a `debian:12-slim` container with the two Dockerfile lines starts its command with skills in place and the secret in its environment. |
| M6 | Codex `config.toml` managed keys (only after the Tomlyn syntax-tree spike). | Adding, changing and removing a managed key leaves every other byte identical, Codex loads the result, and a `[projects]` entry Codex wrote survives. |

**Deferred, not dropped:**
- T3 restart when idle (v1 reports `t3: restart pending`).
- Metrics plus one Grafana or ntfy alert.
- Nix flake and module (only if a Nix host appears).
- linux-arm64.

**Milestone-0 spikes** (all before M2; S4 before M1):
- **S1. Hub edge and LAN fence** (30 min). Deploy an echo app with `web:`. Compare the remote address and headers it sees through `int.graf3x.com` and through the raw LAN port. Then change a `fleet-key` value and record which Fleet action (restart or redeploy) delivers it.
- **S2. Windows one-shot task** (1 h, NaviStudio plus `delegate_task` on minisserver). Register a sleeper AOT exe non-elevated, and check each of the following:
  - no window with `consoleAllocationPolicy=detached` (record the Windows build on every host);
  - the time limit kills the process tree;
  - a running exe can be rename-swapped;
  - after a reboot the task fires. Compare with the logon type of T3's own launcher task.

  Fallback for the window: a WinExe twin.
- **S3. Credential-free bootstrap** (20 min). Download a dummy release asset from a public GitHub repo. Run an anonymous Forgejo archive download and `git ls-remote` with no credential helper. Run `docker run curlimages/curl -sI https://git.int.graf3x.com` and the same against the hub's `int` name, on one Windows and one Linux host.
- **S4. AOT baseline** (1 h). A hello binary using HttpClient HTTPS, GZip plus TarReader, Tomlyn untyped and System.Text.Json source-gen, published with warnings as errors. Run it on debian:12-slim, fleet-mini and grafexnas, and record the NAS's arch and glibc version.
- **S5. T3 reload behaviour** (15 min). Does editing `mcpServers` in `settings.json` take effect without a restart, and does `service.env` need a launcher restart? This decides how loud "restart pending" must be.
- **Before M6: the Tomlyn syntax-tree spike**, as in the original design.
