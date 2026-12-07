# Install fleetcfg

Run once as the user whose coding tools should converge. Windows uses the current user's interactive scheduled task and auto-logon on headless workers. Linux x64 needs glibc 2.36 or newer, libssl3, CA certificates, curl, flock and a systemd user manager. Debian 12 provides these with `libssl3 ca-certificates curl util-linux systemd`. The installer reports the linger command if the user lacks permission to enable it.

```powershell
irm https://github.com/Graf3x/fleetcfg/releases/latest/download/install.ps1 | iex
```

```sh
curl -fsSL https://github.com/Graf3x/fleetcfg/releases/latest/download/install.sh | sh
```

The scripts verify the exact release asset against SHA256SUMS, register one job, and run the first sync in the foreground. Re-running the command updates the installation or repairs a missing executable from the previous copy. Use the same command via a T3 linked task on remote Windows workers.

The agent fetches the public config snapshot from the internal Forgejo using the host resolver. Every five minutes it checks main and repairs local drift. If the repository is unreachable, a host with a last-good snapshot continues applying it and reports stale. A cold host reports a fetch error and retries on the next tick. Read the outcome with `~/.fleetcfg/bin/fleetcfg status`; to remove the scheduled job use `~/.fleetcfg/bin/fleetcfg uninstall`. Config, state and backups remain available.

For local testing, `FCFG_REPO` overrides the repository, and the bootstrap scripts accept `FCFG_RELEASE_BASE` (HTTPS or an absolute fixture directory) and `FCFG_HOME` (installation home). Keep GitHub push protection enabled for Graf3x/fleetcfg. The internal Forgejo is the source of config and M1 scans its managed fragments.

Once the owner creates grafex/agent-config and a production release exists, verify anonymous branch/archive access from each host and a container using the host resolver. Run the one-liner twice in clean profiles, confirm one job, push a skill and check both destinations and status on the next tick. Verify the Windows task runs without a visible window after worker auto-logon and the Linux timer runs with linger. Record tick start and apply completion separately.
