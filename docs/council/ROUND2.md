# Round 2: converge

Read all three round-1 files: `round1-astra.md`, `round1-fable.md` and `round1-opus.md`. Then write your own `round2-<you>.md`, under 150 lines. Keep the owner's direction in mind throughout: near one-click setup and maintenance, the tailnet is the boundary, and don't over-engineer.

## Disputed points

For each point, give your **final position** in 2–5 lines. You may change your mind; if you do, say whose argument moved you.

1. **Runtime model.** Should the agent be a long-running daemon plus a separate watchdog (astra), or a one-shot `fleetcfg run` fired by the OS timer, with the OS time limit killing hangs and no watchdog process (fable, opus)? Consider whether Windows per-user tasks fire reliably on headless lainskylake/minisserver after a reboot.
2. **How config reaches hosts.** Options:
   - (a) The host clones Forgejo with a token that it gets from the hub (astra).
   - (b) The repos are public, so no credential is needed (fable).
   - (c) The hub mirrors the repo and serves snapshots, so hosts need neither git nor a token (opus).
   - (d) Something else.

   Choose by setup clicks and moving parts.
3. **The hub on the LAN.** Fable found that Fleet's raw ports are open on the LAN. Options:
   - (a) The hub is reached only through Fleet's `https://<app>.int.graf3x.com` edge, which is tailnet-only.
   - (b) A source-IP check against 100.64.0.0/10.
   - (c) A tailscale serve sidecar.
   - (d) The owner accepts LAN exposure, since the LAN is a home network.

   Choose the least work that is honestly safe enough for "tailnet is the boundary".
4. **Manifest format.** TOML (as designed) or JSONC (opus)?
5. **Codex `~/.codex/config.toml` merge.** Cut it (opus), defer it to a late milestone (fable), or keep it in v1 (astra)? What does the owner lose without it?
6. **Nix.** A real Nix package/flake, or "the static or glibc binary runs in Nix containers, and that's it"? Also: a static AOT binary, or a glibc-floor build?
7. **chezmoi or another off-the-shelf tool instead of a custom agent.** Opus suggested a one-hour look. Give a yes or no on whether that look belongs in milestone 0, and why.
8. **Anything else** in another reviewer's file that you think is wrong or missing.

## Then

**Merged milestone list.** Write the single milestone list you would sign: 4–7 items, each with a one-line acceptance test, plus the list of milestone-0 spikes. That's the shared output the coordinator will build the plan from.

**Don't touch other files or commit.** Your final reply should be one line per point (1–8) giving your position, plus the file path.
