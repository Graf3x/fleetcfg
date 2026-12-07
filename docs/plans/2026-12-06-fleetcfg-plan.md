# fleetcfg implementation plan

> **For Claude:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task by task.

**Goal:** Push to one config repo, and every host and container converges on the same coding-agent config, with one-command setup and no upkeep.

**Architecture:**
- One .NET Native AOT binary, `fleetcfg`. The OS timer runs it every 5 minutes.
- It downloads the public `grafex/agent-config` repo as a tarball from the tailnet-only Forgejo.
- It applies managed files, skills and JSON keys atomically, pruning anything removed from the repo.
- It gets secrets from `fleetcfg-hub`, a single Fleet container behind the tailnet-only `int` edge.
- It updates itself from a version pin in the config repo.

**Tech stack:**
- .NET 10 with C# Native AOT, and System.Text.Json with source generation.
- xunit.v3 on Microsoft.Testing.Platform.
- GitHub Actions for CI and releases; release assets plus a GHCR hub image.
- Fleet, using `fleet.yaml` and `compose.yaml`.
- Windows Task Scheduler and `systemd --user`.

**Contract:** [the design](2026-12-06-fleetcfg-design.md) plus [the coordinator rulings](../council/DECISIONS.md). If a plan file contradicts either one, the design and rulings win.

---

## How this plan was made

Three models wrote it as a council over five rounds through T3 `delegate_task`: Astra 6.2, Fable 5.2 and Opus 5.5.
1. Each reviewer independently wrote a cut list.
2. They converged on one design.
3. Each wrote one section of the plan.
4. Each reviewed another reviewer's section.
5. Each fixed every blocking finding in its own section.

The round notes, reviews and dispositions are in [`docs/council/`](../council/). Each section file ends with a "Review disposition" table.

## Sections, in order

| Milestone | File | Author / reviewer | Shape | Verified |
|---|---|---|---|---|
| **M0**: scaffold, CI, spikes S1–S5 | [plan-m0.md](../council/plan-m0.md) | fable / opus | 13 tasks, full code, runbook with exact commands and `delegate_task` briefs | Scaffold red→green and AOT publish on navistudio. The S2 main phase was run end to end. The F5 fallback rows and the reboot steps have not been run. |
| **M1**: local engine | [plan-m1.md](../council/plan-m1.md) | opus / astra | Interfaces section, then Tasks 0–18 in strict TDD with complete code | Every task was replayed from M0's scaffold and failed, then passed. 182 tests pass (Windows 0 skipped, Linux 1 skipped). Both AOT binaries pass the smoke fixture. |
| **M2–M5**: fetch, install, self-update, hub, ensures, containers | [plan-m2-m5.md](../council/plan-m2-m5.md) | astra / fable | 12 task-level TDD tasks, with key code for anything subtle and `DEPENDS ON S<n>` branches | Written against M1's real interfaces. Not executed. Expand each task to full code as it's reached, because several depend on spike results. |
| **M6**: optional | Design doc, "Milestones" | — | Built only when the owner names a need | — |

## Execution order and gates

1. **M0, Tasks 1–4:** scaffold, CI, the address scrub, both repos published. **Gate:** CI is green on ubuntu and windows, and the address check passes.
2. **M0, Tasks 5–13:** the spikes. Run S3 → S4 → S2 → S1 → S5, then Task 13 writes `docs/spikes.md` and updates the design. **Gate:** every `DEPENDS ON S<n>` in plan-m2-m5 is resolved to one branch.
3. **M1:** Task 0 should be a no-op after M0. **Gate:** the M1 acceptance test (plan-m1 Task 17) and the AOT smoke check (Task 18) are green in CI.
4. **M2 → M3 → M4 → M5,** in order. Self-update (M3) lands before the hub, so every later milestone reaches hosts without anyone touching them. **Gate per milestone:** its acceptance test in the design's milestone table, recorded with the tick start, apply completion and render times (ruling A3).

## Owner actions

These are collected from plan-m0. Ask for them once, up front.

| # | When | Action |
|---|---|---|
| O1 | M0 Task 3 | Look over the address scrub, confirm the first public push, and create `grafex/agent-config` on Forgejo as a public repo. Turn on GitHub secret-scanning push protection for `Graf3x/fleetcfg`. |
| O2 | M0 Task 11 | Approve the canary key for `fcfg-echo`, then set a new value for it once. |
| O3 | M0 Task 10 | Reboot lainskylake and minisserver once each, or approve the agent doing it. |
| O4 | M0 Task 12 | In T3 on navistudio: add and later delete one MCP server, open a few threads, and quit and restart T3 from the Start menu three times. |
| O5 | M4 | `fleet-key set <NAME>` and `fleet-key allow <NAME> fleetcfg-hub` for each exported secret, on the mini-PC or at `/keys`. |

## Rulings that changed the design during planning

All of these are in [DECISIONS.md](../council/DECISIONS.md):
- **O2.** Literal `env`/`headers` values are allowed if they pass the secret-like scan. `oauth.clientSecret` must always be a reference.
- **O3.** The manifest's `hub` is authoritative. Only the repo URL is compiled in.
- **O7.** Status values are camelCase strings in `state.json` and `/v1/sync`.
- **R2.** The hub ships as `ghcr.io/graf3x/fleetcfg-hub:<version>`, and Fleet only pulls it.
- **R3.** Only binary failures (exit code 70 or above, a crash, or a time-limit kill) count toward the 3-strike revert.
- **R7.** Task Scheduler's time limit kills only `fleetcfg`, not its children. Children have their own timeouts with a tree kill.
- **F5.** Depends on S5. If desktop T3 doesn't read `service.env`, desktop-mode hosts also get the secrets as user environment variables.
- **F8.** No private IPv4 literals under `docs/`. CI enforces this.

## Done

v1 is done when the M5 acceptance test passes and every host's status-page row is green. After that, the owner's whole upkeep is pushing to `agent-config`, including bumping `agent.version`.
