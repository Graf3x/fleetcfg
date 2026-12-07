# Containers

`fleetcfg exec -- <command> [args...]` is the container entrypoint. On every start it:

1. fetches the config repo (or uses the snapshot it already has, if the repo can't be reached);
2. validates the manifest and syncs with the hub;
3. applies the config into the container's own home (skills, files, merges, ensures);
4. releases its run lock and starts `<command>` with the secrets the hub granted in its environment.

On Linux the command replaces `fleetcfg` (`execvpe`), so it keeps PID 1, stdin/stdout/stderr and the container's stop signal. Its exit status is the container's exit status. The workload gets the default `SIGPIPE` disposition, as if the shell had started it.

## Pinned release asset (supported)

Install the Linux release asset into the workload image and verify it against the release's `SHA256SUMS`. Substitute the real version and the asset's digest at build time. Nothing else needs to be published.

```dockerfile
FROM debian:12-slim
RUN apt-get update && apt-get install -y --no-install-recommends libssl3 ca-certificates
ADD --chmod=0755 --checksum=sha256:<asset-sha256> https://github.com/Graf3x/fleetcfg/releases/download/v<version>/fleetcfg-linux-x64 /usr/local/bin/fleetcfg
ENTRYPOINT ["fleetcfg", "exec", "--"]
```

`ADD --checksum` needs a Dockerfile frontend that supports it (BuildKit, `# syntax=docker/dockerfile:1.6` or later). Take `<asset-sha256>` from the `fleetcfg-linux-x64` line of `SHA256SUMS` in the same release.

Base image requirements:

- glibc 2.36 or later (Debian 12 has 2.36);
- `libssl3` and CA certificates, for HTTPS to the config repo and the hub.

## DNS

Run the container with the host's resolver, which is Docker's default. `*.int.graf3x.com` is not in public DNS, so a container that sets its own `--dns` (or a compose `dns:` key) can't reach the config repo or the hub.

## What `exec` does not do

- **It never self-updates.** The container follows its image. If the manifest's `agent.version` differs from the binary in the image, `exec` prints a `pin mismatch` note and carries on. It never downloads a release or replaces the binary, even if the binary is writable. To move to a new version, rebuild the image with the new asset.
- **It doesn't reconcile while the workload runs.** A long-lived workload picks up later pushes when it is restarted.

## When something goes wrong

`exec` always starts the command once the apply attempt is over, whatever happened. Problems show up in `fleetcfg status` and on the hub, never as a container that won't start. For anything other than a clean apply, fleetcfg prints one warning line on stderr, for example `fleetcfg: exit 1: target errors; starting the command anyway`. That covers an unreachable repo with no cached snapshot, an invalid manifest, a schema newer than the binary (rebuild the image), and a failed target or ensure.

All of fleetcfg's own output goes to stderr, so the workload's stdout carries only the workload's output.

| Situation | Result |
|---|---|
| No `--` or no command | exit 2, usage message |
| SIGTERM or SIGINT before the command starts | preparation is cancelled, exit 143, command not started |
| Command not found | exit 127 |
| Command found but can't be executed | exit 126 |
| Otherwise | the command's own exit status |

Just before handoff, `exec` sends the hub one more status-only report with this start's results, so a one-shot container still shows up. It waits at most 5 seconds and ignores any failure.

If only the hub is down, the config is still applied, `exec` prints one warning without naming any secret, and starts the command without the secrets it asked for. Requested names inherited from the image or from `docker run -e` are removed first, so a stale value never reaches the workload. Other inherited variables are passed through unchanged. Secret values are never put in argv or in logs.

`FCFG_REPO` and `FCFG_HUB` override the config repo and the hub, for tests.

## Nix-built images

Wrap the same pinned release asset instead of building from source:

```nix
{ stdenv, lib, fetchurl, autoPatchelfHook, openssl, cacert }:
stdenv.mkDerivation rec {
  pname = "fleetcfg";
  version = "<version>";
  src = fetchurl {
    url = "https://github.com/Graf3x/fleetcfg/releases/download/v${version}/fleetcfg-linux-x64";
    sha256 = "<asset-sha256>";
  };
  dontUnpack = true;
  nativeBuildInputs = [ autoPatchelfHook ];
  buildInputs = [ stdenv.cc.cc.lib ];
  runtimeDependencies = [ (lib.getLib openssl) ];
  installPhase = "install -Dm755 $src $out/bin/fleetcfg";
}
```

In the image, include `cacert` and set `SSL_CERT_FILE=${cacert}/etc/ssl/certs/ca-bundle.crt`. Before relying on the image, run a smoke test of HTTPS to the config repo as the workload's UID.
