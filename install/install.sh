#!/bin/sh
set -eu
umask 077
base=${FCFG_RELEASE_BASE:-https://github.com/Graf3x/fleetcfg/releases/latest/download}
state=${FCFG_HOME:-"$HOME"}/.fleetcfg
bin=$state/bin
asset=fleetcfg-linux-x64
exe=$bin/fleetcfg
prev=$bin/fleetcfg.prev
mkdir -p "$bin"
work=$(mktemp -d "$bin/.install-XXXXXXXX")
trap 'rm -f "$work/$asset" "$work/SHA256SUMS" "$work/prev"; rmdir "$work"' EXIT
(
    flock -w 30 9 || { echo 'fleetcfg is busy' >&2; exit 1; }
    if [ ! -f "$exe" ] && [ -f "$prev" ]; then
        cp "$prev" "$work/$asset"
    else
        for name in SHA256SUMS "$asset"; do
            case "$base" in
                /*) cp "$base/$name" "$work/$name" ;;
                https://*) curl -fsSL --max-time 60 "${base%/}/$name" -o "$work/$name" ;;
                *) echo 'FCFG_RELEASE_BASE must be an absolute directory or HTTPS URL' >&2; exit 1 ;;
            esac
        done
        digest=$(awk -v n="$asset" 'NF==2 && ($2==n || $2=="*"n) {count++; digest=$1} END {if(count!=1) exit 1; print digest}' "$work/SHA256SUMS")
        (cd "$work" && printf '%s  %s\n' "$digest" "$asset" | sha256sum -c -)
        if [ -f "$exe" ]; then
            cp -p "$exe" "$work/prev"
            mv -f "$work/prev" "$prev"
        fi
    fi
    chmod 0755 "$work/$asset"
    mv -f "$work/$asset" "$exe"
) 9>>"$state/run.lock"
"$exe" install
"$exe" run
