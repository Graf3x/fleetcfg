# Round 4: cross-review, then fix your own section

First read `docs/council/DECISIONS.md` (coordinator rulings, which are final) and the updated design doc.

## Part A: fix your own plan file

Bring your own file in line with three sources:
- **DECISIONS.md.** Every ruling that touches your milestones.
- **The "Handoff" section of `plan-m0.md`.** It lists the mismatches between the three files:
  - the `dotnet test --project` form;
  - `release.yml` doesn't exist yet: M2 must create it;
  - M0's CI has two separate AOT jobs, not a `matrix.rid`;
  - `<Version>` lives in `Directory.Build.props`.
- **The "Interfaces" section of `plan-m1.md`.** plan-m2-m5 must use these real types and names. Delete the provisional ones.

Edit only your own plan file. Specific items per owner:
- **opus (`plan-m1.md`):**
  - O7: camelCase enum strings in `state.json`, set now.
  - O2: literal `env`/`headers` values are allowed if they pass the secret-like scan.
  - O3: the manifest's `hub` is authoritative.
  - Task 0 and Task 18 must match M0's actual scaffold and CI.
- **astra (`plan-m2-m5.md`):**
  - F6 test command form.
  - Create `release.yml` in M2.
  - Use M1's real interfaces.
  - O3: hub URL from the manifest; only the repo URL is compiled in.
  - O5: persisting restart-pending.
  - A1: install repairs a missing binary.
  - A2: sync contract.
  - A4: `exec` never self-updates.
  - F3: libssl3 and CA certs in the acceptance image.
  - F4: hub pinned to `mini`.
  - F5: the desktop-mode env fallback, DEPENDS ON S5.
- **fable (`plan-m0.md`):** make sure the scaffold matches what plan-m1 Task 0 checks (`fleetcfg.slnx`, `global.json` runner, paths), and that S5 explicitly answers F5: does desktop T3 on navistudio resolve `${NAME}` from `service.env`?

## Part B: review one other file

| Reviewer | Reviews | Output |
|---|---|---|
| astra | `plan-m1.md` | `review-astra-on-m1.md` |
| opus | `plan-m0.md` | `review-opus-on-m0.md` |
| fable | `plan-m2-m5.md` (after astra's Part A, if it's done; otherwise review the current version and say which) | `review-fable-on-m2-m5.md` |

Look for:
- bugs in the code;
- tests that wouldn't fail first or that test nothing;
- steps that wouldn't run as written on Windows or Linux;
- contradictions with the design, DECISIONS or the other plans;
- **over-engineering**: anything not needed by a milestone acceptance test or by one-click setup.

List each finding as **BLOCKING** or **NIT**, giving the location, the problem and the fix. Keep the review under 120 lines. Don't edit the file you're reviewing.

## Final reply

One line covering what you changed in your own file, then the number of findings in your review (blocking/nit) and the two paths.
