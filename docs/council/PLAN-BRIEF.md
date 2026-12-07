# Round 3: write the implementation plan

The council converged, and the coordinator rewrote the design. **Read `S:\source\fleetcfg\docs\plans\2026-12-06-fleetcfg-design.md` first.** It is the contract. Where your round-2 file disagrees with it, the design wins. If the design is wrong on a point, say so in a "Design issues" section at the end of your file; don't plan around the problem silently.

Owner decisions settled 2026-12-06:
- Both repos are public: GitHub `Graf3x/fleetcfg`, and `grafex/agent-config` on the tailnet-only Forgejo.
- If the edge fence can't work, LAN exposure is accepted.
- lainskylake and minisserver auto-logon.
- Don't over-engineer. Aim for one-click.

## Format (all sections)

The reader is a skilled .NET engineer with zero context and weak test-design instincts. Write for them.
- Number tasks. Each task lists **Files** (create, modify, test) with exact paths under `S:\source\fleetcfg\`. Then give steps of 2–5 minutes each, in TDD order:
  1. write the failing test (full code);
  2. run it with the exact command and the expected failure;
  3. write the minimal implementation (full code);
  4. run it and expect a pass;
  5. commit with the exact `git commit -m "..."`.
- Use conventional commit subjects. No AI attribution or Co-Authored-By lines.
- Stack:
  - .NET 10 SDK, C# with `Nullable` and `TreatWarningsAsErrors`;
  - xUnit v3 (or plain xUnit) for tests;
  - System.Text.Json with source generation (`JsonSerializerContext`), plus `JsonDocument`/`JsonNode` for merges. No reflection serialization, since the code is AOT.
- Make tests hermetic: temp dirs as fake homes, and no network in unit tests. Use injectable `HttpMessageHandler` and clock where needed.
- YAGNI. If a task isn't required by an acceptance test in the design's milestone table, cut it.

## Your section

| Reviewer | Output file | Scope |
|---|---|---|
| fable | `docs/council/plan-m0.md` | **M0 spikes S1–S5 as a runbook.** For each spike: exact commands, the throwaway code (full), where it runs (which host; remote Windows hosts go through T3 `delegate_task`, and give the delegate brief text), what to record, and pass/fail criteria. Include a task for scaffolding the solution, `.gitignore`, `Directory.Build.props` and the GitHub Actions AOT build skeleton, so the spikes can use CI. The results go to `docs/spikes.md`. |
| opus | `docs/council/plan-m1.md` | **M1 local engine in full TDD detail.** Cover manifest parsing (with the schema gate), `when` evaluation and tool resolution, file targets, skills with markers, JSON managed-key merge with last-applied pruning, the `t3-settings` validator, atomic write plus takeover backup, `state.json`, the `apply --from-dir --home --dry-run` CLI, and the M1 acceptance test as an integration test over a fixture repo. Give complete code. |
| astra | `docs/council/plan-m2-m5.md` | **M2–M5 in task-level detail.** Give files, test names with what each asserts, and the key code for anything subtle: the task XML, the systemd units, rename-swap and trial logic, `/v1/sync` contracts, `service.env` format and ACLs, the ensure runner with process-tree kill, the `exec` entrypoint, and the hub `fleet.yaml`/`compose.yaml`. Mark the decisions that depend on a spike result as `DEPENDS ON S<n>`, giving both branches briefly. Full code isn't required where it's routine, but interfaces must match M1 (coordinate by reading `plan-m1.md` when it appears; opus writes it in parallel). |

Write only your file. Don't touch other files and don't commit. Your final reply should be a 5-line summary plus the file path.
