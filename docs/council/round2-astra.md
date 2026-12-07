# Round 2 · Astra

## Final positions

1. **Runtime.** I concede to Fable and Opus. Run one bounded `fleetcfg run` every five minutes. The scheduler owns the deadline and the next attempt. The hub flags missed reports.
   Windows needs a repeating trigger usable before interactive logon on both headless workers. Prove the task identity can load the intended profile and fetch over HTTPS after reboot. A daemon registered with the same interactive token has the same boot dependency.
   Keep a stable, short-lived task launcher for release recovery. It records a trial before starting the candidate from a separate path. An unconfirmed trial after a kill, crash or reboot selects the previous executable on the next tick. A successful local health check confirms the trial independently of hub availability.

2. **Config delivery.** Choose **(b)**. Fable's anonymous Forgejo check removes the reason for my token bootstrap. Create the config repo as anonymously readable on the internal instance, with authenticated writes. Verify the actual repo's visibility and anonymous fetch before rollout.
   Use the Git CLI already on the hosts and include it in networked workload images. Keep the last valid checkout for offline repair. Ordinary config pushes can then converge during a broker outage, with existing secret deliveries retained.

3. **Hub access.** Choose **(a)** if Fleet can restrict the backend to the edge and the edge itself admits only tailnet traffic. Fable demonstrated HTTPS reachability and an open LAN backend port. Internal DNS alone establishes neither restriction.
   Enforce the edge-to-backend path at ingress or by an unambiguous trusted immediate peer. Test the raw LAN port and the edge via its LAN address with the correct TLS hostname. If either returns the canary, use **(c)** with no published backend port before granting real keys.

4. **Manifest.** Choose Opus's `fleetcfg.jsonc`. The shipped .NET JSON parser supports human comments in the manifest; consumer JSON stays strict.
   Keep one exact release pin readable before parsing targets. An older binary encountering unsupported config leaves the last good revision applied and reports the reason.

5. **Codex TOML.** Move the merge to a late milestone, as Fable suggests. Without it the owner loses fleet enforcement of native settings such as the default model or approval policy. Instructions, skills, plugin registrations and MCP inside T3 still converge.
   Inventory the actual keys first. Implement only for a requested key, preserving comments and unrelated settings and testing the candidate with Codex. Otherwise leave the target out of v1.

6. **Nix and Linux.** Choose Fable's thin flake around the glibc-floor release. Package the ELF interpreter, OpenSSL runtime and CA roots correctly, and test HTTPS on NixOS and in a Nix-built image. Retain the designed x64/arm64 Linux release targets.
   A Nix store path is immutable. The deployment that owns the package must consume the release pin and retain the previous generation. Include that rollout in acceptance. A static build is unnecessary for the stated glibc targets.

7. **chezmoi.** Yes to Opus's one-hour milestone-0 comparison. Give it the same mixed-ownership fixture as the proposed engine, including deletion of a formerly managed T3 header after an intervening local edit.
   Count the custom state, scripts and validators required. Adopt it only if it reduces the shipped implementation and preserves one-command setup. Replacing the owner's .NET AOT agent would need an explicit decision.

8. **Containers and drift.** Both reviews make `exec` useful for new containers, but an entrypoint runs only at startup. For a long-lived workload, run the same bounded apply on the host timer against its mounted writable config home, under the workload UID or equivalent permissions.
   Check installed plugins periodically even at the same SHA. Clearing a plugin cache is drift. Distinguish files applied from settings or rotated secrets loaded by a running process. Report pending activation until a supported reload or relaunch.

## Milestone 0 spikes

- On lainskylake and minisserver, verify the unattended task context after a cold boot before anyone signs in. Check the target home, HTTPS, and termination of a sleeping child and grandchild. Verify a second tick succeeds. Test a noninteractive per-user principal if interactive logon is absent. Record any one-time credential or privilege requirement. On navistudio, check for window flashes.
- Use a dummy secret on the actual Fleet route. Check tailnet HTTPS succeeds, raw LAN and LAN-to-edge requests cannot retrieve it, and a rotation reaches the existing broker via the documented Fleet recreate operation. Exercise the unpublished sidecar route only if the edge fails isolation.
- With credential helpers disabled, fetch a disposable anonymously readable repo on the same Forgejo and a public release asset from the target OSes. Repeat in the intended networked container base. Verify the repo contents are suitable for anonymous reads on that instance.
- Timebox chezmoi to one hour with an add/edit/delete fixture and a second no-op apply. Inventory the Codex TOML keys the owner would actually enforce and save one representative commented fixture if any are needed.
- Package a minimal HTTPS-capable AOT build in the flake. Run it in a NixOS user timer and a Nix-built image. Identify the actual deployment action that consumes a new release pin for both. Check the workload UID can read and update its mounted home.

## Merged milestones

| # | Deliverable | Acceptance test |
|---|---|---|
| 1 | Local apply, vendored skills, instructions, managed JSON and T3 validation | Apply twice to a mixed home, remove a managed header, and apply again. The second run writes nothing, the user's neighbouring header survives, and an invalid candidate leaves the live file intact. |
| 2 | One-command install, anonymous Git fetch, per-user OS timers | From fresh Windows and Linux profiles, run the installer twice and push a skill. One scheduled job per host applies it within one interval plus run time, including after a headless worker reboot. |
| 3 | Bounded runs, staged releases and unattended rollback | Hang an apply with a live child, then stage a candidate that passes preflight but dies on startup. Interrupt a trial with a reboot. The next eligible tick clears the process tree or resumes cleanly, runs the prior release, and later accepts a good pin. |
| 4 | Single Fleet broker for named secret exports and per-host status | Rotate a canary and verify delivery to the consumer on its next eligible launch. A direct LAN caller cannot obtain it. A stopped task becomes stale on the status page; an offline broker leaves existing deliveries intact. |
| 5 | Plugin registration and T3 activation | Clear a declared plugin's cache without a repo change. A later run reinstalls it. An idle service picks up a rotated test key, an active session survives, and desktop T3 reports pending relaunch. |
| 6 | Docker jobs, running workloads, Nix package and release rollout | One push changes a skill in the next Docker job, an already-running workload's mounted home and a NixOS user profile. A release-pin bump rolls the Nix/image deployments forward, and a failed deployment retains the working generation. |
| 7 | Native Codex settings, if the inventory supplies a real key | Add, change and remove that key in the commented fixture. Codex loads every result and bytes outside the edited spans remain identical. |
