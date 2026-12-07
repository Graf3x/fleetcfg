# fleetcfg council brief

Three reviewers (astra, fable, opus) are working on this together. Each reviewer writes only to its own files in `S:\source\fleetcfg\docs\council\`. Don't edit the design doc, don't edit another reviewer's file, and don't run git commit.

## What fleetcfg is

Read the full design first: `S:\source\fleetcfg\docs\plans\2026-12-06-fleetcfg-design.md`.

In short, fleetcfg is a .NET AOT agent plus a watchdog that keeps coding-agent config in step on every host. It reads one git config repo (Forgejo `grafex/agent-config`) and writes out skills, Claude/Codex/T3 settings, instructions and MCP entries. It runs on Windows, on Linux, and in Docker/Nix containers. A hub, run as a Fleet app on the owner's homelab, hands out secrets and shows fleet-wide status.

## Hosts

All hosts are on one Tailscale tailnet:
- navistudio, the main dev box (Windows; T3 Code runs inside the desktop app)
- lainskylake and minisserver (Windows; T3 linked environments)
- fleet-mini, the Fleet controller (Linux)
- grafexnas, a NAS running Grafana (Linux)

No host has SSH. Remote control goes through T3 Code `delegate_task`. Fleet deploys compose bundles. Its owner-key store lives on the NAS, and it can only hand keys to apps as env vars at deploy time.

## New direction from the owner (this overrides the design where they conflict)

> "I do not want to over engineer this problem, so at every step remember the end goal is to have a solution that is near or totally one click to set up and maintain, this is going to be ran on my tailnet which is all the added security I am worried about right now"

What that means:
- **Security:** treat the tailnet as the security boundary. Hardening layered on top of it is a cut candidate unless it's nearly free: StableID-pinned policy files, Unix-socket-only listeners, signed self-update manifests, ACL tag gymnastics, probe bundles.
- **Setup:** one command or one click per host, with no hand-edited files per host.
- **Upkeep:** after setup, changing config is "push to the config repo" and nothing else. Upgrading fleetcfg itself should be just as automatic.
- **Complexity has to earn its place.** Prefer fewer moving parts, fewer binaries and fewer formats. If git, Tailscale, Fleet, T3 or the OS service manager already does a job, use that instead of building it.

## Owner decisions made before this direction

Some of these may now be worth revisiting. Flag any reopening clearly as **REOPENS: <decision>**.
- The config repo is the only source of truth. Sync is one-way (repo to host).
- Third-party skills are vendored into the repo. Installer CLIs are used only for plugin registration.
- Only the declared keys in shared JSON/TOML settings files are enforced. Other keys are left alone.
- Secrets come from a broker that runs as a Fleet app and draws on Fleet's key store. The design calls it the "hub".
- The watchdog's jobs are self-updating the agent, health and hang detection, and fleet-wide status.
- On Windows it runs as a per-user scheduled task.
- Containers (Docker and Nix) are in scope.
- The source lives on GitHub `Graf3x/fleetcfg`, mirrored to Forgejo. The name is fleetcfg.
- The code is .NET AOT and must work on Linux and in Docker/Nix containers.
