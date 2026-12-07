# Spikes S3 and S4 inside a Linux container (throwaway). Standard library only.
# Run with: python check.py          (set FCFG_STAY=1 to keep the container alive afterwards)
import json
import os
import platform
import subprocess
import time
import urllib.request

FORGE = "https://git.int.graf3x.com"
REPO = "grafex/agent-config"
BASE = "https://github.com/Graf3x/fleetcfg/releases/download/spike-m0"
state = {}


def get(url):
    with urllib.request.urlopen(url, timeout=30) as response:
        return response.read()


def step(name, fn):
    try:
        print("OK  ", name, fn(), flush=True)
        return 0
    except Exception as error:  # report everything; this is a probe
        print("FAIL", name, type(error).__name__, error, flush=True)
        return 1


def branch_api():
    state["sha"] = json.loads(get(f"{FORGE}/api/v1/repos/{REPO}/branches/main"))["commit"]["id"]
    return state["sha"]


def tarball():
    data = get(f"{FORGE}/{REPO}/archive/{state['sha']}.tar.gz")
    return f"{len(data)} bytes"


def probe():
    path = "/tmp/fcfg-probe"
    with open(path, "wb") as handle:
        handle.write(get(f"{BASE}/fcfg-probe-linux-x64"))
    os.chmod(path, 0o755)
    done = subprocess.run([path], capture_output=True, text=True, timeout=180)
    print(done.stdout + done.stderr, flush=True)
    if done.returncode != 0:
        raise RuntimeError(f"probe exit {done.returncode}")
    return "exit 0"


uname = platform.uname()
print("host", uname.system, uname.release, uname.machine, flush=True)
print("libc", " ".join(platform.libc_ver()), flush=True)
with open("/etc/resolv.conf") as handle:
    print("resolv.conf:", " | ".join(line.strip() for line in handle if line.strip()), flush=True)

failures = step("branch-api", branch_api) + step("tarball", tarball) + step("probe", probe)
print("CHECK", "pass" if failures == 0 else f"fail ({failures})", flush=True)

if os.environ.get("FCFG_STAY"):
    time.sleep(86400)
