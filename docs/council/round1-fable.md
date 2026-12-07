# Round 1 — fable

Reviewer: fable. Input: `BRIEF.md` and `docs/plans/2026-12-06-fleetcfg-design.md` (535 lines). Written independently.

**Position in one paragraph.** The design is a careful answer to a harder problem than the owner now has. Under "tailnet is the boundary, one click, don't over-engineer", three things carry most of the weight and can go: the watchdog *process* (the OS timer does its job), the hub's Tailscale sidecar and identity stack (Fleet's edge already puts apps on the tailnet), and the long-running daemon. What is left is one binary run by a timer, one small Fleet app, and a config repo.

**Facts I checked from navistudio on 2026-12-06** (they change the design, so they come first):

- Fleet's internal names (`*.int.graf3x.com`) resolve to the NAS's tailnet address and are served by Caddy over HTTPS; `https://hello-nonroot.int.graf3x.com` answered 200 from the tailnet. A plain Fleet app with `web:` is therefore already reachable from every tailnet host with TLS and no sidecar.
- Raw Fleet app ports are closed over the tailnet (mini:20100, mini:20440, nas:20002 all failed) but open on the LAN (`<nas-lan-ip>:20002` connected). So a Fleet app is *not* tailnet-only by default; see assumption 1.
- Forgejo (15.0.11) serves anonymous requests, so a repo made public on that instance needs no token.
- Neither `Graf3x/fleetcfg` (GitHub) nor `grafex/agent-config` (Forgejo) exists yet.
- Fleet auto-updates single-service apps, and can build an app from the Forgejo mirror with a health-gated deploy and rollback (`build:`).
- Codex has no user-scope drop-in config layer (user `config.toml`, profiles, and `/etc/codex/config.toml` on Unix only), so TOML merging can be postponed but not avoided.

## 1. Cut list

| Element | Design section | Verdict | What replaces it | Why |
|---|---|---|---|---|
| `fleetcfg-watchdog` binary, `heartbeat.json`, `watchdog.json`, mutual supervision | Components 2; Watchdog | CUT (jobs kept) | The OS timer runs `fleetcfg run` every 5 min as a short job. A hung run is killed by Task Scheduler's `ExecutionTimeLimit` or systemd's `TimeoutStartSec`; the next tick retries. The hub flags a silent host. | The service manager already supervises. The watchdog exists to guard a daemon we don't need. |
| `fleetcfg daemon` loop, 60 s `ls-remote` poll | Components 1; Apply cycle | CUT | Timer-driven `fleetcfg run` (fetch, plan, apply, exit). | No long-lived state to hang or leak. Convergence within 5 min of a push. |
| Versioned `bin/<v>/`, junction retarget via FSCTL, `current.json`, startup repair | Self-update | SIMPLIFY | Download next to the binary, checksum, run `<new> --selftest` (a dry-run plan of the real repo), then rename-swap: `fleetcfg` → `fleetcfg.prev`, new → `fleetcfg`. A new version that has 3 runs without a success swaps `.prev` back and marks itself bad. | A running `.exe` can be renamed on NTFS. No P/Invoke, same code on Linux. |
| ECDSA-signed `SHA256SUMS`, embedded key, `verify-release` | Self-update; Security; CI | CUT | HTTPS download from GitHub Releases plus the `SHA256SUMS` check. | Hardening beyond TLS; costs a release key and two verifier implementations. |
| `[agent] schema`, `needs-upgrade`, two-commit rollout | Manifest compatibility | CUT | Update first: the run reads only `[agent].version`, updates if it differs, and exits. Unknown keys elsewhere are a warning. | An agent that always updates before it plans never meets a manifest it can't read. |
| Tailscale sidecar, `serve.json`, userspace mode, `tsnet` fallback | Hub | CUT | One container with `web:`, reached at `https://fleetcfg-hub.int.graf3x.com`. | Fleet's edge already does this (verified). |
| Two Kestrel listeners, Unix socket | Listeners | CUT | One listener. | Only existed to work around the sidecar. |
| Caller identity (XFF → whois → StableID) | Caller identity | CUT | Nothing, plus one nearly-free check if assumption 1 holds: `/v1/*` answers only the Fleet edge's address. | Tailnet is the boundary. |
| `policy.toml`, per-host grants, StableID pins | Policy; Secrets request | CUT | The hub returns any key it holds, by name. An agent asks only for names its plan references; `when` in the config repo decides which host uses which secret. | Pinning needs a hand edit and a hub redeploy per host: the opposite of one click. |
| Tailnet ACL changes, tags, `tests` | Tailnet ACL | CUT | Nothing. No new tailnet identity is created. | Was only needed for the sidecar. |
| Probe bundle `nsprobe` | Open items | CUT | A 15-minute echo test (assumption 1). | The thing it probed is gone. |
| Each key listed in three places | Keys the hub serves | SIMPLIFY | Two, which Fleet requires: `keys:` and a compose line `FCFG_SECRET_<NAME>: ${NAME}`. The hub serves every `FCFG_SECRET_*`. | No third list to keep in step. |
| `FCFG_GIT_TOKEN` | Apply cycle 1 | CUT | Make `agent-config` public on the tailnet-only Forgejo. | Fetch no longer depends on the hub, so the first milestones need no hub at all. |
| `secrets.cache`, DPAPI, `secret_max_stale` | Apply cycle 3 | CUT | `~/.t3/service.env` is the cache. Hub down: leave it untouched and report `secrets-stale`. | The same values already sit in that file in plain text. |
| Renovate, image pinning, manual redeploys, staleness alert | Image updates | CUT | Fleet `build:` from the Forgejo mirror, or `update: { policy: auto }`. | Single-service apps qualify; Fleet does the rest. |
| Hub built as AOT | Hub | SIMPLIFY | Ordinary ASP.NET minimal API in a container. | AOT buys nothing inside an image. |
| Status forwarding, 5-min liveness pings | Status | SIMPLIFY | One `POST /v1/sync` per run: it carries the status and returns the secrets. | One call, one code path. |
| `/metrics` with ~12 series and 9 Grafana rules | Status page | SIMPLIFY | A status page with red rows. Later: three gauges and one rule ("host not OK for 1 h"). | Nobody maintains nine alert rules for five hosts. |
| T3 restart when idle (thread and workflow scan, launcher restart) | Apply cycle 5 | SIMPLIFY (defer) | Never restart T3 in v1; report `t3 restart needed`. | Most fragile logic in the doc, and it only matters when a secret value changes. |
| `[hosts]` roles and expected T3 mode | Manifest | SIMPLIFY | An unlisted host gets everything that has no `when`. `[hosts]` lists exceptions only. T3 mode is detected. | A new host should need no repo edit. |
| `[tools.*]` candidates, globs, `min_version`, `version_cmd` | Rules | SIMPLIFY | Built-in resolver: T3's bundled binary, then PATH. An ensure whose `check` errors is skipped. | Same outcome without a configuration language for it. |
| `[[ensure]]` | Manifest | KEEP (M5) | — | The only way to register plugins (owner decision). |
| `conflict-unowned`, `fleetcfg adopt`, `adopt = "replace"` | Rules | SIMPLIFY | Always back up, then replace, and print what was replaced. | Sync is one-way; a per-host `adopt` step is manual setup. |
| Fight detector and lockout | Failure handling | CUT | Re-apply each run and show a drift count. | Rare, and the count already shows it. |
| Subcommands `daemon`, `diff`, `doctor`, `pause`, `resume`, `restore`, `adopt`, `install`, `uninstall`, `verify-release` | Components 1 | SIMPLIFY | Four: `run`, `apply [--dry-run] [--from-dir]`, `status`, `exec`. Pausing is a `pause` file. Install and uninstall live in the two scripts. | Each removed command is code, tests and docs. |
| Task XML template, two tasks, `run-hidden` launcher, Job Objects | Stack; decision 10 | SIMPLIFY | `install.ps1` registers one per-user task with `Register-ScheduledTask` (logon trigger, 5-min repeat, `IgnoreNew`, 15-min limit). No window via the `consoleAllocationPolicy=detached` manifest entry. | PowerShell already wraps Task Scheduler. See assumption 2 for the fallback. |
| Keyed arrays for T3 `env[]` and `headers[]` | Rules | SIMPLIFY | Objects merge by key; arrays, and each `mcpServers.<name>`, are owned whole. | Hand-added env entries on a managed server are not a real case. |
| `t3-settings` validator (six rules), `redacted-by-t3` | T3 specifics | SIMPLIFY | Two rules: the merged file must parse, and a `${…}` value must carry `sensitive: false`. | Those two prevent silent T3 breakage and are nearly free. |
| Atomic write, backup, last-applied set | Apply cycle 4; Rules | KEEP | — | T3 falls back to defaults on a bad file, and removing a key is part of "converges". |
| Codex `config.toml` merge: Tomlyn syntax tree, TOML 1.0 emitter check, Rust CI check, `CODEX_HOME` validation, `codex-env-names` | Stack; Apply cycle 4; Testing | SIMPLIFY (defer, M6) | v1 reaches Codex through `AGENTS.md`, skills, T3 `mcpServers` and ensures. | The hardest engine in the doc, and no manifest example uses it. |
| `fleetcfg.skill.toml`, `SOURCES.toml` as agent inputs | Config repo; Rules | SIMPLIFY | Exceptions go in the manifest (`[skill.<name>]` with `to`, `when`). `SOURCES.toml` stays as a note the agent never reads. | Two fewer formats to parse. |
| Vendored skills copied to both folders, `.fleetcfg` marker | Rules | KEEP | — | Core purpose. |
| Non-secret env vars (HKCU, `environment.d`) | Secrets delivery | CUT | Nothing. | No example needs it. |
| Secret delivery to `service.env` and child env only | Secrets delivery | KEEP | — | The only channel T3's `${NAME}` expansion reads. |
| Container profiles rendered by the host, `tag:fleetcfg-container` | Containers | CUT | The container runs `fleetcfg exec -- <cmd>` and reaches the repo and hub itself through the host's tailnet route. `--from-dir` stays as the offline path. | No host-side agent or tag needed per container. |
| `fleetcfg exec`, `apply --from-dir` | Components 1 | KEEP | — | The container story. |
| OCI image | Decision 7; Nix | SIMPLIFY | No image. Two Dockerfile lines add the release binary. | Nothing to publish or update. |
| Nix build from source, `dockerTools` image, `nixosTests` | Nix | SIMPLIFY (M7) | A flake that wraps the release binary with `autoPatchelfHook`, and a 20-line module (timer). Self-update turns itself off when the binary is read-only. | The design's own fallback; skips the AOT-in-Nix spike. |
| linux-arm64 asset | CI | SIMPLIFY | Add when a host needs it (confirm the NAS is x64). | One fewer runner. |
| Old-glibc build container, AOT smoke tests | CI | KEEP | — | Linux and containers break without it. |

## 2. Minimum viable v1

**Binaries.** One program, `fleetcfg`, built AOT for win-x64 and linux-x64. One container, `fleetcfg-hub`, a single-service Fleet app.

**Formats.** `fleetcfg.toml` (the manifest, read through Tomlyn's untyped model), JSON fragments, `state.json`, and T3's `service.env`. Nothing else.

**Config repo** (`grafex/agent-config`, public on the tailnet-only Forgejo):

```
fleetcfg.toml            [agent] version, [hub] url, files, merges, ensures, exceptions
instructions/AGENTS.md   -> ~/.codex/AGENTS.md, ~/.claude/rules/fleetcfg-agents.md
skills/<name>/           -> ~/.agents/skills, ~/.claude/skills
fragments/*.json         -> managed keys in ~/.claude/settings.json, ~/.t3/userdata/settings.json
```

**One run** (`fleetcfg run`, every 5 minutes, also at logon or boot):

1. If the last update never produced a success in 3 runs, swap back to `fleetcfg.prev`.
2. `git fetch` the repo (60 s timeout).
3. Read `[agent].version` only. If it differs from the running version: download, checksum, selftest, swap, exit.
4. Plan: evaluate `when`, diff files and managed keys.
5. `POST /v1/sync` to the hub with the status of the previous run and the secret names the plan references. Write returned values to `~/.t3/service.env`.
6. Apply each target (backup, merge, validate, atomic rename). Run ensures only when the commit changed.
7. Write `state.json`.

**Install, per host.** No arguments and no edited files: the repo URL is a compiled-in default (`FLEETCFG_REPO` overrides it), and the hub URL comes from the manifest.

| Target | Command |
|---|---|
| Windows | `irm https://github.com/Graf3x/fleetcfg/releases/latest/download/install.ps1 \| iex` |
| Linux | `curl -fsSL https://github.com/Graf3x/fleetcfg/releases/latest/download/install.sh \| sh` |
| Docker | `ADD --chmod=755 https://github.com/Graf3x/fleetcfg/releases/latest/download/fleetcfg-linux-x64 /usr/local/bin/fleetcfg` and `ENTRYPOINT ["fleetcfg","exec","--"]` |
| NixOS (M7) | `services.fleetcfg.enable = true;` |

The script downloads the binary to `~/.fleetcfg/bin/`, registers the timer (one per-user scheduled task, or a `systemd --user` timer with linger), runs once and prints the status. It needs no elevation on Windows. Existing hosts get it through one T3 `delegate_task` each, since there is no SSH.

**Secrets.** The owner sets a value in Fleet's key store and grants it to `fleetcfg-hub`. The hub bundle maps it as `FCFG_SECRET_<NAME>`. Each run, an agent asks the hub at `https://fleetcfg-hub.int.graf3x.com/v1/sync` for the names its plan references and writes them to `~/.t3/service.env` (0600, or an ACL for the user on Windows) and into the environment of ensure commands and `exec` children. There is no policy file, no token and no cache. If the hub is down, the file is left as it is.

**Upkeep.** Config: push to `agent-config`. fleetcfg itself: set `[agent] version = "latest"` (checked hourly) for zero touch, or a fixed version to freeze the fleet. The hub: Fleet rebuilds or updates it. Status: one page on the hub, one row per host, red when a host fails or is silent for 30 minutes.

**Left out of v1:** Codex `config.toml` merge, T3 restarts, metrics, NixOS, linux-arm64, per-host secret scoping.

## 3. Milestones

| # | Ships | Acceptance test |
|---|---|---|
| M1 | Apply engine, local only: `fleetcfg apply --from-dir <repo> [--dry-run]` with files, skills, JSON merge, removal tracking, backups, atomic writes. AOT binaries from CI. | On a fixture repo and a fake home, a second apply writes nothing; deleting a key from a fragment removes it from the target while a hand-added key survives. |
| M2 | One-command install: `install.ps1`, `install.sh`, the timer, `git fetch`, a GitHub release. | On a clean Windows host and a clean Linux VM, run the one-liner, push a new skill to `agent-config`, and it appears in both skill folders within 5 minutes with no window shown. |
| M3 | Self-update and hang recovery. | Bumping the pin moves every host to the new version within 10 minutes; a release whose selftest fails leaves hosts on the old version reporting `update-failed`; a run forced to sleep forever is killed at the limit and the next tick succeeds. |
| M4 | Hub: secrets and status. | After a key is set, granted and the hub deployed, a host's `service.env` holds it within one cycle and the page shows every host green; disabling one host's task turns its row red within 30 minutes. |
| M5 | Ensures and containers: plugin registration, `fleetcfg exec`. | A declared Claude plugin shows as installed in `claude plugin list --json` on a fresh host; a `debian:12-slim` container with the two Dockerfile lines starts its command with skills in place and the secret in its environment. |
| M6 | Codex `config.toml` managed keys (behind the Tomlyn spike). | A managed key is added, changed and removed with every comment in the file byte-identical, and Codex loads the result. |
| M7 | Nix flake and NixOS module. | A NixOS VM with the module enabled applies the fixture repo and never attempts a download when the pin changes. |

Self-update comes third on purpose: once it works, every later milestone reaches the fleet without touching a host again.

## 4. Riskiest assumptions

**1. The hub can tell the Fleet edge from a LAN client.** Raw Fleet ports are open on the LAN (verified), so without a check anyone on the LAN can read every secret over plain HTTP. The cheap fix depends on the container seeing the real source address.
Check (15 minutes): redeploy the idle `reachtest` app with a page that echoes the remote address and headers. Request it through its `int.graf3x.com` name and directly at the LAN address and port. If the two are distinguishable, the hub answers `/v1/*` only for the edge. If not, the owner picks: accept LAN exposure, or one shared token typed into the install command.

**2. A 5-minute per-user scheduled task can replace the daemon and the watchdog on Windows.** Four things must hold: no window flashes on each run, `ExecutionTimeLimit` kills a hung run and its children, a running `.exe` can be rename-swapped, and all of it works on the oldest Windows build in the fleet (the manifest entry needs 24H2 or later, per the design; navistudio is on 26200).
Check (1 hour): a 20-line AOT program that sleeps on request, registered by the draft `install.ps1` on navistudio and, through `delegate_task`, on minisserver. Watch for a flash, let one run pass the limit, rename the binary mid-run. Fallbacks, in order: a windowless twin `fleetcfgw.exe` built from the same source; a second task running `fleetcfg watchdog` from the same binary.

**3. Bootstrap needs no credentials anywhere.** That requires the GitHub repo to be public (release assets download without a token), the Forgejo repo to allow anonymous reads, and a plain container on a tailnet host to reach `*.int.graf3x.com` through the host without joining the tailnet.
Check (20 minutes): create both repos, attach a dummy release asset, then on each host fetch the asset and run `git ls-remote` with the credential helper disabled; on one Windows and one Linux host run `docker run --rm curlimages/curl -sI https://git.int.graf3x.com`. If the source must stay private, the hub proxies release assets, and install then depends on the hub.

Next in line, cheaper and lower risk: Tomlyn's untyped model under AOT (a hello-world publish), and Fleet building a .NET image on mini.

## 5. Open disagreements

- **REOPENS: watchdog responsibilities.** Its three jobs stay (self-update, hang recovery, fleet status); the separate process goes. If the council wants a supervisor anyway, make it a subcommand of the same binary, not a second program.
- **REOPENS: secrets policy and grant location.** The broker and Fleet's key store stay. `policy.toml` and per-host grants go: any tailnet caller that asks for a key by name gets it. This is weaker than the design and is the direct reading of "the tailnet is all the security I am worried about".
- **REOPENS: secrets from Fleet's key store.** Kept, but it is the one place upkeep is not "push to the repo": a new secret costs the owner a value entry at `/keys` plus a two-line hub bundle edit and a redeploy. One click would need the hub to own its own store, which duplicates Fleet. I recommend keeping Fleet's store; the owner should know the cost.
- **REOPENS: Windows run mode.** Still a per-user scheduled task, but one task on a timer instead of two always-on tasks. Headless hosts still need auto-logon.
- **REOPENS: drift policy on first apply.** The design refuses to overwrite an existing unowned file until `fleetcfg adopt`. I replace with a backup instead. Fold NaviStudio's `~/.codex/AGENTS.md` into the repo before its first run.
- **REOPENS: opt-in per host.** The design defaults to opt-in. One click needs the reverse: a new host gets the common set with no repo edit, and `when` excludes.
- **REOPENS: containers.** Both modes stay (`exec` and `--from-dir`). The published OCI image and host-rendered profiles go, and Nix moves to the last milestone, packaged from the release binary.
- **REOPENS: source hosting.** GitHub with a Forgejo mirror stands, but one-click install needs the GitHub repo public and the config repo public on Forgejo. Neither was stated.
- **REOPENS (soft): .NET AOT.** Keep it. It is the source of most build cost (a native runner per OS, the glibc floor, no musl, the libssl dependency). If M1 shows real AOT pain, a self-contained single-file build is the fallback: one runner, and Alpine works.
- **Not a reopening, but the owner should decide:** "tailnet is the boundary" is not literally true for a Fleet app, because its port is also open on the LAN (assumption 1).
- **Unchanged:** one-way sync, vendored skills, managed keys only, the name, Forgejo as the config home.

Sources for the two external facts: [Codex config basics](https://developers.openai.com/codex/config-basic), [Codex managed configuration](https://developers.openai.com/codex/enterprise/managed-configuration), [Windows console allocation policy](https://learn.microsoft.com/en-au/windows/console/console-allocation-policy).
