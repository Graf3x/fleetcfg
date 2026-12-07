# fleetcfg design (v2, simplified)

Date: 2026-12-06
Status: approved direction, not yet implemented. This replaces the v1 design (commit b45bfbf), which is still in git history.
How it was decided: a three-model council (Astra 6.2, Fable 5.2, Opus 5.5) worked through it in two rounds. Their files are in `docs/council/`.

## North star

> "near or totally one click to set up and maintain … ran on my tailnet which is all the added security I am worried about right now"

- **Setup:** one command per host, with no arguments and no files edited by hand.
- **Upkeep:** change config by pushing to the config repo. Upgrade fleetcfg by bumping one version string in that same repo.
- **Security:** the tailnet is the boundary. Nothing goes on top of it unless it is close to free.
- **Complexity:** every moving part has to earn its place. If git, Forgejo, Fleet, T3 or the OS scheduler already does a job, fleetcfg doesn't do it again.

## What it does

fleetcfg makes coding-agent config the same across NaviStudio, LainSkylake and MinisServer (Windows), any Linux host, and Docker or Nix-built containers. That config covers:
- skills;
- global instructions;
- managed keys in Claude, T3 and similar settings files;
- MCP servers, delivered through T3;
- Claude plugin and Codex marketplace registrations;
- the secrets those MCP servers need.

Sync is one-way: the config repo is the only source. fleetcfg owns only what it declares and never touches anything else.

**Why build it rather than adopt something.** T3 has no cross-environment sync. The t3-fleet project is Node-only and has no Windows support. chezmoi's `modify_` templates are stateless, so a key deleted from the repo could never be pruned from a host, and pruning is the core of this tool. Theo's lesson from his own abandoned sync tool applies: keep the scope narrow.

## Shape

```
          push                              tarball (anonymous, HTTPS)
owner ───────────▶ Forgejo grafex/agent-config ◀──────────────┐
                    (public, tailnet-only)                     │
                                                               │
GitHub Graf3x/fleetcfg ── release assets (anonymous) ──▶  fleetcfg  (one AOT binary per host,
  (public, CI builds)                                          │      run by the OS timer every 5 min)
                                                               │  POST /v1/sync: status in, secrets out
                                           fleetcfg-hub ◀──────┘
                          (one Fleet container, https://fleetcfg-hub.int.graf3x.com)
```

There are two programs: the `fleetcfg` agent and `fleetcfg-hub`. There is no watchdog process, no daemon, no sidecar, no signing and no policy file.

## Decisions

| # | Topic | Decision | Replaces (v1) |
|---|---|---|---|
| 1 | Runtime | `fleetcfg run` is a one-shot fired by the OS timer every 5 min. The OS time limit (15 min) kills a hung run. | daemon + separate watchdog + heartbeat + phase deadlines |
| 2 | Config fetch | Anonymous Forgejo API: one call for the head commit, then download `/archive/<sha>.tar.gz` and unpack it with the .NET built-in libraries. No git or token is needed on hosts or in images. | `git fetch` with a token from the hub |
| 3 | Manifest | `fleetcfg.jsonc`, parsed by System.Text.Json with comments and trailing commas allowed. Fragments are strict JSON. | TOML through Tomlyn |
| 4 | Secrets | The hub exports only the named Fleet keys it declares. The agent writes them to `~/.t3/service.env` and into `fleetcfg exec` child environments. With the hub down, the last `service.env` stays in place. | secrets cache, `secret_max_stale` |
| 5 | Hub access | Through Fleet's tailnet-only edge only. The hub answers `/v1/*` only from the edge's source address. **If spike S1 shows it can't tell edge from LAN traffic, the owner accepts LAN exposure (decided 2026-12-06), and the check is turned off.** | Tailscale sidecar, whois, StableID pinning, `policy.toml`, ACL tags |
| 6 | Self-update | `agent.version` in the manifest pins an exact release. The update checks SHA256SUMS, runs `selftest` on the candidate, then swaps it in by renaming. The old binary judges the new one's first run, and Main reverts to `.prev` after 3 failed runs. | signed manifests, watchdog-managed update, external mode on NixOS |
| 7 | Takeover | The first time fleetcfg writes over an existing unowned file, it backs the file up and then replaces it. | `conflict-unowned` plus a manual `fleetcfg adopt` |
| 8 | Linux build | AOT `linux-x64` built in `debian:12` (glibc 2.36, needs libssl3). Nix images patch the release binary with `autoPatchelfHook`. | old-glibc builds, Nix package, NixOS module |
| 9 | Codex `config.toml` | Not in v1. It becomes milestone M6, built only when the owner names a key, and only after a TOML syntax-tree spike. | v1 TOML merge with Codex validation |
| 10 | T3 refresh | v1 never restarts T3. It reports `t3: restart pending` when `service.env` or managed T3 settings change. | restart when idle through the service manager |
| 11 | Alerts | v1 has a status page with red rows and no push alerts. | `/metrics` scraped by Grafana, plus alert rules |
| 12 | Hosts | Every host gets the `default` role. The manifest's `hosts` map adds roles. Unknown hosts still converge. | opt-in per host |
| 13 | Repos | `Graf3x/fleetcfg` is public on GitHub, pull-mirrored to Forgejo. `grafex/agent-config` is public on the tailnet-only Forgejo and never holds a secret (decided 2026-12-06). | private config repo plus a token |
| 14 | Headless Windows | lainskylake and minisserver auto-logon (confirmed 2026-12-06), so a per-user InteractiveToken task fires after a reboot, the same as T3's own service. | unchanged |

## The agent: `fleetcfg`

A single Native AOT binary built for `win-x64` and `linux-x64`. `linux-arm64` will be added when a host needs it.

| Command | Purpose |
|---|---|
| `fleetcfg run` | What the timer runs. It takes a lock (or exits if one is held), checks the revert counter, fetches, self-updates if pinned to a different version, plans, syncs with the hub, applies, then writes `state.json`. |
| `fleetcfg apply --from-dir <dir> [--home <dir>] [--dry-run]` | The engine alone, with no network. Used by tests, CI and debugging. |
| `fleetcfg status` | Prints `state.json`: commit, per-target results and pending notes. |
| `fleetcfg exec -- <cmd> [args]` | Fetches, applies, gets secrets from the hub and execs `<cmd>` with them in its environment. This is the container entrypoint. |
| `fleetcfg selftest --from-dir <dir>` | Parse and plan only. The old binary runs this against the candidate before swapping. |
| `fleetcfg install` / `uninstall` | Registers or removes the per-user task or `systemd --user` timer. It can be re-run safely and leaves exactly one job. |

State lives in `~/.fleetcfg/`:
- `bin/` holds the binary and `.prev`;
- `repo/<sha>/` holds the current and last-good snapshots;
- `state.json` records the last-applied set and results;
- `backups/<timestamp>/`;
- `run.lock` and `log.txt`, capped at 1 MB with one rollover.

### Scheduling

- **Windows.** A per-user task named `fleetcfg`, InteractiveToken logon. Settings:
  - triggers: at logon, plus every 5 min indefinitely;
  - `MultipleInstancesPolicy=IgnoreNew`;
  - `ExecutionTimeLimit=PT15M`. Task Scheduler then kills only `fleetcfg` itself, not its children (spike S2 measured this). Every child the agent starts has its own timeout and is killed with `Process.Kill(entireProcessTree: true)`;
  - battery stop and battery no-start both off.

  The task runs windowless, either through `consoleAllocationPolicy=detached` in the app manifest or through a WinExe twin; spike S2 picks one. It is registered from XML through `schtasks /Create /XML`, with no elevation.
- **Linux.** `~/.config/systemd/user/fleetcfg.service` (`Type=oneshot`, `TimeoutStartSec=15min`) and `fleetcfg.timer` (`OnBootSec=1min`, `OnUnitActiveSec=5min`), plus `loginctl enable-linger`. If linger can't be set without root, the installer says so and prints the single command.

### Fetch

1. `GET https://git.int.graf3x.com/api/v1/repos/grafex/agent-config/branches/main`, then read `commit.id`.
2. If that SHA equals the last applied one and the daily drift check isn't due, apply from the cached snapshot. Every run repairs drift, so an unchanged SHA still runs the apply. The network check is cheap.
3. Otherwise, download `GET …/archive/<sha>.tar.gz` and unpack it with `GZipStream` and `TarReader` into `repo/<sha>.tmp`, then rename that to `repo/<sha>`. Keep the current snapshot and the last-good one, and delete the rest.
4. If the repo can't be reached, apply the last-good snapshot and report `stale`.

### Manifest (`fleetcfg.jsonc`)

```jsonc
{
  "agent": { "version": "0.3.0", "schema": 1 },        // frozen bootstrap object; parsed first
  "hub": "https://fleetcfg-hub.int.graf3x.com",
  "hosts": { "navistudio": ["command-center"] },        // extra roles; every host also has "default"
  "tools": {
    "codex": { "candidates": ["~/.t3/tools/codex/*/bin/codex{,.exe}", "PATH:codex"], "minVersion": "0.174.0" }
  },
  "files": [
    { "src": "instructions/AGENTS.md", "dest": "~/.codex/AGENTS.md", "when": { "tools": ["codex"] } },
    { "src": "instructions/AGENTS.md", "dest": "~/.claude/rules/fleetcfg-agents.md", "when": { "tools": ["claude"] } }
  ],
  "skills": { "src": "skills", "to": { "agents": "~/.agents/skills", "claude": "~/.claude/skills" } },
  "merges": [
    { "file": "~/.claude/settings.json", "fragment": "fragments/claude-settings.json", "when": { "tools": ["claude"] } },
    { "file": "~/.t3/userdata/settings.json", "fragment": "fragments/t3-settings.json", "validate": "t3-settings" }
  ],
  "ensures": [
    { "tool": "codex", "check": ["{codex}", "plugin", "marketplace", "list"], "match": "cursor-plugins",
      "run": ["{codex}", "plugin", "marketplace", "add", "cursor/plugins"], "timeout": "2m" }
  ]
}
```

Config repo layout: `fleetcfg.jsonc`, `instructions/`, `skills/<name>/` (own skills and vendored ones, the latter listed in `skills/SOURCES.md`) and `fragments/`.

### Rules (the engine, milestone M1)

- **`when`.** Matches on `os`, `roles`, `hosts` and `tools`.
  - **Tool presence.** For `when` and for files and merges, a tool counts as present if its CLI is on PATH or its config directory (`~/.claude`, `~/.codex`, `~/.t3`) exists. Ensures are stricter on purpose: they need a `tools.<name>.candidates` entry that resolves and meets `minVersion`.
  - **When a `when` turns false.** A file or merge target stays in place, and its ownership record is kept. A skill that is no longer selected for this host is pruned.
- **Files.** Whole files are owned. The first takeover of an existing file with different content backs it up first. `~/.claude/CLAUDE.md` is never a target.
- **Skills.** Each skill folder is copied to every destination in `skills.to`; the optional `fleetcfg.skill.json` can set `to` or `roles`. Folders fleetcfg created get a `.fleetcfg` marker, and only marked folders are ever deleted. A skill removed from the repo is removed from the host.
- **Merges.**
  - Objects merge by key, and a scalar leaf is owned. Arrays are owned whole. Each `mcpServers.<name>` entry is owned whole.
  - Keys outside the fragment are never touched.
  - `state.json` records the last-applied leaf paths per target, so a key removed from a fragment is pruned from the host.
  - Targets must be strict JSON; a target with comments is refused and reported, not written.
- **Writes.** Every write follows the same steps:
  1. Re-read the target.
  2. Back it up if it isn't already owned.
  3. Merge.
  4. Validate by parsing the candidate, then run the consumer check.
  5. Write a temp file in the same directory and flush it to disk.
  6. `File.Move(tmp, dest, overwrite: true)`.

  If anything fails, the target stays byte-identical and the run moves on to the next target.
- **`t3-settings` validator** (from v1, still true):
  - Server names must match `^[a-z][a-z0-9_-]*$`, be at most 48 characters, and not be `t3-code` or `t3-code-direct`.
  - Transport must use the canonical shape `{type, command, args, env:[{name,value,sensitive}]}` or `{type:"http", url, headers:[…]}`. The map shape is rejected.
  - Every `env` or `headers` value must be either a `${NAME}` reference or a literal that passes the secret-like scan (so `NODE_ENV=production` is allowed). `oauth.clientSecret` must always be a reference. All of them must have `"sensitive": false`. With `sensitive: true`, T3 moves the value into its secret store and fleetcfg would see permanent drift.
  - Names in `env` and `headers` must not repeat.
  - Entries T3 has redacted, and that fleetcfg doesn't own, are left alone.
- **Secrets in config.** Only `${NAME}` references in the T3 fragment. Any other fragment that contains `${`, or any literal secret-looking value, fails validation for the whole commit.
- **Claude instructions.** These are written as the user-level rule `~/.claude/rules/fleetcfg-agents.md`, a real file rather than a symlink and with no `paths` frontmatter. Codex gets `~/.codex/AGENTS.md`.
- **Claude plugins.** Declared through `enabledPlugins` and `extraKnownMarketplaces` in the Claude fragment. For each enabled plugin, fleetcfg also generates an ensure:
  - check: `claude plugin list --json` shows the plugin installed;
  - run: `claude plugin marketplace add`, if the marketplace is missing, then `claude plugin install <id> --scope user`.
- **Ensures.** Each ensure is checked when the commit changes and once a day; `run` happens only when `check` fails. A tool that is missing or older than `minVersion`, or a `check` that fails with a usage error, is reported as `skipped`, never as failed. A hung command is killed with its process tree at `timeout`.
- **Schema gate.** `agent` is parsed before anything else. If `schema` is newer than the binary supports, the run self-updates to `agent.version` and doesn't apply. It never half-applies a commit.

### Self-update (milestone M3)

1. The manifest's `agent.version` differs from the running version.
2. Download `fleetcfg-<rid>` and `SHA256SUMS` from the GitHub release `v<version>` and check the hash.
3. Run `candidate selftest --from-dir repo/<sha>` with a 2-minute limit. A failure records `update-failed:<version>` and leaves the current binary in place; that version isn't retried until the pin changes.
4. Rename `bin/fleetcfg` to `bin/fleetcfg.prev` and the candidate to `bin/fleetcfg`. A running Windows exe can be renamed but not overwritten; spike S2 confirms this. Then the old process runs `bin/fleetcfg run --trial` once and waits. If the trial fails or times out, the old process swaps back.
5. As a backstop, `Main` checks `state.json`: after 3 consecutive *binary* failures since a swap, it restores `.prev`. A binary failure is a crash, an unhandled exception or a time-limit kill. Config, network and hub errors never count. The residual case is a release that hangs before it reaches `Main`. That is fixed by re-running the install line through T3 `delegate_task`, which is acceptable for five hosts.

### T3 specifics (kept from v1)

- `~/.t3/userdata/settings.json` falls back silently to defaults if the file is invalid. Writes must therefore be atomic and validated.
- `~/.t3/service.env` uses T3's `parseEnv` format with quoted values. It is written atomically, with mode 0600 on Linux and a current-user-only ACL on Windows. Names in the file that fleetcfg doesn't own are preserved. The launcher reads the file only when it starts, so v1 reports `t3: restart pending`. The reserved names `PATH`, `T3CODE_HOME` and `T3_BOOT_SERVICE_UNIT` are refused.
- Don't use T3 managed policy. NaviStudio runs T3 inside the desktop app and is never restarted by fleetcfg.
- **Desktop-mode hosts (DEPENDS ON S5).** If desktop T3 never reads `service.env`, fleetcfg also sets the exported names as user environment variables on those hosts, and the change takes effect when T3 is next relaunched.
- **Hub placement.** The hub's `fleet.yaml` pins it to host `mini`, the host spike S1 tests.

## The hub: `fleetcfg-hub` (milestone M4)

A single ASP.NET minimal-API container deployed as a Fleet app (`fleet.yaml` plus `compose.yaml`). It has a `web:` route on the `int` edge and no `publish:` (an app that holds keys gets no public route).

- `keys:` in `fleet.yaml` declares each exported secret by name. The owner runs `fleet-key set` and `fleet-key allow <KEY> fleetcfg-hub`. The hub exports only those names, never its whole environment.
- `POST /v1/sync` takes `{host, os, version, commit, results[], pending[]}` and returns `{secrets: {NAME: value}}` for the names the host asked for that the hub has.
- `GET /` is the status page. It has one row per host: last seen, version, commit and errors. A row turns red when last seen is more than 30 minutes ago, or when the host is on a commit or version that doesn't match. Status is kept in memory plus `./data/status.json`.
- **Edge fence.** `/v1/*` answers only when `RemoteIpAddress` equals the configured edge address. The address comes from config (`FCFG_EDGE_ADDR`); empty means the fence is off, which is the owner's accepted fallback.
- **Rotation.** `fleet-key set`, then whichever Fleet action delivers the new value. Spike S1 finds out which (restart or redeploy), and the runbook records it.
- **Hub down.** Config still converges, `service.env` keeps its last values, and `exec` containers whose secrets can't be fetched start without them and print a warning.

## Install (milestone M2)

```powershell
irm https://github.com/Graf3x/fleetcfg/releases/latest/download/install.ps1 | iex
```
```sh
curl -fsSL https://github.com/Graf3x/fleetcfg/releases/latest/download/install.sh | sh
```

Either script:
1. downloads the binary;
2. checks it against SHA256SUMS;
3. copies it to `~/.fleetcfg/bin`;
4. runs `fleetcfg install`, which registers the timer;
5. runs `fleetcfg run` once in the foreground so the user sees the result.

Only the config repo URL is compiled in. The hub URL comes from the manifest's `hub`, so moving the hub is a push. `FCFG_REPO` and `FCFG_HUB` override both, for tests. Re-running the install line also repairs a host whose `bin/fleetcfg` went missing between the two update renames. On a remote Windows host with no SSH, the same line is run through T3 `delegate_task`.

## Containers (milestone M5)

```dockerfile
COPY --from=ghcr.io/graf3x/fleetcfg:0.3.0 /fleetcfg /usr/local/bin/fleetcfg   # or ADD the release asset
ENTRYPOINT ["fleetcfg", "exec", "--"]
```

`exec` applies into the container's own home, then execs the command. It never self-updates: the container follows its image version, and a mismatch with `agent.version` is reported as a note. Base images must have glibc 2.36 or later, libssl3 and CA certificates. On `debian:12-slim`, add `apt-get install -y --no-install-recommends libssl3 ca-certificates`. Containers must use their host's DNS resolver (Docker's default), because `*.int.graf3x.com` is not in public DNS. For Nix-built images, a README snippet wraps the release binary with `autoPatchelfHook`. Long-lived workloads that need later pushes are restarted to pick them up; live reconciliation is deferred.

## Builds and releases

- GitHub Actions run on a `v*` tag.
- `win-x64` is built on `windows-latest`, and `linux-x64` inside a `debian:12` container. Both are published with `PublishAot` and warnings treated as errors.
- Assets: `fleetcfg-win-x64.exe`, `fleetcfg-linux-x64`, `SHA256SUMS`, `install.ps1` and `install.sh`.
- `release.yml` also pushes the public image `ghcr.io/graf3x/fleetcfg-hub:<version>`. `deploy/hub/compose.yaml` references that image, so Fleet only pulls it.
- GitHub is the only release origin, with a pull mirror to Forgejo.

## Source layout

```
src/Fleetcfg/          agent (console, AOT)
src/Fleetcfg.Hub/      hub (ASP.NET minimal API)
tests/Fleetcfg.Tests/  xUnit; engine tests use temp dirs as fake homes
install/               install.ps1, install.sh, fleetcfg-task.xml template
deploy/hub/            fleet.yaml, compose.yaml, Dockerfile
docs/                  design, plan, runbook, council notes
```

## Milestones

| # | Ships | Acceptance test |
|---|---|---|
| M0 | Spikes S1–S5 (below) | Each spike's result is written into `docs/spikes.md`, and this design is updated where a result changes it. |
| M1 | Local engine: `apply --from-dir`, covering files, skills, JSON merge with pruning, takeover backup, atomic writes, the T3 validator and `state.json`. CI builds both AOT binaries. | On a fixture repo and a fake home: a second apply writes nothing; dropping one key and one skill from the repo removes only those; a hand-added top-level key stays byte-identical (a hand-added value nested inside a managed object keeps its value, but its formatting may change, ruling R8); a bad T3 fragment leaves the file byte-identical. |
| M2 | `run`: anonymous tarball fetch, `install`/`uninstall`, `install.ps1` and `install.sh`, `status`, releases. | On clean Windows and Linux profiles, the one-liner alone is enough. A skill pushed to `agent-config` appears in both skill folders within 5 min with no window. Re-running the installer leaves one job. After a reboot of a headless worker, the next tick applies. |
| M3 | Self-update: version pin, checksum, selftest, rename-swap, trial run, revert after 3 failures, time limit. | Bumping the pin moves every host within 10 min. A release whose selftest fails is never swapped in. A release that crashes on its trial is swapped back. A run forced to hang is killed and the next tick succeeds. |
| M4 | Hub: Fleet bundle, `/v1/sync`, status page, edge fence, `service.env` writing. | After `fleet-key set` + `allow` (and the restart or redeploy S1 identified), the host's `service.env` holds the value within one cycle, and the T3 MCP server using `${NAME}` works after a T3 restart. A raw-LAN request gets 403 (or the fence is documented as off). A host with its task disabled turns red within 30 min. |
| M5 | Plugin and Codex marketplace ensures, plus `exec` for containers. | With an empty plugin cache, a declared plugin is reinstalled on all three Windows hosts and loads next session. A host with only an old Codex reports `skipped`. A `debian:12-slim` container starts its command with skills in place and the secret in its environment. |
| M6 | Optional, each built only on a named need: Codex `config.toml` keys, T3 restart when idle, push alerts, Nix flake, arm64, live container reconciliation. | Defined when the need is named. |

## Milestone-0 spikes

| # | Spike | Time | Decides |
|---|---|---|---|
| S1 | Deploy an echo app on Fleet with `web:`. Record the remote address and headers it sees through `*.int.graf3x.com` and directly on the raw LAN port. Rotate a canary key and record whether a restart or a redeploy delivers it. | 30 min | Whether the edge fence works (else it's off, per the owner); the rotation runbook. |
| S2 | Register a sleeper AOT exe as a per-user task on all three Windows hosts (remote hosts through `delegate_task`). Check each of the following: no elevation is needed; no window appears (`consoleAllocationPolicy` vs a WinExe twin); the time limit kills the child tree; a running exe can be rename-swapped; the task fires after a reboot with auto-logon. Record the Windows build on each host. | 1 h | Windows scheduling and windowless approach; whether the rename-swap works. |
| S3 | Create both repos public. From every host, and from a plain container on one Windows and one Linux host: call the anonymous branch API, download the tarball, and download a release asset. | 20 min | Credential-free bootstrap. |
| S4 | Build an AOT hello that does an HttpClient HTTPS call, GZip plus TarReader, and System.Text.Json source-gen with comments. Publish it with warnings as errors and run it on `debian:12-slim`, fleet-mini and grafexnas. Record architecture and glibc. | 1 h | The AOT baseline; whether arm64 is needed. |
| S5 | Check whether T3 picks up `mcpServers` edits without a restart, whether `service.env` needs a launcher restart, and whether `claude plugin install` and `codex plugin marketplace add` run without prompts from a task. | 30 min | How loud "restart pending" should be; the shape of M5. |

## Out of v1 (deferred, not forgotten)

- Codex `config.toml`
- T3 restart when idle
- metrics and alerts
- a Nix flake or module
- linux-arm64
- live reconciliation of long-lived containers
- JSONC merge targets
- MCP servers outside T3
- a fight detector
- per-host secret grants
- release signing
