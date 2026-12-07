# Round 1: opus

My thesis is that most of the design's weight comes from three choices: a long-running daemon, a separate watchdog, and a hub that authenticates callers itself. If we reverse all three, about 70% of the doc goes away.

1. **Run as a scheduled one-shot, not a daemon.** Task Scheduler (time limit) and systemd (timer plus `TimeoutStartSec`) already kill a hung run, and the next tick starts a fresh process. That gives hang recovery without a heartbeat or watchdog, and self-update becomes "swap the file between runs".
2. **Let the hub be the agent's only network peer.** Over the tailnet it serves the config snapshot, the secrets, the release binaries and the install scripts. The agent then needs no git, no TLS, no libssl and no Forgejo token. If static linking works (see Risks), Linux gets one binary that runs on any distro, NixOS, Alpine and Nix containers.
3. **Treat the tailnet as the auth layer.** The hub becomes one container with one port and one check (the caller's source IP is in the tailnet range). That removes the sidecar, serve, the Unix socket, whois, StableIDs, ACL tags and `policy.toml`.

## 1. Cut list

| element | design section | verdict | what replaces it | why |
|---|---|---|---|---|
| `fleetcfg-watchdog` binary | Components §2, Watchdog | CUT | Scheduler or timer reruns `fleetcfg run`, with a time limit | Its jobs were hang detection (the OS kills overlong runs), self-update (the file is free between runs) and status (the agent posts at the end of each run). One binary. |
| `fleetcfg daemon` long-running loop | Components §1, Run mode #10 | CUT | `fleetcfg run`, one cycle per invocation every 2 min | No long-lived state, so nothing can wedge. Each run is a fresh process. |
| heartbeat.json, tick timer, phaseDeadline, hang lockout | Hang detection | CUT | `ExecutionTimeLimit=PT10M` (Windows) and `TimeoutStartSec=10min` (systemd), plus per-step timeouts | The service manager does this natively. |
| Agent and watchdog checking each other, `watchdog.json` | Agent control | CUT | nothing | No second process. |
| `run-hidden` WinExe launcher, Job Objects P/Invoke | Stack (Windows console) | SIMPLIFY | Embedded manifest `consoleAllocationPolicy=detached` on one console exe; children use `Process.Kill(entireProcessTree:true)` at timeout | The manifest is already in the design. Job Objects were needed only because a daemon owned long-lived children. |
| Two scheduled tasks with 12 explicitly set XML fields | Run mode #10, Stack | SIMPLIFY | One task: repeat PT2M, `IgnoreNew`, `ExecutionTimeLimit=PT10M`, battery flags off, `StartWhenAvailable` | Keep the XML template and a unit test. Cut the Windows CI job that registers and exports tasks. |
| `bin/<v>/` versions, `current` junction (FSCTL P/Invoke), symlink rename, `current.json` | Self-update | CUT | Rename trick: `fleetcfg.exe` → `fleetcfg.old.exe`, move the new one in. This works on a running exe on Windows and a running binary on Linux. | No junctions and no P/Invoke. Rollback means renaming `.old` back. |
| Post-swap health wait and mark-bad | Self-update step 4 | SIMPLIFY | Before the swap: `new.exe selftest` (version check plus a dry-run plan of the current snapshot). After the swap: if the first 3 runs on the new version fail and `.old` exists, revert and report `update-reverted`. | It runs the real new binary against real config before it's trusted. The rest of the recovery path is "re-run the install line". |
| ECDSA-signed SHA256SUMS, embedded key, `verify-release`, PS/openssl verify in install scripts | Self-update, Releases, Install | CUT | The hub downloads over TLS from GitHub and checks SHA256SUMS. Agents fetch from the hub over WireGuard. | The owner named signed manifests as a cut candidate, and the tailnet plus GitHub TLS is the trust root. |
| `[agent] schema` gate, frozen bootstrap table, two-commit rollout | Manifest compatibility | SIMPLIFY | Every run updates the agent to the snapshot's `agent.version` before it plans | A new-feature commit just bumps the version in the same commit. The `needs-upgrade` path disappears. |
| NixOS module, `buildDotnetModule` AOT, nix-ld, `external` update mode, nixosTests, OCI via dockerTools | Nix, Self-update on NixOS | CUT | The static Linux binary runs on NixOS as is. Nix images `fetchurl` it. | Removes the AOT-in-Nix spike entirely. Re-add a flake only if the owner wants NixOS declarative. |
| Old-glibc build containers, glibc floor, `ldd` check, libssl runtime dependency | CI, Install, Stack | SIMPLIFY | `linux-musl-{x64,arm64}` statically linked, with no TLS in the agent (HTTP to the hub only) | One Linux asset for every distro and container. Fallback: glibc build plus libssl. |
| Hub tailscale sidecar, userspace mode, `serve.json`, Unix socket, two Kestrel listeners, `X-Forwarded-For` | Hub, Listeners | CUT | One container on a Fleet port (`20xxx`), reached at `http://fleet-mini:20xxx` over the host's tailnet | A single-service app also gets Fleet's built-in updates. Removes the probe bundle. |
| LocalAPI whois, StableID pinning, `policy.toml`, `[host.*]` and `[tag.*]` grants | Caller identity, Policy, Secrets request | CUT | `/v1/secrets` serves any key the hub holds to any caller whose source IP is in `100.64.0.0/10` or `fd7a:115c:a1e0::/48`. Hosts ask only for the names their plan references. | The owner named the tailnet as the boundary. The source-IP check is one line, nearly free, and keeps LAN clients out. |
| Tailnet ACL tags, `tests` entries, tagOwners, `FCFG_TS_AUTHKEY` | Tailnet ACL | CUT | nothing (the hub has no tailnet identity of its own) | No sidecar, so nothing to fence in. |
| Renovate, tailscale staleness alert, `update: policy: off` | Image updates | CUT | CI pushes `ghcr.io/graf3x/fleetcfg-hub:<ver>`; Fleet updates the single-service app | Two-service bundles were the only reason for this. |
| Git CLI on hosts, `FCFG_GIT_TOKEN` distribution, `http.extraHeader` | Apply cycle §1 | CUT | The hub mirrors the repo (polls every 30 s). Agents `GET /v1/config` for `{sha}`, then `GET /v1/config/<sha>.tar`. | The token lives only in the hub as a Fleet key, and the agent drops a runtime dependency. The BCL has `System.Formats.Tar`. |
| Secrets cache (DPAPI, 0600 file), `secret_max_stale` expiry | Apply cycle §3 | CUT | If the hub is unreachable, leave `service.env` as last written and report `hub-unreachable` | Values already sit in plaintext in `service.env`, so a second encrypted copy protects nothing. |
| `HKCU\Environment` and `environment.d` non-secret vars | Secrets delivery | CUT (defer) | nothing | No v1 target needs them. |
| Explicit Windows ACL on `service.env` | Secrets delivery | SIMPLIFY | The default `%USERPROFILE%` ACL on Windows; 0600 on Linux | Profile folders already allow only the user, SYSTEM and Administrators. |
| TOML merge (Codex `config.toml`), Tomlyn syntax-tree spike, 1.0 emitter, Rust strict-parser CI step, temp `CODEX_HOME` validation | Rules, Stack, Testing | CUT (defer to v2) | No Codex `config.toml` target in v1. Codex gets `AGENTS.md`, skills and its marketplace through `ensure`. MCP goes only through T3. | With MCP limited to T3, no v1 key needs `config.toml`. This is the single biggest risk removed. |
| TOML manifest (Tomlyn) | Manifest | SIMPLIFY | `fleetcfg.jsonc`, read by System.Text.Json with comments and trailing commas allowed for our own files only | One parser and one format for manifest, fragments, state and the hub API. |
| `secrets` modes (`dollar-brace`, `codex-env-names`, `none`) | Rules: Secrets in config | SIMPLIFY | `${NAME}` is allowed only in the T3 settings fragment; validation rejects it anywhere else | Only one mode is left once the TOML target goes. |
| Cross-file MCP double-registration check | Rules: MCP scope | CUT | nothing | Only one MCP target exists. |
| `conflict-unowned` and `fleetcfg adopt` | Rules: First apply | SIMPLIFY | First takeover backs up to `~/.fleetcfg/backups/` and overwrites. Status shows `took-over (backup: …)`. | A manual adopt step per host breaks one-click. The owner folds NaviStudio's `~/.codex/AGENTS.md` into the repo first. |
| Backup on every write, `restore <ts>` | Apply cycle §4.2, commands | SIMPLIFY | Back up on first takeover only, keep the last 10. Drop `restore`. | Git history is the restore for managed content. |
| Fight detector (>3 reverts in 24 h), `user-toggle-reverted`, plugin exclusions | Failure handling, Rules | CUT | Always enforce; status shows a per-key revert count | The rules for exceptions cost more than the problem does. |
| `redacted-by-t3` special path | T3 specifics | SIMPLIFY | Ordinary drift: rewrite with `sensitive:false`. Keep the validator rule that rejects `sensitive:true` on `${…}`. | The validator is what prevents the loop. |
| Tool resolution: globs, `min_version`, `version_cmd` | Rules: Tool resolution | SIMPLIFY | An ordered `candidates` list. If `check` fails or prints a usage error, report `skipped`. | Version parsing doesn't buy anything; usage errors already mean the tool is too old. |
| `fleetcfg.skill.toml`, `requires`-secret gating, doctor duplicate warning | Rules: Skill metadata | SIMPLIFY | Per-skill `when` and `to` in the manifest. Default: both folders, all hosts. | One fewer file format. Skills read env at runtime, so gating them on secrets is unnecessary. |
| `[hosts]` expected T3 mode, mismatch report | Manifest, Apply §5 | CUT | Roles only. T3 mode is detected (`t3 status --json`) and shown. | It's a config field the agent can detect for itself. |
| T3 when-idle restart (per-project thread scan, launcher restart) | Apply §5, Decision 12 | SIMPLIFY (defer) | v1 reports `t3: restart pending`. Milestone 6 adds `t3 service restart` when idle if spike R5 passes. | Owner-visible either way, and secret rotation is rare. |
| Container profile dirs, bind mounts, `apply --from-dir`, `tag:fleetcfg-container` | Containers | SIMPLIFY | Containers call the hub like any host: `fleetcfg exec -- <cmd>` (apply once, then run `cmd` with the secrets). The host is `container:<hostname>`. | Container egress reaches the tailnet through the host. One code path. |
| Commands `daemon`, `diff`, `doctor`, `adopt`, `restore`, `verify-release` | Components §1 | SIMPLIFY | `run`, `install`, `uninstall`, `status` (state plus plan diff), `exec`, `pause`/`resume` | Six verbs. |
| Status forwarding cadence rules, liveness pings, 12 Grafana rules | Status, Status page | SIMPLIFY | The agent POSTs `state.json` at the end of each run. The hub page shows hosts and flags any silent for more than 30 min. `/metrics` exposes three gauges and Grafana gets one rule (silent or failing for more than 1 h). | Runs every 2 min are the liveness ping. |
| Status page on Fleet `web:` with LAN exposure caveats | Listeners, Security | KEEP (as is) | `publish: access` plus `web:`, same port | It shows names, never values. |
| Atomic temp-and-rename writes, strict JSON parse before write | Apply §4.4-4.5 | KEEP | — | T3 silently falls back to defaults on a bad file. This is the core safety property. |
| Managed-key JSON merge, keyed arrays (`env[]`/`headers[]` by `name`), last-applied set for pruning | Rules: Managed keys | KEEP | — | This is the product. Removal from a fragment has to remove from the host. |
| `t3-settings` validator (name regex, canonical shape, `sensitive:false` refs) | T3 specifics | KEEP | — | Cheap, and it prevents silent T3 breakage. |
| Claude global instructions via `~/.claude/rules/fleetcfg-agents.md` | Rules | KEEP | — | A correctness fact, not complexity. |
| Generated `ensure` per Claude plugin; `ensure` for Codex marketplace | Rules: Claude plugins | KEEP | — | Without it, "push and converge" fails for plugins. |
| `service.env` as the T3 secret channel; child-process env | Secrets delivery | KEEP | — | The only channel T3 reads. |
| Single-instance lock file | Agent control | KEEP | — | Ten lines. Guards against a manual `run` racing the timer. |
| `pause` flag file | Components §1 | KEEP | — | Free escape hatch. |
| Fleet spec note on hub read-back | Security | KEEP | — | A one-paragraph documentation change. |

## 2. Minimum viable v1

**Binaries (2 artifacts):**
- `fleetcfg`: Native AOT, released for `win-x64`, `linux-musl-x64` and `linux-musl-arm64`. Linux builds are static (fallback: glibc).
- `fleetcfg-hub`: an AOT ASP.NET minimal API in a `debian:12-slim` image with `git` and `ca-certificates`. It's a single-service Fleet app.

**Formats (3):**
- `fleetcfg.jsonc`: the manifest.
- JSON fragments under `merge/`.
- Plain files: skills, `AGENTS.md`.
- Internally, `state.json`.

**Config repo (convention over configuration):**
```
fleetcfg.jsonc        { "agent": {"version": "1.2.0"},          // or "latest"
                        "hosts": {"navistudio": ["command-center"], "container:*": ["container"]},
                        "skills": {"foo": {"to": ["claude"], "when": {"roles": ["worker"]}}},
                        "files":  [{"src": "instructions/AGENTS.md",
                                    "dest": ["~/.codex/AGENTS.md", "~/.claude/rules/fleetcfg-agents.md"]}],
                        "merge":  [{"file": "~/.claude/settings.json", "fragment": "merge/claude-settings.json"},
                                   {"file": "~/.t3/userdata/settings.json", "fragment": "merge/t3-settings.json",
                                    "validate": "t3-settings"}],
                        "ensure": [{"tool": "codex", "check": [...], "match": "...", "run": [...]}] }
skills/<name>/        → ~/.claude/skills/<name> and ~/.agents/skills/<name> (.fleetcfg marker)
skills/vendor/...     vendored third-party skills plus SOURCES.json (owner decision kept)
merge/*.json          managed-key fragments
```

**Hub API (tailnet-only, plain HTTP on `fleet-mini:20xxx`):**
- `GET /install.ps1` and `GET /install.sh`, with the hub URL baked in.
- `GET /v1/release/<ver>/<asset>`: the hub fetches the asset from GitHub over TLS, checks it against SHA256SUMS, caches it and serves it.
- `GET /v1/config` returns `{sha}`; `GET /v1/config/<sha>.tar` returns a tree snapshot. The hub keeps a `git fetch` mirror, pulled every 30 s.
- `GET /v1/secrets?names=A,B` returns `{granted, denied}`. It reads Fleet keys from env, treats empty as denied, and returns 403 when the source IP isn't in the tailnet range.
- `POST /v1/status` stores the latest summary per host.
- `GET /` is the status page and `GET /metrics` the Prometheus endpoint.

**Per-host install (the whole setup):**
- Windows: `irm http://fleet-mini:20xxx/install.ps1 | iex`. It downloads to `%LOCALAPPDATA%\fleetcfg\`, writes `~/.fleetcfg/config.json {hub}`, registers one per-user task, runs the first cycle and prints status. Remote Windows hosts run the same line through one T3 `delegate_task`.
- Linux and NixOS: `curl -fsSL http://fleet-mini:20xxx/install.sh | sh`. It installs to `~/.local/bin/fleetcfg` and adds a `systemd --user` service plus a 2-minute timer, with linger. If `loginctl enable-linger` needs auth, it prints the one `sudo` line.
- Containers: add `COPY --from=ghcr.io/graf3x/fleetcfg:1 /fleetcfg /usr/local/bin/` and `ENTRYPOINT ["fleetcfg","exec","--hub","http://fleet-mini:20xxx","--"]`. A Nix image uses `fetchurl` for the same static asset.

**One run (`fleetcfg run`):**
1. Take the lock. If paused, exit.
2. `GET /v1/config`. If the SHA is unchanged and the last full cycle was under 10 min ago, skip ahead to step 6 (status). Otherwise download and unpack the tar.
3. If `agent.version` differs from the running version: download the new binary, run `selftest`, rename-swap, and exit 0. The next tick runs the new binary.
4. Plan the run: evaluate `when` and diff against the host. Request the `${NAMES}` the T3 fragment references and write `~/.t3/service.env` atomically.
5. Apply each target: back up on first takeover, merge, validate, then temp-and-rename. Run the `ensure` items with timeouts and kill the process tree at the limit.
6. Write `state.json` and POST it to the hub. Every network step has a 30 s timeout, and the scheduler's 10-minute limit is the backstop.

**How secrets reach hosts:**
1. The owner runs `fleet-key set NAME` and `fleet-key allow NAME fleetcfg-hub`, adds `NAME` to the hub's `fleet.yaml keys:` and `environment:`, and redeploys the hub. The redeploy runs from Claude Code on the tailnet, because `keys:` is involved.
2. The fragment references `${NAME}`.
3. Each host's run fetches the value and writes `service.env`. `exec` passes the value to its child's environment.

Secrets never appear in the repo or in managed files.

## 3. Milestones

1. **Local engine.** This milestone is `fleetcfg run --from-dir <repo>` on Windows and Linux, with no network. It covers JSON managed-key merge with keyed arrays and pruning, atomic writes, the `t3-settings` validator, skills with markers, and `files` with takeover backup. *Acceptance: golden tests pass. Applying a fixture to a fake home, editing a managed key by hand and re-running restores it; deleting the key from the fragment removes it from the host; unmanaged keys stay byte-identical.*
2. **Hub v0 plus pull loop.** This milestone is the single-container hub (config mirror, status POST, status page) deployed on Fleet, plus `fleetcfg run --hub` and `fleetcfg install` with the task or timer. *Acceptance: push a skill to `agent-config`, and within 3 minutes it appears on NaviStudio and a Linux box, and both show the new SHA on the hub page.*
3. **Secrets.** This milestone adds `/v1/secrets` with the tailnet-range check, writing `service.env`, and `exec` env injection. *Acceptance: a T3 MCP server with `${GITHUB_PAT}` works on LainSkylake after `fleet-key set/allow` plus a hub redeploy; a `curl` from a LAN IP gets 403.*
4. **Self-update.** This milestone covers the release CI (win-x64 and the static musl builds), the hub release proxy, install scripts served by the hub, and selftest, rename-swap and revert. *Acceptance: bump `agent.version` in the repo, and every host reports the new version within 5 minutes; a deliberately broken release (selftest exits 1) is never swapped in.*
5. **Ensure and plugins.** This milestone adds `ensure` with candidates, timeouts and skip-on-usage-error, plus generated Claude plugin installs and the Codex marketplace. *Acceptance: enabling a plugin in `merge/claude-settings.json` gets it installed on all three Windows hosts without manual steps; a host with only winget codex 0.42 reports `skipped`, not failed.*
6. **Containers and polish.** This milestone covers the `ghcr.io` agent image and the `exec` entrypoint, `/metrics` with a Grafana rule, and T3 idle restart if spike R5 passes. *Acceptance: `docker run ghcr.io/graf3x/fleetcfg:1 exec -- sh -c 'ls ~/.claude/skills && env | grep GITHUB_PAT'` lists the skills and shows the variable on fleet-mini.*

## 4. Riskiest assumptions (verify before code)

1. **R1. A single-container Fleet app on fleet-mini works as the hub.** It has to be reachable from tailnet hosts at `fleet-mini:<port>`, see the real `100.x` source IP, and reach both Forgejo and GitHub on the way out. If docker's userland proxy hides the source IP, the LAN fence fails, and Forgejo may resolve only through MagicDNS. *Cheapest check:* deploy a throwaway `whoami`-style bundle (`traefik/whoami` on `20xxx`) with `deploy_app`. `curl` it from NaviStudio and from a LAN-only device and compare the reported `RemoteAddr`. `app_logs` shows the output of a one-off `git ls-remote https://git.int.graf3x.com/grafex/agent-config` and a `curl https://api.github.com` placed in the container's command. About 15 minutes. Fallbacks: bind `127.0.0.1` and use Fleet `publish: access`; or a shared bearer token baked into the install line.
2. **R2. A fully static `linux-musl` Native AOT binary works for this workload.** The workload is HttpClient over plain HTTP, `System.Formats.Tar`, System.Text.Json, `Process` and file locks, run on Debian, Alpine, NixOS and the NAS. I found only community evidence for fully static musl AOT, not Microsoft docs, so this is unproven. *Cheapest check:* in an `alpine` container, publish a 40-line probe for `linux-musl-x64` with the documented static-link switches. Check that `file` says "statically linked", then run it in `debian:12-slim`, `nixos/nix`, `gcr.io/distroless/static` and on grafexnas. About an hour. Fallback: the glibc build plus libssl (or no TLS, which the hub-only design already allows), and NixOS goes back to nix-ld.
3. **R3. The Windows one-shot task is invisible and unattended on every Windows host.** Three things have to hold:
   - a per-user task registers from a non-elevated `delegate_task`;
   - `consoleAllocationPolicy=detached` means no window ever flashes, every 2 minutes, which needs build 26100 or later on all three hosts;
   - the task runs on headless LainSkylake and MinisServer without auto-logon.

   *Cheapest check:* a 5-line `hello.exe` built with that manifest. Register it with `schtasks /Create /XML` (repeat PT1M) through `delegate_task` on each Windows host, record `[Environment]::OSVersion` and whether a user session exists, and watch for a window on NaviStudio for 5 minutes. If headless hosts don't run InteractiveToken tasks, test an S4U ("run whether logged on or not") task. That may REOPEN the per-user task decision if it needs elevation.

Next tier, cheap but not blocking: whether T3 hot-reloads `settings.json` `mcpServers` without a restart (R4, which decides how much the "restart pending" path matters), how `t3 service restart` behaves (R5), and whether `claude plugin install` and `codex plugin marketplace add` run non-interactively from a task context (R6).

## 5. Open disagreements

- **REOPENS: "Secrets come from a broker that runs as a Fleet app and draws on Fleet's key store."** I keep the decision, but it breaks "push to the repo and nothing else" for one case. A *new* secret name needs `fleet-key set`, `fleet-key allow`, a `fleet.yaml keys:` edit and a hub redeploy from Claude Code on the tailnet, because Fleet injects keys only at deploy time. Rotating an existing value needs at least a restart. If adding secrets turns out to be frequent, the alternative is an encrypted `secrets.json` in the config repo. The hub would hold one key (the decryption identity), and a `fleetcfg secret set NAME` command could encrypt with the repo's public key. Adding a secret would then be a push. That cost moves into crypto code (X25519 is not in the .NET BCL), so I'd defer it unless the owner adds secrets often.
- **REOPENS: "The watchdog's jobs are self-updating the agent, health and hang detection, and fleet-wide status."** In this design those jobs move into the OS scheduler (hang), the agent itself (self-update with selftest and revert) and the end-of-run POST (status). No separate watchdog process exists.
- **REOPENS (partly): "The code is .NET AOT and must work on Linux and in Docker/Nix containers."** The language stays, but "works in Nix containers" means the static binary, not a Nix-built package. Separately, the council should ask once whether chezmoi plus a 100-line hub could replace the agent altogether. It covers git-backed home-dir sync, Windows and Linux, per-host templating, external archives and a static Go binary, and its `modify_` templates can merge keys into an existing JSON file. I did not verify that it handles keyed-array pruning or T3's validator needs. I expect we still build, but a one-hour look is cheaper than writing the merge engine on an unexamined assumption.
- **REOPENS: "On Windows it runs as a per-user scheduled task"**, but only if R3 shows that headless hosts need S4U or elevation. The task stays per-user either way.
- **Possibly REOPENS: "Only the declared keys in shared JSON/TOML settings files are enforced."** The rule stays for JSON. TOML (Codex `config.toml`) drops out of v1, so for now the rule is effectively JSON-only.
- **Not reopened:** one-way sync, vendored skills, the GitHub source with a Forgejo mirror, and the name.

Sources for the R2 and chezmoi notes: [NativeAOTStatic demo](https://gh.r-mj.com/ashurack/NativeAOTStatic), [MS Native AOT docs](https://learn.microsoft.com/de-de/dotnet/core/deploying/native-aot), [chezmoi modify-template JSON merge pattern](https://fungible.codeberg.page/dotfiles/guide/templates/).
