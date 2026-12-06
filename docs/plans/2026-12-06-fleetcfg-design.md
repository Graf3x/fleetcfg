# fleetcfg design

Date: 2026-12-06
Status: approved design, revised after review; not yet implemented. See "Open items / verify first" before starting.

## Purpose

Keep coding-agent configuration identical, where intended, across every machine and container: skills, instruction files, Claude Code / Codex / T3 Code settings, plugin marketplace registrations and MCP servers (through T3, which also reaches Grok Build; see Rules). Grok Build (formerly Cursor) picks up skills from the shared skill folders; its own settings files are not v1 targets. Machines in scope:

- NaviStudio, LainSkylake and MinisServer: Windows, T3 Code linked environments.
- Linux hosts, including NixOS.
- Docker containers on glibc 2.36 or newer (the floor set by the release build image), and Nix-built containers. Alpine and other musl images are not supported in v1.

One git repository is the only source of truth. A small Native AOT agent on each machine pulls it and applies it. A watchdog keeps the agent alive and up to date. A hub running as a Fleet app hands out secrets and collects status.

### Why build this

- T3 Code has no cross-environment sync. Its architecture doc calls "All environments" "not a durable global default or sync promise". Upstream sync proposals were closed unmerged: PR #24377, issue #44089 and discussion #15823.
- The closest prior art, MartinPTielemans/t3-fleet, is Node-based, has no Windows support and has no releases yet. We borrow its ideas (one fleet file, vendored skills with a sources file, a hub that serves the fleet but doesn't control it, updating only when idle) but not its code.
- Theo's own approach is a private git "fleet" repo synced by an agent over SSH. He abandoned a bespoke sync tool as "buggy and annoying". Our hosts have no SSH, and we want deterministic behaviour, so we build a tool. The lesson we take is to **keep the scope narrow**:
  - own only declared keys and files;
  - never touch anything unrecognised;
  - default to opting in per host.

## Decisions

| # | Decision | Choice |
|---|---|---|
| 1 | Sync direction | One-way. The repo is the only source; local edits to managed items are overwritten. |
| 2 | Third-party skills and plugins | Both. Plain skills are vendored into the repo. Tool CLIs (or settings keys) are used only for plugin and marketplace registration. |
| 3 | Watchdog responsibilities | Self-update the agent, detect hangs and restart it through the service manager, forward status to the hub. On NixOS, updates come from the flake instead (see Self-update on NixOS). |
| 4 | Drift policy | Enforce managed keys only. Whole managed files and skills are restored; other keys and files are left alone. |
| 5 | Secrets | A broker running as a Fleet app, granted keys through `fleet-key allow`. Machine→key policy lives in a policy file. |
| 6 | Grant location | Shared keys plus `policy.toml` in the hub bundle (known risk, see Security). |
| 7 | Containers | Both: a one-shot `apply` for short-lived containers, a daemon for long-lived hosts, a NixOS module and an OCI image. |
| 8 | Config repo home | Forgejo primary: `git.int.graf3x.com/grafex/agent-config`, tailnet-only. |
| 9 | Name | `fleetcfg` (agent CLI), `fleetcfg-watchdog`, `fleetcfg-hub`. |
| 10 | Run mode | Windows: two per-user Task Scheduler tasks (`fleetcfg`, `fleetcfg-watchdog`) with an InteractiveToken logon, each with a logon trigger plus a trigger repeating every 5 minutes, `MultipleInstancesPolicy=IgnoreNew` and no execution time limit, so Task Scheduler relaunches whichever process has died and does nothing while it runs. `<Hidden>` only hides the task in the Task Scheduler UI; the processes are kept windowless as described under Stack. Linux: two `systemd --user` units with linger. Headless Windows hosts need auto-logon. |
| 11 | Source hosting | `github.com/Graf3x/fleetcfg`, pull-mirrored to Forgejo. Releases come only from GitHub. |
| 12 | T3 restarts | Only on hosts where T3 runs as a background service, through its service manager, and only when idle. Desktop-app hosts (NaviStudio) are never restarted; fleetcfg reports that a restart is pending and leaves it to the user. |

## Components

### 1. `fleetcfg` (agent)

A single Native AOT binary for win-x64, linux-x64 and linux-arm64.

- `fleetcfg daemon`: long-running loop, started by the scheduled task or systemd user unit.
- `fleetcfg apply [--once] [--dry-run] [--from-dir <path>]`: one-shot apply, used for containers, CI and manual runs.
- `fleetcfg status | diff | doctor`: inspection.
- `fleetcfg pause | resume`: stop or resume all writes. A `pause` file has the same effect.
- `fleetcfg restore <timestamp>`: roll a target back from a backup.
- `fleetcfg adopt <dest>`: take ownership of an existing, unowned file target (see Rules).
- `fleetcfg install --repo <url>` / `fleetcfg uninstall`: register or remove the agent and watchdog.
- `fleetcfg exec -- <cmd>`: apply once, then exec `<cmd>` with the granted secrets in its environment. This is the container entrypoint.
- `fleetcfg verify-release <SHA256SUMS> <SHA256SUMS.sig>`: verify a release signature (used by CI only; the install scripts verify in PowerShell or openssl before running any downloaded binary, see Install).

### 2. `fleetcfg-watchdog`

A small separate AOT binary, installed the same way as the agent. It:

- detects hangs;
- updates the agent from signed GitHub releases, with rollback;
- forwards status to the hub.

The agent updates the watchdog the same way, so each can replace the other. A second process is needed because a running Windows `.exe` cannot replace itself.

### 3. `fleetcfg-hub` (Fleet app on fleet-mini)

A secrets broker plus a fleet-wide status page. See "Hub" below.

### 4. Config repo `grafex/agent-config` (Forgejo)

```
fleetcfg.toml                 manifest
instructions/AGENTS.md        tool-neutral global instructions (keep minimal)
skills/<name>/SKILL.md        own skills (+ optional fleetcfg.skill.toml)
skills/vendor/<name>/         vendored third-party skills
skills/vendor/SOURCES.toml    upstream repo + commit for each vendored skill
fragments/*.json|*.toml       managed-key fragments per target file
```

## Manifest (`fleetcfg.toml`)

TOML parsed through Tomlyn's untyped model, which needs no reflection and is AOT-safe. Every entry is a target with an optional `when`.

```toml
[agent]                      # frozen bootstrap table, see "Manifest compatibility"
version          = "1.4.*"  # pins the agent version fleet-wide; the watchdog follows it
schema           = 1        # manifest schema this commit needs
interval         = "5m"     # drift-check cadence
poll             = "60s"    # git ls-remote cadence
t3_refresh       = "when-idle"  # never | when-idle
secret_max_stale = "7d"     # how long cached secrets stay usable while the hub is down

[hosts]                      # hostname → roles and expected T3 mode
navistudio    = { roles = ["command-center"], t3 = "desktop" }
lainskylake   = { roles = ["worker"],         t3 = "service" }   # confirm with `t3 status --json` before enabling
minisserver   = { roles = ["worker"],         t3 = "service" }   # confirm with `t3 status --json` before enabling
"container:*" = { roles = ["container"] }

[tools.codex]
# The first candidate that exists and meets min_version wins. Globs pick the highest version.
candidates  = ["~/.t3/tools/codex/*/bin/codex{,.exe}", "PATH:codex"]
version_cmd = ["{bin}", "--version"]
min_version = "0.174.0"     # verified to have `plugin marketplace`; see Open items

[[file]]                     # whole files owned outright
src  = "instructions/AGENTS.md"
dest = ["~/.codex/AGENTS.md"]                   # Codex: user-scope global instructions
when = { tools = ["codex"] }

[[file]]
src  = "instructions/AGENTS.md"
dest = ["~/.claude/rules/fleetcfg-agents.md"]   # Claude: user-level rule, loads in every project
when = { tools = ["claude"] }

[skills]
src = "skills"
to  = { agents = "~/.agents/skills", claude = "~/.claude/skills" }

[[merge]]                    # managed keys inside files other tools also write
file     = "~/.claude/settings.json"
fragment = "fragments/claude-settings.json"
when     = { tools = ["claude"] }

[[merge]]
file     = "~/.t3/userdata/settings.json"
fragment = "fragments/t3-settings.json"     # mcpServers, disabledSkills
validate = "t3-settings"
secrets  = "dollar-brace"                   # dollar-brace | codex-env-names | none (default)

[[ensure]]                   # idempotent commands, only where no file edit works
when    = { tools = ["codex"] }
tool    = "codex"            # "{codex}" resolves to the binary chosen by [tools.codex]
check   = ["{codex}", "plugin", "marketplace", "list"]
match   = "cursor-plugins"
run     = ["{codex}", "plugin", "marketplace", "add", "cursor/plugins"]
timeout = "2m"
```

### Rules

- **Conditions.** `when` matches on `os`, `roles`, `hosts` and `tools`.
- **Tool resolution.** A tool with a `[tools.<name>]` table is present when one of its `candidates` resolves to a binary that meets `min_version`. Candidates are tried in order, and globs pick the newest version directory. T3's bundled binary comes first, because T3 runs that one and updates it. A tool without a table is present if its CLI is on PATH or its config directory exists. Having only a config directory counts as present for `[[merge]]` and `[[file]]`, but not for `[[ensure]]`. `fleetcfg diff` and `status` show which binary each ensure resolved to.
- **Unsupported is not failed.** If no candidate meets `min_version`, the `[[ensure]]` item is reported `skipped (tool too old: <version> at <path>)`; it never fails and never alerts. If `check` exits non-zero with a usage or parse error ("unexpected argument", "unrecognized subcommand"), the item is also skipped, not failed. A stale `codex` from winget, npm or brew on PATH is common (NaviStudio has winget codex-cli 0.42.0); fleetcfg reports it as informational and never uninstalls it.
- **Skill metadata.** A skill's optional `fleetcfg.skill.toml` sets `scope` (`universal`, `claude-only`, or a role), `requires = ["SECRET_NAME"]` and `to` (which keys of `[skills].to` it goes to; default all). A skill whose required secret isn't available is skipped and reported; an already-applied skill stays in place (see Hub unreachable). The default is opt-in per host, not everything everywhere: keep the set curated.
- **Duplicate skills in Grok Build (formerly Cursor).** Universal skills go to both `~/.agents/skills` (read by Codex) and `~/.claude/skills` (read by Claude Code), because neither tool reads the other's folder. Grok Build's Agents Window reads both folders, so expect every universal skill to appear twice there. T3's `disabledSkills` doesn't reach Grok Build, so it can't hide either copy. A skill can set `to = ["agents"]` or `to = ["claude"]` to avoid the duplicate; `scope = "claude-only"` implies `to = ["claude"]`. `fleetcfg doctor` warns when a skill name appears in more than one folder that the same installed tool reads.
- **Managed keys.** Objects merge by key, and a scalar leaf is owned. Keys outside the fragment are never touched. Arrays are never addressed by index: an array is either owned whole, or it is a *keyed array* that names its identity field. For T3 `mcpServers.<name>.transport.env[]` and `.headers[]`, the identity field is `name`; fleetcfg owns each whole entry it declares, keeps every other entry and its order, and adds new entries at the end. `args[]` is owned whole. The agent records the last-applied set per target (leaves, plus `(array path, name)` for keyed entries), so a key or entry removed from a fragment is also removed from the host, instead of being orphaned.
- **JSON targets are strict JSON.** Every `[[merge]]` JSON target must be plain JSON. Validation rejects comments and trailing commas, and that target is not written. JSONC files such as Grok Build's or VS Code's user `settings.json` are not v1 merge targets; Grok Build MCP servers go only through T3's `mcpServers` (see MCP server scope), never through `~/.cursor/mcp.json`. Comment-preserving span-splicing with `Utf8JsonReader` is future work.
- **Claude global instructions.** Claude Code has no user-scope AGENTS.md. It reads `~/.claude/AGENTS.md` only as an ancestor project file, so only when the working directory is under the home folder and no project CLAUDE.md is on the path. The shared instructions are therefore delivered as the user-level rule `~/.claude/rules/fleetcfg-agents.md`, which loads in every project. fleetcfg creates `~/.claude/rules/` if needed and writes a real file, not a symlink (Cowork sessions skip symlinked rules that point outside the working directory). The source must not start with YAML frontmatter that has `paths`. fleetcfg never writes `~/.claude/CLAUDE.md`, which stays the user's own file.
- **First apply / adoption.** A `[[file]]` dest that already exists and has no fleetcfg record in `state.json` is unowned.
  - If its hash equals the source, it is recorded as owned and nothing is written.
  - Otherwise it is not overwritten. `fleetcfg diff` and state report `conflict-unowned`, and the target stays unapplied until the owner runs `fleetcfg adopt <dest>`, which backs it up to `~/.fleetcfg/backups/<timestamp>/` and takes ownership on the next cycle.
  - A per-target `adopt = "replace"` opts into overwriting with a backup.
  - This applies today to `~/.codex/AGENTS.md`, which holds user content on NaviStudio. Fold that content into `instructions/AGENTS.md` before adopting it.
- **Claude plugins.** Declared by merging `extraKnownMarketplaces` and `enabledPlugins` (user scope) into `~/.claude/settings.json`. That only declares them. Claude Code loads plugins at session start from `~/.claude/plugins/installed_plugins.json` and its cache, without the network. After the session starts, it clones any declared marketplace missing from `known_marketplaces.json` in the background and downloads that marketplace's enabled plugins; they become active after `/reload-plugins` or from the next session. A plugin enabled later from an already-known marketplace, or whose cache was cleared, is not fetched and shows `Plugin "<name>" not cached`. So each enabled plugin also gets a generated `[[ensure]]`, the one exception to "`[[ensure]]` only for tools with no declarative equivalent":
  - `check`: `claude plugin list --json` must show `<name>@<mkt>` as installed;
  - `run`: `claude plugin install <name>@<mkt> --scope user`, preceded by `claude plugin marketplace add <source>` if the marketplace is not in `known_marketplaces.json`;
  - `timeout = "2m"`.

  The install writes the same `enabledPlugins` value as the fragment, so the two never conflict. `fleetcfg status` reports declared, installed and loaded (next session) separately.
- **Plugin keys that Claude also writes.** `claude plugin marketplace add`, `/plugin` enable/disable and auto-update toggles, and `claude plugin disable` all write `extraKnownMarketplaces` and `enabledPlugins`. Managed plugin ids are reverted by design; to turn one off on a host, remove it from that host's fragment (for example with `when`). The fight rule in Failure handling skips `enabledPlugins.<managed id>` and `extraKnownMarketplaces.<managed name>`, so it cannot silently stop enforcing them; such a revert is logged as `user-toggle-reverted`. Only the declared fields of a managed marketplace entry (`source`, and `autoUpdate` if set) are owned; other fields Claude writes into it are left alone.
- **Secrets in config.** Secret values are never written to a managed file. Each target references a secret only in the form its reader resolves at runtime, set by the target's `secrets` mode:
  - `dollar-brace`: `~/.t3/userdata/settings.json` `mcpServers`, as `${NAME}` (or `${env:NAME}` / `${NAME:-default}`).
  - `codex-env-names`: `~/.codex/config.toml`, which has no `${}` syntax. Use `bearer_token_env_var = "NAME"`, `env_http_headers = { Header = "NAME" }` or `env_vars = ["NAME"]`; never `http_headers` or `env` for secret values.
  - `none` (default): `~/.claude/settings.json` and every other target; no secret references allowed.

  The planner collects the referenced names from all of these forms, requests them from the hub and delivers them as described in Secrets delivery. Validation rejects the commit if a fragment contains `${` in a target whose mode is not `dollar-brace`, or a Codex `http_headers` or `env` value that matches a name the hub serves.
- **MCP server scope.** T3's `mcpServers` is the single source of MCP servers in v1, for agents running inside T3. MCP servers for Claude or Codex running outside T3 (containers using `fleetcfg exec`, standalone CLI use) are out of scope for v1. If added later, they go through role-gated targets that apply only where T3 is not installed. The same server name must never be registered both in T3 `mcpServers` and in `~/.claude.json`, Codex `config.toml` or Grok Build's `~/.cursor/mcp.json` on one host, because Claude, Codex or Grok Build launched by T3 would load it twice; validation rejects such a plan, and `~/.cursor/mcp.json` is never a target.
- **Manifest compatibility.** `[agent]` is a frozen bootstrap table (`version`, `schema`, `interval`, `poll`, `t3_refresh`, `secret_max_stale`); keys are only ever added to it in a backward-compatible way, and every agent can parse it on its own, without full validation. An unknown table or key elsewhere in the manifest is an error only when `schema` is less than or equal to the schema the running agent supports. If `schema` is higher, the agent does not apply the commit and reports `needs-upgrade` (commit hash and required version) instead of `invalid`. Ship new manifest features in two commits: first bump `[agent] version` and `schema` on their own, then use the new keys once the status page shows the fleet on the new version. The `schema` gate is a safety net for when this order isn't followed.
- **Unknown keys.** Unknown keys in target files are tolerated, because hosts run different T3 and CLI versions.

## Apply cycle

The trigger is `git ls-remote` every `poll`. A full cycle runs when the commit changes, and at every `interval` to catch drift. Webhooks are out of scope for v1.

1. **Fetch.** `git fetch` into `~/.fleetcfg/repo`, using `FCFG_GIT_TOKEN` from the hub (a read-only Forgejo token) via `http.extraHeader`. The agent runs the `git` CLI rather than a git library: git is already on every host and in the image, and this avoids native-library problems under AOT.
2. **Plan.** This step makes no writes. Parse `[agent]` first and record its `version` as `desiredVersion` in `state.json` (see Self-update), then parse the rest of the manifest, evaluate `when`, and compute the desired state against the actual state (file hashes, leaf diffs, ensure checks). `fleetcfg diff` prints this plan.
3. **Secrets.** Request the needed names from the hub on every full cycle. The response replaces the local cache (DPAPI on Windows, a 0600 file on Linux). The cache is only a fallback for when the hub is unreachable: each cached value is usable for up to `secret_max_stale` (default 7d) after it was last fetched, and then expires. While running on cached values, the agent reports `secrets-stale`. `FCFG_GIT_TOKEN` follows the same rule, so the repo can still be fetched during a hub outage.
4. **Apply each target independently:**
   1. re-read the file immediately before writing;
   2. if it exists, copy it with `File.Copy` to `~/.fleetcfg/backups/<timestamp>/` (a separate copy, so a failed backup never touches the live file);
   3. merge the managed leaves;
   4. validate: parse the candidate file. JSON goes through System.Text.Json with comments and trailing commas disallowed. TOML goes through Tomlyn, and fleetcfg's own output must also pass the TOML 1.0 emitter check. Then run the consumer check for that target: `t3-settings` for T3. For Codex, the candidate is loaded by Codex itself where it is installed, using the binary chosen by `[tools.codex]`, a temporary `CODEX_HOME` holding only the candidate `config.toml`, and a read-only command that loads the config (such as `codex plugin marketplace list`). A non-zero exit or a config parse error fails validation. Where Codex isn't installed, the Tomlyn parse plus the 1.0 check is the fallback, and the report says the target was not checked by Codex;
   5. write the new content to a temp file in the target's directory (`<name>.fleetcfg-<pid>.tmp`, so the rename never crosses a volume), call `FileStream.Flush(flushToDisk: true)` and close it, then rename it over the target in one step: `File.Move(tmp, dest, overwrite: true)` on Windows (MoveFileEx with MOVEFILE_REPLACE_EXISTING), `rename(2)` plus an fsync of the directory on Linux. The same call is used whether the target exists or not. `File.Replace` is not used: it throws when the target doesn't exist yet, and on error 1176 or 1177 it can leave nothing at the target path. If the rename fails (for example, the file is locked), delete the temp file and leave the target as it was.

   If validation fails, only that target rolls back. Skill folders created by fleetcfg contain a `.fleetcfg` marker, and only marked folders are ever deleted. If a target is ever found to have explicit ACLs worth keeping, `File.Replace(tmp, dest, null, ignoreMetadataErrors: true)` may be used for that target only, when it already exists, restoring the original on error 1176 or 1177.
5. **Environment and refresh.**
   - Deliver secrets as described in Secrets delivery, and set non-secret variables.
   - A *T3 input change* is any change to a managed T3 file, or a different `~/.t3/service.env` content hash (a secret added, removed or rotated). On a T3 input change with `t3_refresh = "when-idle"`, refresh T3 based on `t3 status --json`:
     - `service.installed = true` (background service): the host is idle only when, in the same cycle, no thread is running in any project (`t3 thread list --project <id> --json` for each id from `t3 project list --json`) and no workflow run is active (`t3 workflow list --json`). If the T3 CLI or server can't be reached, or the answer is unclear, the host counts as busy. If idle, restart the T3 service launcher through its service manager: on Windows its scheduled task (`schtasks /End` then `/Run`), on Linux its systemd user unit. Restarting only the server child is not enough, because the launcher reads `service.env` only when it starts. If busy, report `t3: restart pending (busy)` and retry next cycle.
     - `service.installed = false` (the server runs inside the desktop app, as on NaviStudio): never restart. Report `t3: restart pending (desktop app; restart T3 Code to apply)` until a later cycle sees the change applied. A desktop-launched T3 sees new values only after it is relaunched.
     - If the detected mode differs from `[hosts].<host>.t3`, report the mismatch.
     - The per-project scan is a stopgap. Ask upstream for a server-wide busy flag (for example `t3 status --json` reporting active threads and workflow runs) and switch to it when it ships.
   - Running sessions keep their startup config until they end (up to 30 minutes), whatever the refresh mode; there is no upstream recycle RPC (#41207).
6. **Report.** Write `state.json` (commit, results per target, drift, errors, version, `desiredVersion`) and update `heartbeat.json`.

### Secrets delivery

Outside the local cache (`secrets.cache`) and container profile env files (see Containers), secrets go to exactly two places, never persistently anywhere else:

- `~/.t3/service.env`, on every OS. It uses T3's `util.parseEnv` format with quoted values and is written atomically. On Linux it is 0600. On Windows its ACL is restricted to the current user and SYSTEM, with inheritance removed. This is the only channel that reliably reaches T3's MCP `${NAME}` expansion: the T3 service launcher reads it on Windows too, but only when it starts, and T3 does not re-read the registry for anything except PATH. Secret names must not be `PATH`, `T3CODE_HOME`, `T3_BOOT_SERVICE_UNIT` or the launcher-context variable, because the launcher ignores those names in `service.env`.
- The environment of child processes fleetcfg launches itself (`[[ensure]]` commands, and `<cmd>` under `fleetcfg exec`), through `ProcessStartInfo.Environment`.

fleetcfg never writes secrets to HKCU\Environment, `~/.config/environment.d`, shell rc files or `/etc/environment`. Non-secret variables that interactive shells need are set on Windows with `Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User)`, which writes HKCU\Environment and broadcasts `WM_SETTINGCHANGE` (no custom interop), and on Linux in `~/.config/environment.d/50-fleetcfg.conf`, which reaches only systemd user services.

### Failure handling

Alerts: the agent reports each condition in its status; the hub exposes it as a metric and Grafana alerts on it (see Status page).

| Failure | Behaviour |
|---|---|
| Repo unreachable | Keep the last applied commit and report `stale`. Alert after 1 hour. |
| Invalid manifest at a new commit | Reject the whole commit, stay on the previous one, and report the commit hash and the error. Exception: if the commit's `[agent]` table parses and its `version` doesn't match the running agent, or its `schema` is newer than the agent supports, record that `version` as `desiredVersion` and report `needs-upgrade`. The watchdog upgrades, and the new agent re-plans the same commit from scratch. |
| Hub unreachable | Use cached secrets, report `secrets-stale`, alert after 1 hour. An item whose secret is not cached, or is past `secret_max_stale`, is skipped and reported. Skipping means "leave as last applied": an already-applied skill folder, MCP entry or `service.env` value is neither removed nor rewritten; only a manifest change removes it. A secret the hub explicitly `denied` is different and is treated as a removal. |
| File locked (Windows) | Retry next cycle. Alert after 3 consecutive failures. |
| A tool keeps reverting a managed key | Detect the fight: more than 3 reverts of the same key in 24 hours stops enforcing that key, and it is reported and alerted. Managed Claude plugin keys are excluded (`user-toggle-reverted`), and T3 redacting a managed entry is not counted (`redacted-by-t3`). |
| An `[[ensure]]` command hangs | Kill it and its child tree at `timeout`, mark it failed, and continue. |
| An `[[ensure]]` tool is missing or too old | Skip and report once per tool version. No alert. |
| A `[[file]]` dest exists but is unowned | Report `conflict-unowned` and don't write until `fleetcfg adopt` (see Rules). |

### T3 Code specifics

- **`~/.t3/userdata/settings.json`:**
  - An invalid file makes T3 silently run on defaults, so writes must be atomic and validated.
  - Never write secret values. Use `${NAME}` references, written with `"sensitive": false` (see below).
  - Leave entries with `"valueRedacted": true` untouched, unless fleetcfg manages them (see Redacted entries).
  - MCP server names must match T3's exact rule `^[a-z][a-z0-9_-]*$` (a lowercase letter first, then lowercase letters, digits, `_` or `-`), non-empty and at most 48 characters. `t3-code` and `t3-code-direct` are reserved. The `t3-settings` validator applies this pattern and rejects the whole commit on a violation.
- **T3 MCP shape.** Fragments use T3's canonical transport shape only: `{enabled, transport:{type:"stdio", command, args, env:[...]}}` or `{transport:{type:"http", url, headers:[...], oauth?}}`, where `env` and `headers` are arrays of `{name, value, sensitive}`. Do not use the Claude/Grok Build map shape (`{command, env:{}}` / `{url, headers:{}}`): T3 reads it with headers and the OAuth secret marked sensitive, and rewrites it on its next save.
- **References must not be sensitive.** A `${NAME}` reference is not a secret. Fragments write every MCP variable, and `oauth.clientSecret`, with `"sensitive": false`. With `sensitive: true`, T3 moves the value to its secret store on its next settings save (which can be any unrelated UI change) and writes `{"value":"","valueRedacted":true}`; the reference disappears and fleetcfg would see permanent drift.
- **`validate = "t3-settings"` rejects:** any `env[]`, `headers[]` or `oauth.clientSecret` value containing `${` that also has `sensitive: true`; any literal value in those fields that is not a `${...}` reference; map-shaped `env` or `headers`; a missing `transport.type`; duplicate `name`s within one `env[]` or `headers[]`; and server names that break the rule above.
- **Redacted entries.** If a *managed* entry is found redacted, fleetcfg reports `redacted-by-t3` rather than drift, rewrites it once with `sensitive: false` and the reference, and does not count it toward the fight detector. The orphaned secret-store entry is harmless.
- **What T3's settings reach.** `mcpServers` set there reach Claude, Codex, Grok Build, OpenCode and ACP agents inside T3. `disabledSkills` is honoured only by Claude, Codex and OpenCode, so it cannot hide duplicate skills in Grok Build (see Rules).
- **Do not use T3 managed policy.** It loads only at startup, and unknown keys block T3 from starting, which is fragile across mixed versions.
- **T3 home directories.** Never let two T3 servers share one T3 home.
- **Run mode.** NaviStudio runs T3 inside the desktop app (`service.installed = false`) and is never restarted by fleetcfg. LainSkylake and MinisServer are expected to run the background service; confirm with `t3 status --json` before enabling them.
- **Updates.** T3's own update button already updates T3, Claude and Codex fleet-wide. fleetcfg updates only itself.

## Watchdog and self-update

```
~/.fleetcfg/
  bin/<version>/               one folder per installed version
  bin/current -> <version>     junction (Windows) / symlink (Linux); retargeted atomically, never deleted
  current.json                 { "version": "<v>", "previous": "<v>" }; the source of truth for `current`
  repo/  backups/  containers/
  state.json  heartbeat.json  watchdog.json  secrets.cache
  agent.lock  watchdog.lock
```

### Agent control and single instance

The watchdog never spawns or kills the agent process directly. It goes through the service manager that owns the agent, so the agent never escapes that manager, never runs twice, and keeps the unit's logs and the task's settings. Hang restarts and self-update both use this path.

- **Linux (`systemd --user`).** Restart a hung agent with `systemctl --user restart fleetcfg.service`. The unit sets `Restart=on-failure` and `TimeoutStopSec=15s`, so a hung process is SIGKILLed after SIGTERM, and the default `KillMode=control-group` takes any `[[ensure]]` children with it. For self-update: `systemctl --user stop`, repoint `current`, `systemctl --user start`. `ExecStart` uses the `bin/current` path; because the stop goes through systemctl, `Restart=` does not fire during the swap.
- **Windows (Task Scheduler).** Run `schtasks /End /TN fleetcfg`, then poll `schtasks /Query /TN fleetcfg /FO CSV` until the task is no longer Running. After 15 s, kill the PID recorded in `heartbeat.json` and wait again. Then `schtasks /Run /TN fleetcfg`. Self-update does the same, with the repoint between End and Run. The daemon puts every child it spawns in a Job Object with kill-on-close, so killing it never orphans an `[[ensure]]` child.
- **Each checks the other.** The watchdog writes `watchdog.json` every 30 s. When it is older than 3 minutes, the agent runs `schtasks /Run /TN fleetcfg-watchdog` (or `systemctl --user start fleetcfg-watchdog`). The repeating task trigger and `Restart=` cover the same case from the other side. When the agent updates the watchdog, it uses `schtasks /End` and `/Run` (or `systemctl --user restart`).
- **Single instance.** Every mutating command (`daemon`, `apply`, `restore`, `install`, `uninstall`) first takes an exclusive lock on `~/.fleetcfg/agent.lock`: `flock(LOCK_EX|LOCK_NB)` on Linux, a file opened with `FileShare.None` on Windows. The OS releases it when the holder dies, so it never goes stale. `daemon` exits with code 0 if the lock is held, so neither systemd nor Task Scheduler counts it as a failure. `apply` waits up to 2 minutes and then fails with "daemon cycle in progress". The watchdog takes `~/.fleetcfg/watchdog.lock` the same way. `fleetcfg-watchdog run-hidden` (the Windows launcher for the agent task, see Stack) takes no lock; only the agent it starts takes `agent.lock`.

### Hang detection

The agent keeps `heartbeat.json` current with `tick`, `lastSuccess`, `phase` (for example `fetch`, `plan`, `secrets`, `apply:<target>`, `ensure:<name>`) and `phaseDeadline`. A timer independent of the main loop writes `tick` every 15 s, and the agent also writes it on entering or leaving a phase. Each blocking step has a hard timeout: git fetch and ls-remote 60 s, hub calls 30 s, each `[[ensure]]` its `timeout`. The watchdog checks every 30 seconds:

- If `tick` is older than max(3× `poll`, 90 s), the process is frozen. If the current time is past `phaseDeadline` + 60 s, a step has outrun its own timeout. Either way the agent is hung: restart it through the service manager (see Agent control). If `tick` is stale and the agent isn't running at all, start it the same way.
- If `lastSuccess` is old but `tick` is fresh, the agent is failing rather than hung: report it and leave it running.
- After 3 hang restarts within 30 minutes, stop restarting and report `hang-restart-lockout` (alerted through Grafana) instead of looping.

The check reads a file, not a network port, so nothing extra listens.

### Self-update

The agent writes `desiredVersion` to `state.json`, taken from the `[agent]` table of the newest fetched commit whose `[agent]` table parses, even when the rest of that commit fails validation. The watchdog reads `desiredVersion` from `state.json` and never parses the repo itself. While `desiredVersion` differs from the running version, it checks GitHub Releases on `Graf3x/fleetcfg` every `poll`, then:

1. Downloads the asset for this OS and architecture, plus `SHA256SUMS` and `SHA256SUMS.sig`. `SHA256SUMS.sig` is an ECDSA P-256 / SHA-256 signature over the exact bytes of `SHA256SUMS`, DER-encoded (RFC 3279 `Ecdsa-Sig-Value`, as `openssl dgst -sha256 -sign` emits it). The public key is embedded in the binary as SubjectPublicKeyInfo DER. The watchdog verifies with `VerifyData(sums, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)`; the overload without a format expects IEEE P1363 (r||s) and would reject every DER signature. It then checks the asset's SHA-256 against the matching line. System.Security.Cryptography works under AOT, but on Linux it loads the system OpenSSL (`libssl.so.3`) at runtime, which every install target and image must provide.
2. Unpacks into `bin/<new>/` and runs `bin/<new>/fleetcfg --version` with a 10-second timeout. If that fails, it discards the download, leaves the running agent alone, and reports `update-failed: cannot exec`.
3. Stops the agent through the service manager, swaps `current` (below), and starts it again the same way.
4. Waits up to 2 minutes for a healthy heartbeat. If none comes, it swaps back to `previous`, marks the new version bad on this host, and never retries it. A version is marked bad only after it has executed and then failed its health check, so a host-environment problem never blacklists a release.

**Swapping `current`.** The link is never deleted and re-created, because a crash between the two steps would leave both tasks or units with nothing to launch.

- Windows: `current` is a junction (IO_REPARSE_TAG_MOUNT_POINT), so no symlink privilege or Developer Mode is needed. To retarget it, open the existing junction with `CreateFile(FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS)` and issue `FSCTL_SET_REPARSE_POINT` with a new mount-point buffer; when the tag matches, NTFS overwrites the reparse data in place in a single update. First-time creation is CreateDirectory on an empty folder, then the same FSCTL. This is a small P/Invoke in `FleetCfg.Platform` (.NET has no junction API, and `Directory.CreateSymbolicLink` makes a privileged symlink, not a junction).
- Linux: create `current.tmp-<pid>` with `symlink(2)`, then `rename(2)` it over `current`. Not `ln -sfn`, and not delete then create.

Order: write `current.json` atomically first (temp file, flush, `File.Move` with overwrite), then retarget the link. Rollback uses the same path with `previous`. At startup in `self` update mode, both the agent and the watchdog check that `current` exists, resolves, and matches `current.json`; if not, they retarget it to the `current.json` version, or to the newest `bin/<v>` not marked bad. `fleetcfg doctor` does the same repair by hand. In `external` mode (NixOS, below) there is no `current` to repair: the binaries run from store paths, and both the startup check and the doctor repair are skipped.

### Self-update on NixOS

- **Update mode.** Both binaries take an update mode, `self` (default) or `external`. Nix builds set `external` at build time, and `FLEETCFG_UPDATE=external` can also set it. In `external` mode the watchdog still detects hangs and forwards status, but never downloads, repoints `current` or marks versions bad, and the agent never updates the watchdog. Each check compares the running version with `desiredVersion` and reports `version-mismatch (managed by nix)`, which the status page shows as a warning. On these hosts the manifest pin is advisory; the flake input is the single update authority, and the version changes only through `nixos-rebuild` / `nix flake update`.
- **Unsupported setup.** Running the generic install.sh on NixOS is not supported: the downloaded binary's ELF interpreter (`/lib64/ld-linux-*.so`) doesn't exist there, and libssl isn't on the standard paths. `install.sh` detects `/etc/NIXOS` and refuses, pointing to the flake. If it is ever needed, it requires `programs.nix-ld.enable = true` with `programs.nix-ld.libraries = [ pkgs.openssl ]`, and `fleetcfg doctor` checks this before any update.

### Status

The watchdog forwards status to the hub (`POST /v1/status`) when `state.json` changes (in practice once per apply cycle) or when its own verdict changes (healthy, failing, hung and restarted, update rolled back). When nothing changes, it still sends the latest summary at least every 5 minutes as a liveness ping. The 30-second heartbeat check itself does not post. Each summary carries the commit, version, `desiredVersion`, `lastSuccess`, results per target, drift, errors, skipped items, T3 refresh state and the watchdog's verdict. If the hub is unreachable, the watchdog keeps only the latest summary and sends it on the next attempt; it does not queue a backlog.

## Hub (`fleetcfg-hub`)

A Fleet compose bundle on fleet-mini with two containers. The transport below must pass the probe bundle in "Open items / verify first" before any hub code is written.

- **`tailscale`.** The official sidecar `tailscale/tailscale:<pinned version>` joins the tailnet as `fleetcfg-hub` with `tag:fleetcfg-hub`. Fleet refuses `privileged`, `devices`, `cap_add` and host networking, so the sidecar runs in userspace mode only; do not copy the kernel-mode recipe (`cap_add: [NET_ADMIN]`, `/dev/net/tun`). Both `tailscale serve` and LocalAPI `whois` work in userspace mode. Environment:
  - `TS_USERSPACE=true`
  - `TS_HOSTNAME=fleetcfg-hub`
  - `TS_AUTHKEY=${FCFG_TS_AUTHKEY}`
  - `TS_EXTRA_ARGS=--advertise-tags=tag:fleetcfg-hub`
  - `TS_STATE_DIR=/var/lib/tailscale`
  - `TS_SOCKET=/var/run/tailscale/tailscaled.sock` (containerboot's default is `/tmp/tailscaled.sock`, so this must be set)
  - `TS_SERVE_CONFIG=/config/serve.json`

  `serve.json` is a bundle file that proxies tailnet `:443` to the hub's Unix socket, `unix:/run/fleetcfg-hub/hub.sock`. Binds: `./data/ts/state:/var/lib/tailscale`, `./data/ts/sock:/var/run/tailscale`, `./data/hubsock:/run/fleetcfg-hub` and `./serve.json:/config/serve.json:ro`. `FCFG_TS_AUTHKEY` is an owner key declared under `keys:`; because the state is persisted, it is used only on first join. Since `hub` shares this container's network namespace, the status page's Fleet host port is published here: `ports: ["20xxx:8080"]`.
- **`hub`.** An ASP.NET Core minimal API (`CreateSlimBuilder`, AOT). It runs with `network_mode: service:tailscale`, which shares the network but not the filesystem. It binds `./data/ts/sock:/var/run/tailscale:ro` (only the socket folder, never the tailscaled state) to call LocalAPI `whois`, and `./data/hubsock:/run/fleetcfg-hub` for its own listener socket. It needs no `cap_add`, `devices` or `privileged`.

**Fallback,** if Fleet rejects `network_mode: service:<sibling>` or the pinned tailscale can't serve to a Unix socket: replace the official sidecar with a small Go `tsnet` front container (about 150 lines, built by Fleet from the repo). It joins the tailnet as `fleetcfg-hub`, serves TLS on `:443`, calls `lc.WhoIs(r.RemoteAddr)`, strips any incoming identity headers, and forwards to the hub's Unix socket on a shared bind with `X-Fleetcfg-Node`, `X-Fleetcfg-User` and `X-Fleetcfg-Tags`. The hub trusts those headers only on the socket listener. The hub then runs as its own service and publishes the status page port itself.

### Listeners

The hub has two Kestrel listeners. Routes are mapped per listener (an endpoint filter checks the connection's local endpoint), and a request on the wrong listener gets 404.

| Listener | Reached by | Serves |
|---|---|---|
| Unix socket `/run/fleetcfg-hub/hub.sock` | only `tailscale serve` (tailnet `:443`) | `POST /v1/secrets`, `POST /v1/status` |
| `0.0.0.0:8080` | the `tailscale` service's `ports: ["20xxx:8080"]` → Fleet `web: 20xxx` (LAN, at its Fleet LAN name) and `publish: access` with `hostname: fleetcfg` (`fleetcfg.graf3x.com`, behind the owner's sign-in) | read-only status page, `GET /metrics` |

- **Why a Unix socket.** In userspace mode, tailscaled forwards inbound tailnet connections to the container's loopback, so a TCP backend bound to `127.0.0.1` is reachable straight from the tailnet without going through serve. A Unix socket has no TCP path at all. `/v1/*` never gets a TCP listener.
- **Bundle.** fleet.yaml sets `name: fleetcfg-hub`, `ports: [20xxx]`, `web: 20xxx`, `publish: access` and `hostname: fleetcfg` (without `hostname`, Fleet publishes at the app name, `fleetcfg-hub.graf3x.com`). The `ports:` mapping goes on the `tailscale` service, because Docker refuses `ports:` on a service with `network_mode: service:tailscale`. Pick the real port when the bundle is written.
- **LAN exposure (accepted).** `web:` also serves the status page on the LAN without the owner's sign-in. The page shows host names, key names and recent reads, never values. See Security.

The secrets route never sits behind the public route.

### Caller identity

Behind `tailscale serve` the hub has no tailnet peer address of its own, so it never calls whois on the connection. It does the following, and fails closed at every step:

1. Accepts `/v1/*` only on the Unix socket listener. Only the sidecar and the hub can reach that socket.
2. Reads `X-Forwarded-For`, which serve sets to the real tailnet source address. It must parse as exactly one IP; missing, multi-valued or unparseable values get 403. The hub does not use ASP.NET's ForwardedHeaders middleware. The 8080 listener never reads forwarded or `Tailscale-*` headers for authorization.
3. Calls LocalAPI `whois?addr=<that IP>` over the sidecar socket. Any error, or an unknown node, gets 403 with no secret names. Whois returns the node's `StableID`, owner login and tags. Tagged nodes come back with tags and no user, which is why the hub doesn't use serve's `Tailscale-User-*` headers: serve doesn't set them for tagged devices.
4. Applies the policy (Secrets request).

(Alternative considered: grant a `graf3x.com/cap/fleetcfg` app capability in the tailnet ACL, run serve with `--accept-app-caps`, and authorize from the `Tailscale-App-Capabilities` header, which serve also sets for tagged nodes. It moves policy into the ACL, so whois on the forwarded address stays the primary design.)

### Tailnet ACL (required before first deploy)

The sidecar gives a Fleet app its own tailnet identity. Its WireGuard traffic reaches fleet-mini's tailscaled as INPUT, not FORWARD, so the host's container guard (an iptables FORWARD rule that keeps containers off Fleet's MCP ports) cannot see it. The tailnet policy is therefore the only thing stopping the hub, or anything that compromises it, from reaching Fleet. The policy must contain:

- `tagOwners`: `tag:fleetcfg-hub` and `tag:fleetcfg-container` are owned by the owner login only. `FCFG_TS_AUTHKEY` is tagged, non-reusable where practical, and pre-authorized only for `tag:fleetcfg-hub`.
- Inbound: `src: [owner login, tag:fleetcfg-container]` → `dst: tag:fleetcfg-hub`, `ip: [tcp:443]`. Nothing else reaches the hub node, so direct connections to `:8080` or any other port are dropped before netstack. The hub itself narrows owner devices to pinned StableIDs.
- No grant has `tag:fleetcfg-hub` or `tag:fleetcfg-container` as its source. Default-deny then blocks all outbound tailnet traffic from them, including the Fleet controller's MCP port, fleetd on every host, Forgejo and the owner's devices. The hub reaches its sidecar's LocalAPI through the socket and needs no outbound tailnet access.
- `tests` entries assert that both tags are denied to the Fleet controller's MCP port and to fleet-mini and grafexnas in general, and that the owner and `tag:fleetcfg-container` are accepted on `tag:fleetcfg-hub:443`.

### Policy (`policy.toml` in the bundle)

```toml
[all]                      # granted only to callers that match a [host.*] or [tag.*] entry
keys = ["FCFG_GIT_TOKEN"]

[host.navistudio]
node = "nXXXXXXXXXXCNTRL"  # Tailscale Node.StableID
keys = ["GITHUB_PAT", "MCBOX_TOKEN"]

[host.lainskylake]
node = "nYYYYYYYYYYCNTRL"
keys = ["GITHUB_PAT"]

[host.minisserver]
node = "nZZZZZZZZZZCNTRL"
keys = []

[tag.fleetcfg-container]
keys = []
```

A `[host.*]` entry without `node` is a config error, and the hub refuses to start. `fleetcfg install` prints the machine's StableID (`Self.ID` from `tailscale status --json`) so the owner can pin it.

### Secrets request

1. The hub resolves the caller as in Caller identity. It uses `Node.StableID` as the identity and never `Hostinfo.Hostname`, which the device reports itself. A caller is accepted in only two cases:
   - (a) an untagged device owned by the owner login whose StableID equals the `node` of a `[host.*]` entry: that entry and `[all]` apply;
   - (b) a node carrying exactly `tag:fleetcfg-container`: only `[tag.fleetcfg-container]` and `[all]` apply, and `[host.*]` is never consulted.

   Any other caller gets 403 and nothing else, not even `[all]`, and the hub logs it. That includes the owner's phone, tablets and other unpinned owner devices, any StableID that matches no entry, and nodes with any other tag. Renaming a device changes nothing. A removed device that is re-added gets a new StableID and gets no keys until the owner re-pins it.
2. The hub looks up policy and returns `{granted: {NAME: value}, denied: [NAME]}`.
3. Responses carry `Cache-Control: no-store`. The hub logs one line per read (host, names, never values) and lists recent reads on the status page.

**Keys the hub serves.** Each key the hub can serve (FCFG_GIT_TOKEN, GITHUB_PAT, MCBOX_TOKEN, ...) must appear in three places that match exactly: `fleet.yaml` `keys:`; `compose.yaml` `environment:` as `NAME: ${NAME}`, on the `hub` service only and never on `tailscale`; and the key names in `policy.toml`. The owner sets each value with `fleet-key set NAME` and grants it with `fleet-key allow NAME fleetcfg-hub`. Fleet leaves a declared but unset or ungranted key empty, so the hub treats an empty or missing value as not available and returns it in `denied`, never as `""`. At startup the hub checks that every key named in `policy.toml` is in its environment; a missing one is logged and shown on the status page, without crashing, because a crash would fail Fleet's health check.

**Deploying the hub.** fleet.yaml declares `keys:`, so every hub deploy goes through Claude Code on the tailnet; the claude.ai Fleet connector refuses it. That includes every `policy.toml` change, because the policy ships in the bundle. Before the first deploy, the owner runs `fleet-key set` and `fleet-key allow ... fleetcfg-hub` for at least FCFG_TS_AUTHKEY and FCFG_GIT_TOKEN (or does this at /keys); check `list_keys` before deploying. Without FCFG_TS_AUTHKEY the sidecar can't join the tailnet; if the first deploy then fails Fleet's health check (every container up with no restarts for 15 s), an ops_log problem note opens and the next healthy deploy closes it.

**Rotation.** `fleet-key set NAME` changes the stored value. If it doesn't redeploy apps the key is granted to (see Open items), redeploy fleetcfg-hub from Claude Code on the tailnet, or `restart_app fleetcfg-hub` if a restart picks up new env values. Agents fetch the new value on their next full cycle (within `interval`) and rewrite `~/.t3/service.env`. New child processes see it right away; T3 sees it at its next when-idle restart (or, on desktop hosts, when the user restarts T3), and running sessions keep the old value until they end (up to 30 minutes, see Apply cycle step 5). Don't revoke the old value until every host reports it has the new one.

### Image updates

Fleet's automatic updates cover only single-service apps, and the hub has two services that can't be split, so `deploy/hub/fleet.yaml` sets `update: { policy: off }` and updates are handled like this:

- **Pinning.** Both images in `deploy/hub/compose.yaml` are pinned to exact versions (or digests), never `latest` or a floating tag. Fleet never downgrades a running image, so a rollback means pinning the previous version and redeploying.
- **Bumps.** Renovate runs on `Graf3x/fleetcfg` with its docker-compose manager limited to `deploy/hub/**` and opens PRs that bump the tags. Tailscale bumps are labelled `security` and not grouped. Each fleetcfg release bumps the hub image tag in the release commit.
- **Redeploy.** After a bump is merged, redeploy with `deploy_app` from Claude Code on the tailnet. The deploy's health check (`health.http` on the status endpoint, plus 15 s with no restarts) gates the change; if it fails, revert the tag and redeploy.
- **Staleness.** The status page and `/metrics` show the running tailscale and hub versions. A tailscale version more than 60 days behind the latest stable release is flagged and alerted through Grafana.

### Status page

Shows, for each host:

- the commit it has applied, against repo HEAD;
- its version, and `desiredVersion` (with `needs-upgrade` or `version-mismatch (managed by nix)`);
- the time of its last success;
- drift and error counts;
- skipped items and `secrets-stale`;
- T3 mode and refresh state (`restart pending`).

It also shows hub-side problems: keys named in policy but missing from the environment, and the running tailscale and hub versions.

Any host that has sent no status for 30 minutes (six missed liveness pings) is flagged. Alerting does not go through Fleet: fleet-mini is Fleet's controller host, so the hub can never get `fleetAccess`, and Fleet gives apps no other notification API. Fleet access for the hub is a non-goal. Instead the hub serves `GET /metrics` on the 8080 listener: `fleetcfg_host_last_seen_timestamp_seconds{host}`, `fleetcfg_host_last_success_timestamp_seconds{host}`, `fleetcfg_host_drift_total{host}`, `fleetcfg_host_errors_total{host}`, per-condition gauges for `stale`, `secrets-stale`, lock failures, fight lockouts, `hang-restart-lockout`, `update-failed` and `needs-upgrade`, and `fleetcfg_hub_build_info{version,tailscale_version}`. The existing Grafana on `nas` scrapes it at the hub's Fleet LAN name and owns the alert rules (silent for more than 30 minutes, `stale` for more than 1 hour, `secrets-stale` for more than 1 hour, 3 consecutive lock failures, a fight lockout, a hang-restart lockout, an `update-failed` or rolled-back update, `needs-upgrade` for more than 1 hour, a stale tailscale version), sending them through a contact point the owner configures. `/metrics` refuses requests that arrive through `fleetcfg.graf3x.com`. The alternative, if the owner would rather not depend on Grafana, is for the hub to POST alerts to an ntfy topic whose URL is an owner key (`FCFG_NTFY_URL`) declared under `keys:`.

## Security

- **Policy file is editable (accepted risk).** `policy.toml` lives in the hub bundle. Anyone who can deploy the bundle, including Claude Code on the tailnet, can change which host receives which key. The owner chose this over per-host key names and an owner-approved policy; revisit if it becomes a problem. Policy edits are deploys, and hub deploys need Claude Code on the tailnet (see Deploying the hub).
- **Machine identity is not user identity.** `whois` identifies the device. Any process on a granted device, including Claude sessions, can request that device's keys. That is unavoidable for config secrets, which end up readable on the device anyway. The enforced limit is that each pinned node (by Tailscale StableID) gets only its policy's keys. Unpinned owner devices, such as phones and laptops, get nothing. A process on a granted device cannot obtain another host's keys by renaming the device.
- **Tailnet ACL.** The hub's sidecar is a tailnet identity that the host's container guard can't see. The ACL in "Tailnet ACL" is mandatory and keeps `tag:fleetcfg-hub` and `tag:fleetcfg-container` from reaching Fleet or anything else (see Open items for the questions to the Fleet owner).
- **Status page on the LAN (accepted risk).** Fleet's `web:` port serves the status page on the LAN without sign-in. It shows host names, key names and recent reads, never values. If that becomes a problem, add app-level auth on 8080 (check Cloudflare Access's JWT when the request comes through the tunnel, and require a tailnet `whois` match otherwise).
- **Fleet's no-read-back rule.** Fleet itself still exposes no route that returns a key value. The hub is an app that serves values the owner explicitly allowed to it. Add a note to Fleet's owner-key spec (`docs/superpowers/specs/2026-11-11-owner-key-store-design.md`) recording this, so it isn't mistaken for an accidental violation.
- **Plaintext footprint.** Secrets never appear in the config repo or in managed config files. They exist in `~/.t3/service.env` on every host (0600 on Linux, ACL'd to the user and SYSTEM on Windows), in container profile env files (0600), in the environment of processes fleetcfg and the T3 launcher start, in the hub's env file and container, and in the local cache (DPAPI-encrypted on Windows, a 0600 file on Linux). They are never written to HKCU\Environment or any other persistent user environment.
- **Releases.** Releases are signed (ECDSA P-256 over `SHA256SUMS`, DER-encoded, embedded public key), and the watchdog refuses unsigned or mismatched assets.

## Builds, releases, Nix, containers

### Repo layout (`Graf3x/fleetcfg`)

```
src/FleetCfg.Core       manifest, planner, merge engine, targets (pure; most tests here)
src/FleetCfg.Platform   junction retarget, Job Objects, file locks, task XML (Windows P/Invoke)
src/FleetCfg.Agent      -> fleetcfg
src/FleetCfg.Watchdog   -> fleetcfg-watchdog
src/FleetCfg.Hub        -> hub container
tests/                  unit, golden, integration
deploy/hub/             fleet.yaml (name: fleetcfg-hub, ports, web, publish: access,
                        hostname: fleetcfg, update: { policy: off }, keys),
                        compose.yaml, serve.json, policy.toml.example
renovate.json           docker-compose manager limited to deploy/hub/**
nix/  flake.nix         packages, NixOS module, OCI image
install.ps1  install.sh
```

### Stack

- .NET 10, `PublishAot`, `InvariantGlobalization`, AOT and trim warnings as errors.
- System.Text.Json with source generation for fleetcfg's own files (state, heartbeat, fragments). JSON targets are parsed strictly (comments and trailing commas rejected) and merged through `JsonNode`, which keeps key order.
- Tomlyn, pinned to one major version. The manifest, the policy and fragments are read through its untyped model (TomlTable/TomlArray), which is AOT-safe. For Codex's `config.toml`, edits go through the full-fidelity syntax tree so comments and formatting survive. fleetcfg builds every node it inserts and emits only TOML 1.0 forms: single-line inline tables with no trailing comma, no `\x` escapes, times with seconds. Tomlyn parses TOML 1.1, but Codex uses its own Rust parser, so fleetcfg's output must not depend on anything 1.1 relaxes. If the syntax-tree spike (Open items) shows inserting or removing nodes is unworkable, managed Codex keys move to a single fleetcfg-owned table block that is regenerated whole, and everything outside it is left untouched.
- Change detection hashes files with System.IO.Hashing `XxHash128`, which is managed and needs no OpenSSL, so `apply --from-dir` can't fail on a missing libssl. SHA-256 is used only for releases. On Linux, .NET loads `libssl.so.3` and `libcrypto.so.3` at runtime even under AOT, for hashing, ECDSA and TLS; every install target and image must provide them. (`StaticOpenSslLinking` is an option for the Linux release binaries, at the cost of a rebuild for each OpenSSL fix.)
- System.CommandLine for argument parsing.
- Windows tasks are registered with `schtasks /Create /XML`, because the COM API doesn't suit AOT. The task XML is built from a template under test, and every setting is written explicitly, never left to defaults: a LogonTrigger for the current user plus a TimeTrigger repeating every 5 minutes indefinitely (Repetition Interval=PT5M, no Duration), `ExecutionTimeLimit=PT0S` (the default PT72H would kill both processes 3 days after logon), `DisallowStartIfOnBatteries=false`, `StopIfGoingOnBatteries=false`, `MultipleInstancesPolicy=IgnoreNew`, `StartWhenAvailable=true`, `Hidden=true`, `AllowHardTerminate=true` and Priority 7 or higher. RestartOnFailure (count 3, interval PT1M) stays, but it covers only launch failures; it does not restart a process that crashed, so liveness never depends on it.
- Windows console handling. `fleetcfg.exe` stays a console-subsystem CLI. `fleetcfg-watchdog.exe` is built as `OutputType=WinExe`, since it has no interactive output. The `fleetcfg` task's action is `fleetcfg-watchdog.exe run-hidden -- fleetcfg.exe daemon`: the WinExe starts the daemon with `CreateNoWindow=true`, holds it in a Job Object with kill-on-close, waits, and exits with its exit code, so Task Scheduler still owns the process and `schtasks /End` stops the whole tree. The daemon's windowless console is inherited by git and tool children. As a second guard, both binaries embed an app manifest with `consoleAllocationPolicy` set to `detached`, which on build 26100 or later (Windows 11 24H2 / Server 2025) gives a task launch no console window while terminal launches still use the terminal. Never use DETACHED_PROCESS, which makes each console child allocate a visible window. Every child process the daemon or watchdog spawns sets `CreateNoWindow=true`. `fleetcfg doctor` reports the Windows build and checks the registered task XML for the settings above.

### Install

- `install.ps1` / `install.sh` downloads a release, verifies the same DER signature (install.sh with `openssl dgst -verify`, install.ps1 with .NET and `DSASignatureFormat.Rfc3279DerSequence`), and runs `fleetcfg install --repo https://git.int.graf3x.com/grafex/agent-config`.
- `install.sh` checks `ldd --version` and stops with a clear message below the glibc floor or on musl. It refuses on NixOS (`/etc/NIXOS`) and points to the flake.
- `fleetcfg install` registers both tasks or units and prints the machine's Tailscale StableID for the hub policy.
- Existing Windows hosts are bootstrapped once through a T3 `delegate_task`, since there is no SSH.

### CI and releases (GitHub Actions)

- Native runners per OS (windows for win-x64; ubuntu-24.04 and ubuntu-24.04-arm for linux-x64 and linux-arm64), because AOT cannot build for another OS. A Linux AOT binary runs only on the glibc it was linked against or newer, so each Linux job builds inside an old-glibc container rather than on the runner image: the .NET cross-build prereqs image (`mcr.microsoft.com/dotnet-buildtools/prereqs:*-net10.0-cross-<arch>`, with `-p:SysRoot=$ROOTFS_DIR`) or `debian:12` with clang, zlib1g-dev and the .NET 10 SDK. The documented glibc floor is that image's glibc (2.36 on debian:12). No musl assets are published.
- Each job runs the tests, then smoke-tests the published AOT binary on the runner and in the oldest supported base image (for example `docker run --rm -v $PWD/out:/o debian:12-slim /o/fleetcfg --version`, plus an `apply --dry-run --from-dir` fixture).
- A tag produces assets and a GitHub Release. The tag job signs `SHA256SUMS` with `openssl dgst -sha256 -sign` using the release key from a GitHub secret, then verifies it twice before publishing: with `openssl dgst -verify` (the install.sh path) and with the freshly built AOT binary's `fleetcfg verify-release`. A mismatch fails the release.
- Forgejo pull-mirrors the source. Forgejo is tailnet-only and GitHub runners can't reach it, so there is no Forgejo release fallback.

### Nix

- `packages.fleetcfg` builds from source with `buildDotnetModule` (AOT), with the update mode set to `external` and `runtimeDeps = [ openssl ]`, because .NET dlopens `libssl.so.3` at runtime and without it the Nix wrapper only adds ICU. It also adds the OpenSSL lib path to the binary's RUNPATH (`patchelf --add-rpath ${lib.getLib openssl}/lib`), so the unwrapped binary works when the image or the module runs it directly. The fallback, if AOT-in-Nix proves painful, is packaging the signed release binaries with `autoPatchelfHook` for the ELF interpreter and NEEDED libs, plus `runtimeDependencies = [ openssl ]` (autoPatchelf can't see the dlopen).
- `nixosModules.fleetcfg` has options `enable`, `user`, `repo`, `interval` and `package`. It runs both the agent and the watchdog as systemd user units with linger, with `ExecStart` pointing at store paths (not `~/.fleetcfg/bin/current`) and the update mode `external`. systemd restarts the agent when it crashes; the watchdog only restarts a hung agent with `systemctl --user restart`.
- `packages.oci` is built with `dockerTools.buildLayeredImage` and contains fleetcfg (whose closure includes openssl), git and cacert, with `SSL_CERT_FILE` set. It has two entrypoints: `fleetcfg daemon` for long-lived containers and `fleetcfg exec -- <cmd>` for short-lived ones.

### Containers

By default a container needs no tailnet:

1. The host agent writes a container profile to `~/.fleetcfg/containers/<name>/`: rendered files plus an env file (0600), filtered by policy.
2. The container bind-mounts the profile read-only.
3. Inside the container, `fleetcfg apply --from-dir` applies it; under `fleetcfg exec` the env file's values go only to `<cmd>`'s environment.

Optionally, a container can join the tailnet as `tag:fleetcfg-container` and talk to the hub directly. It then gets only the `[tag.fleetcfg-container]` grant and, under the tailnet ACL, can reach only `tag:fleetcfg-hub:443`.

## Testing

- **Merge engine.** Covers:
  - only managed leaves are written;
  - a key dropped from a fragment is removed;
  - unknown keys are preserved;
  - invalid files are rejected, and a comment or trailing comma in a JSON target is rejected without writing;
  - `"valueRedacted"` entries are left alone;
  - TOML comments and formatting survive adding, changing and removing keys and tables (golden files compared byte for byte outside the edited spans);
  - the TOML emitter never produces 1.1-only syntax: a CI step parses every golden Codex `config.toml` output with a strict TOML 1.0 parser (a small Rust check using the `toml` crate version Codex pins) and fails the build if it rejects any;
  - a `${NAME}` in a target whose `secrets` mode is not `dollar-brace` is rejected, and Codex env-name references resolve to delivered names;
  - T3 keyed arrays: (a) a user-added env entry between two managed ones survives and keeps its position; (b) removing one managed header from a fragment removes only that header; (c) a fragment with `sensitive: true` on `"Bearer ${GH_TOKEN}"` fails validation; (d) a settings.json in which T3 has redacted a managed entry plans one rewrite and no fight; (e) a map-shaped `headers` fragment fails validation; (f) a server name starting with a digit or `_` fails validation;
  - writes: first-time create and update both use the same rename path, and a failed rename leaves the target unchanged.
- **Planner.** Golden snapshot tests that run a fixture repo against a fake home directory (`--home` override). Includes: a commit with a higher `schema` and a new section, run by an old agent, produces `needs-upgrade` with the right `desiredVersion` and no writes; an unowned `[[file]]` dest produces `conflict-unowned`; an `[[ensure]]` whose tool is too old is skipped, not failed.
- **Integration.**
  - A Docker test with three Linux nodes: apply, drift, and pruning a removed key.
  - A Windows CI job that applies to a temporary profile.
  - A Windows CI job that registers both tasks, exports them with `schtasks /Query /XML`, and asserts `ExecutionTimeLimit=PT0S`, both battery flags false, `MultipleInstancesPolicy=IgnoreNew` and the repeating trigger, so a silent default such as PT72H can't slip back in. A unit test asserts the same on the generated XML. The job then starts the task and asserts that no visible window is created (the process `MainWindowHandle` is 0 and no conhost or Windows Terminal window belongs to it).
  - A NixOS VM test (`nixosTests`) that bumps `[agent] version` and asserts that no download happens and `version-mismatch` is reported.
- **Watchdog.** Injected failures prove rollback and control: a hung agent, a crash loop, a bad release that never becomes healthy, and a release that can't execute (`update-failed`, not marked bad). A slow but healthy cycle (two ensures that each hit their timeout) is not killed. Two concurrent `fleetcfg daemon` starts leave exactly one running. A kill between writing `current.json` and the link retarget, and between the temp symlink and the rename, still comes up healthy at the next logon or boot.
- **Releases.** A unit test verifies a fixed OpenSSL-generated DER signature fixture; a negative test passes a P1363 signature to the DER path.
- **Hub.** `whois` sits behind an interface, so policy decisions and refusals are tested without a tailnet:
  - `/v1/secrets` on the 8080 listener returns 404, including with a forged `X-Forwarded-For` or `Tailscale-User-Login`; the status page returns 404 on the socket listener;
  - a request on the socket listener with a missing or multi-valued `X-Forwarded-For`, or a whois error, gets 403;
  - a tagged node with no user login is matched by its tag policy only, even if it reports hostname `navistudio`;
  - an unpinned owner device is refused and gets no `[all]` keys; a StableID mismatch is refused; a renamed device keeps its own grant and gains no other host's;
  - an empty key value is returned in `denied`, never as `""`.
- **AOT.** Every CI job runs the published native binary, not just `dotnet test`. CI also loads `packages.oci` and, inside it, runs `fleetcfg apply --from-dir` on a fixture, verifies a signature on a fixture `SHA256SUMS`, and makes one HTTPS request. The same checks run on a minimal base image without libssl, where they must fail with a clear error.

## Open items / verify first

Each of these blocks the part of the build it names.

- **Tomlyn syntax-tree spike** (blocks the TOML merge engine). Show adding, changing and removing a top-level key, a key in an existing table, a new table and a whole table in a Codex `config.toml`, with the surrounding comments byte-for-byte unchanged. If it fails, use the regenerated fleetcfg-owned block (see Stack).
- **Fleet hub probe bundle** (blocks hub code). Deploy a throwaway two-service bundle `nsprobe` on mini: `tailscale/tailscale:<pinned>` in userspace mode (`TS_USERSPACE=true`, `TS_SOCKET` and `TS_STATE_DIR` set as in Hub, no `cap_add` or `/dev/net/tun`) with a `serve.json` that proxies `:443` to a Unix socket, and a minimal hub skeleton with `network_mode: service:tailscale` listening on that socket and on `0.0.0.0:8080`. Publish `20xxx:8080` on the `tailscale` service, with `ports`, `web` and `publish: access` in fleet.yaml. Pass if: (a) Fleet accepts the compose (`network_mode`, the binds); (b) the LAN URL serves the 8080 page; (c) from a tailnet device, a request through serve arrives on the socket with `X-Forwarded-For` set to the real client address, a client-supplied `X-Forwarded-For` doesn't survive, and LocalAPI whois resolves it to the right StableID and tags; (d) from another tailnet node, direct TCP to `:8080` and other ports fails under the ACL. If (a) rejects `network_mode`, or serve can't target a Unix socket, use the `tsnet` front fallback.
- **Fleet owner questions** (block the first hub deploy). Does Fleet MCP authorize tailnet callers by source address alone, or does it whois them and accept only owner-login devices? Are app containers with their own tailnet sidecar allowed? (If Fleet trusts the source address alone, the ACL is mandatory and Fleet should also reject tagged nodes other than its hosts.) Does `fleet-key set` redeploy the apps a key is granted to? Note that the nas container guard currently reports `failed` (no mangle FORWARD chain).
- **AOT-in-Nix build** (blocks the Nix packages). Build `packages.fleetcfg` with `buildDotnetModule` and AOT, `runtimeDeps = [ openssl ]` and the RUNPATH patch, and run the OCI checks from Testing. If it proves painful, switch to packaging the signed release binaries.
- **Task Scheduler XML integration test** (blocks the Windows installer). Register, export and assert the task settings on the Windows CI runner, confirm the `run-hidden` launch shows no window and that `schtasks /End` stops the daemon's whole tree, and run the same check by hand on the oldest Windows build in the fleet.
- **Codex `min_version` check** (blocks the `[[ensure]]` example). Confirm the lowest Codex version that has `codex plugin marketplace add|list` (0.174 verified; older releases unchecked) and set `[tools.codex] min_version` to it. Confirm the T3-bundled Codex path layout on Windows and Linux.
- **T3 restart path** (blocks `t3_refresh`). Confirm how to restart the T3 service launcher (not only the server child) on Windows and Linux, and whether `t3 service restart` does that. Record LainSkylake's and MinisServer's T3 mode from `t3 status --json`.

## Out of scope for v1

- Two-way sync, or committing local edits back.
- Webhook-triggered cycles.
- Updating T3, Claude or Codex, which T3 already does.
- T3 managed policy.
- A Forgejo release mirror.
- macOS hosts, although nothing here precludes them later.
- JSONC merge targets (Grok Build or VS Code user `settings.json`).
- MCP servers for Claude or Codex running outside T3.
- Alpine and other musl-based images.
- Fleet access for the hub.
