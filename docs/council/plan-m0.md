# Implementation plan · M0 (scaffolding and spikes S1–S5)

Contract: `docs/plans/2026-12-06-fleetcfg-design.md` (v2). This file covers milestone M0 only: a buildable solution with CI, then the five spikes as a runbook. The spikes exist to settle five open questions before M1–M5 code depends on the answers. Results go to `docs/spikes.md`.

All paths are relative to `S:\source\fleetcfg\`. Run commands in **PowerShell 7 at that root** unless a step says otherwise. Each numbered task ends in one commit. Commit subjects are conventional and carry no attribution lines.

## How to read this plan

- **Tasks 1–4** scaffold the repo. Task 1 is test-first. The others create configuration, so their check is a command with a stated expected result.
- **Tasks 5–7** add the throwaway spike programs and publish them as a GitHub prerelease named `spike-m0`. Every host then fetches them anonymously, which is itself part of spike S3.
- **Tasks 8–12** run the spikes. Each gives where it runs, the exact commands, what to record and the pass criteria.
- **Task 13** turns the results into decisions, updates the design, and removes the throwaway code.

Spike code is throwaway, so it has no unit tests. Its check is that it builds with warnings as errors and prints the expected output. Every program and script below was compiled or parsed, and its safe paths were run, on navistudio on 2026-12-06 (see "What was already checked").

### Hosts

| Host | OS | How you reach it | Used by |
|---|---|---|---|
| navistudio | Windows 11, build 26200 | You are on it. T3 runs inside the desktop app. | all spikes |
| lainskylake | Windows | T3 `delegate_task` with `target.environmentId` | S2, S3, S4, S5 |
| minisserver | Windows | T3 `delegate_task` with `target.environmentId` | S2, S3, S4, S5 |
| fleet-mini (Fleet name `mini`) | Linux | No shell. Only as a Fleet app container. | S1, S3, S4 |
| grafexnas (Fleet name `nas`) | Linux | No shell. Only as a Fleet app container. | S3, S4 |

To delegate to a remote Windows host: call `t3_environment_links` for its `environmentId`, then `delegate_task` with `target.environmentId` set, `target.projectId` set to that host's project (LainSkylake "No project", MinisServer `C:\`), `mode: "async"`, and the brief text given in the task as `task`. Use the Fleet tools named `mcp__fleet__*` (Claude Code on the tailnet); the claude.ai Fleet connector refuses bundles that declare `keys:`.

### Addresses

This repo is public, so no private IPv4 address may appear under `docs/` (ruling F8). CI enforces it (Task 2). This plan and `docs/spikes.md` therefore use placeholders, and the commands work the real values out when they run.

| Placeholder | Meaning | How to get the value |
|---|---|---|
| `<nas-tailnet-ip>` | The NAS on the tailnet. `*.int.graf3x.com` resolves to it. | `Resolve-DnsName git.int.graf3x.com` |
| `<nas-lan-ip>` | The NAS on its LAN, `<lan-a>/24`. | `tailscale ping --c 1 grafexnas`, the address after `via` |
| `<mini-tailnet-ip>` | fleet-mini on the tailnet. | `tailscale ip -4 fleet-mini` |
| `<mini-lan-ip>` | fleet-mini on its LAN, `<lan-b>/24`. | `tailscale ping --c 1 fleet-mini`, the address after `via` |
| `<docker-gateway>` | A Docker bridge address seen from inside a container. | Whatever a spike reports |

When a spike result is an address, write the placeholder into `docs/spikes.md` and the literal value into `local/addresses.md`. The `local/` folder is in `.gitignore` and never leaves the machine. M4 reads `FCFG_EDGE_ADDR` from that file.

### Owner actions (collect these before starting)

Nothing below can be done by an agent. Ask once, up front. The work in M0 is about three and a half hours, but these waits spread it out: plan for M0 to take a day (ruling F7).

| # | Needed in | Action |
|---|---|---|
| O1 | Task 3 | Look over the address scrub and confirm the first public push (Task 3 step 3), and create `grafex/agent-config` on Forgejo as a public repository. |
| O2 | Task 11 | Approve the canary key request for `fcfg-echo`, then later set a new value for it once. |
| O3 | Task 10 | Reboot lainskylake and minisserver once each (or approve the agent doing it). |
| O4 | Task 12 | In T3 on navistudio: add one MCP server through the settings screen and later delete it there, open a few new threads, and quit and reopen T3 three times. |

### What was already checked (2026-12-06, from navistudio)

These are recorded so you don't repeat them. Task 4 copies them into `docs/spikes.md`.

- **Edge.** `*.int.graf3x.com` resolves to the NAS's tailnet address, `<nas-tailnet-ip>`. Caddy answers there on 443 only: port 80 is closed, and the NAS's LAN address `<nas-lan-ip>:443` refuses the same name. The names are **not in public DNS** (NXDOMAIN from 1.1.1.1 and 8.8.8.8).
- **Raw Fleet ports.** Closed over the tailnet (mini:20100, mini:20440, nas:20002). Open on the LAN (`<nas-lan-ip>:20002` connected).
- **fleet-mini's direct address** is `<mini-lan-ip>` (`tailscale ping fleet-mini`), on `<lan-b>/24`. The NAS is on a different subnet, `<lan-a>/24`.
- **Forgejo** 15.0.11 answers anonymous API calls. The user `grafex` exists. It has no public repos, and neither `grafex/agent-config` nor GitHub `Graf3x/fleetcfg` exists yet.
- **A plain Docker Desktop container on navistudio reaches `git.int.graf3x.com`** (DNS, route and TLS all worked; the API answered 404 only because the repo doesn't exist).
- **AOT on Windows** builds and runs (SDK 10.0.115). The linker step failed until `C:\Program Files (x86)\Microsoft Visual Studio\Installer` (where `vswhere.exe` lives) was on `PATH`. `<ApplicationManifest>` is embedded in the native exe.
- **AOT on Linux** builds in `debian:12` (SDK 10.0.404, glibc 2.36). The binary links only libc and libm. HTTPS, gzip, tar and source-generated JSON with comments all work once `libssl3` and `ca-certificates` are present.
- **Without libssl3** (bare `debian:12-slim`) the process **aborts** at its first HTTPS call with `No usable version of libssl was found`. This is not a catchable exception.
- **Forge tarballs start with a `pax_global_header` entry** that `TarReader` surfaces as an entry of type `GlobalExtendedAttributes` (seen on a GitHub archive; Task 9 confirms Forgejo).
- **Rename-swap on navistudio:** overwriting a running exe is refused; renaming it works; the new file at the old name runs; the old process finishes normally; deleting the renamed old file while it still runs is refused.
- **The S2 script's full `main` phase ran on navistudio** on 2026-12-06, started with `-Detach`. All three tasks registered without elevation and each ran three times in 200 s. The control had a console (`attached=1`) and both candidates had none (`attached=0`), so the manifest and the WinExe build are both windowless on build 26200. In the hang test one run hung per variant, the 2-minute limit ended it, and the next normal run started 2 min 55 s after the hung one began. **The hung run's child process was still alive after the limit:** on this host Task Scheduler ends the task's own process, not its process tree (see "Design issues"). Nobody was watching the screen, so Task 10 step 1 still needs its observer.
- **The repo's existing history holds one LAN address** (a council file in commit `c93e68a`). Task 3 step 2 deals with it.
- **A shell that T3 starts inherits T3's environment** (an agent session on navistudio sees the `T3CODE_*` variables). Task 12 uses this to read what T3's own process can see.
- **xUnit v3 on the .NET 10 SDK** needs the Microsoft.Testing.Platform opt-in in `global.json`. With it, `dotnet test` and `dotnet test --project <dir> --filter "FullyQualifiedName~X"` work. `dotnet test <dir>` (positional path) fails.
- **Plugin list commands** (`claude plugin list --json`, `claude plugin marketplace list`, `codex plugin marketplace list`) exit 0 with standard input closed. Not yet run from a scheduled task.
- **T3 on navistudio:** `t3 status --json` reports `service.installed: false`. `settings.json` has no `mcpServers` key and `~/.t3/service.env` doesn't exist. T3's bundled Codex is `~/.t3/tools/codex/0.174.0/bin/codex.exe`. The desktop app's root process is `T3 Code (Beta).exe` under `%LOCALAPPDATA%\Programs\t3-code-desktop\`. On 2026-12-06 it was running with `--updated` on its command line, so the app relaunches itself after an update.

---

## Task 1 · Solution skeleton with a first test

**Files**
- Create: `.gitignore`, `.gitattributes`, `global.json`, `Directory.Build.props`, `fleetcfg.slnx`
- Create: `src/Fleetcfg/Fleetcfg.csproj`, `src/Fleetcfg/Program.cs`, `src/Fleetcfg/BuildInfo.cs`
- Create: `tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj`
- Test: `tests/Fleetcfg.Tests/BuildInfoTests.cs`

**Step 1. Write the repo-level files.**

`.gitignore`:

```
bin/
obj/
out/
dist/
dl/
local/
.vs/
*.user
TestResults/
__pycache__/
```

`.gitattributes` (keeps shell and Python scripts LF on a Windows checkout; a CRLF `install.sh` does not run):

```
* text=auto
*.sh text eol=lf
*.py text eol=lf
```

`global.json` (the `test` entry is required: without it `dotnet test` fails on the .NET 10 SDK with "Testing with VSTest target is no longer supported"):

```json
{
  "sdk": { "version": "10.0.100", "rollForward": "latestFeature" },
  "test": { "runner": "Microsoft.Testing.Platform" }
}
```

`Directory.Build.props` (applies to every project in the repo, including the spike programs):

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <InvariantGlobalization>true</InvariantGlobalization>
    <Version>0.0.0-dev</Version>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
  </PropertyGroup>
</Project>
```

**Step 2. Create the agent project with a stub entry point.**

`src/Fleetcfg/Fleetcfg.csproj`. The two AOT switches do nothing yet; they are here so that M1's first JSON code is checked from its first line:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <AssemblyName>fleetcfg</AssemblyName>
    <RootNamespace>Fleetcfg</RootNamespace>
    <PublishAot>true</PublishAot>
    <IsAotCompatible>true</IsAotCompatible>
    <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
  </PropertyGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="Fleetcfg.Tests" />
  </ItemGroup>
</Project>
```

`src/Fleetcfg/Program.cs` (stub; step 5 replaces it):

```csharp
Console.Error.WriteLine("usage: fleetcfg --version");
return 2;
```

**Step 3. Create the test project and the solution.**

`tests/Fleetcfg.Tests/Fleetcfg.Tests.csproj`. An xUnit v3 test project is an executable, hence `OutputType`. `xunit.v3` is the only test package this runner needs. The `Using` item makes `Xunit` a global using, so test files carry no `using Xunit;` line:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <RootNamespace>Fleetcfg.Tests</RootNamespace>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <!-- Same switch as the AOT binary: a reflection-based JSON call fails in tests too. -->
    <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\Fleetcfg\Fleetcfg.csproj" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="xunit.v3" Version="4.0.4" />
    <Using Include="Xunit" />
  </ItemGroup>
</Project>
```

Then run:

```powershell
dotnet new sln -n fleetcfg --format slnx
dotnet sln add src/Fleetcfg tests/Fleetcfg.Tests
```

Expected: `fleetcfg.slnx` exists and lists both projects. The name is lower-case on purpose: `plan-m1.md` Task 0 checks for `fleetcfg.slnx`, and the Linux CI runner is case-sensitive.

**Step 4. Write the failing test.**

`tests/Fleetcfg.Tests/BuildInfoTests.cs`:

```csharp
namespace Fleetcfg.Tests;

public class BuildInfoTests
{
    [Fact]
    public void Version_is_a_semver_string()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", BuildInfo.Version);
    }
}
```

Run:

```powershell
dotnet test
```

Expected failure: the build stops with `error CS0103: The name 'BuildInfo' does not exist in the current context`.

**Step 5. Write the minimal implementation.**

`src/Fleetcfg/BuildInfo.cs`:

```csharp
using System.Reflection;

namespace Fleetcfg;

public static class BuildInfo
{
    public static string Version { get; } =
        typeof(BuildInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0-unknown";
}
```

`src/Fleetcfg/Program.cs` (replace the stub):

```csharp
using Fleetcfg;

if (args is ["--version"])
{
    Console.WriteLine(BuildInfo.Version);
    return 0;
}

Console.Error.WriteLine("usage: fleetcfg --version");
return 2;
```

Run:

```powershell
dotnet test
```

Expected: `Test run summary: Passed!` with `total: 1`, `succeeded: 1`.

**Step 6. Check that the native build works locally.**

```powershell
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
dotnet publish src/Fleetcfg -c Release -r win-x64 -o out/fleetcfg
./out/fleetcfg/fleetcfg.exe --version
```

Expected: no warnings, and the last command prints `0.0.0-dev`. If the publish fails with `'vswhere.exe' is not recognized`, the first line was skipped. If it fails because the C++ build tools are missing, skip this step: CI (Task 2) is the reference build.

**Step 7. Commit.**

```powershell
git add .gitignore .gitattributes global.json Directory.Build.props fleetcfg.slnx src tests
git commit -m "chore: scaffold solution, build settings and first test"
```

## Task 2 · CI: tests on both systems, the address check, both AOT binaries

**Files**
- Create: `eng/check-docs-addresses.ps1`
- Create: `.github/workflows/ci.yml`

**Step 1. Write the address check (ruling F8).** One script, three uses: CI runs it with no switch, Task 3 runs it with `-Fix`, and Task 3 runs it with `-History`. It prints where a hit is and what kind it is, never the address, because the CI log of a public repo is public too.

`eng/check-docs-addresses.ps1`:

```powershell
# Ruling F8: no private IPv4 address may appear under docs/ in the public repo.
#   (no switch)  list every hit as file:line and exit 1 if there is one
#   -Fix         replace each hit with a placeholder, then list what is left
#   -History     scan every commit instead of the working tree (needs git)
# Hits are printed without the address, because CI logs of a public repo are public too.
param(
    [string]$Path = (Join-Path (Split-Path $PSScriptRoot) 'docs'),
    [switch]$Fix,
    [switch]$History
)
$ErrorActionPreference = 'Stop'
$o = '[0-9]{1,3}'
$classes = [ordered]@{
    'lan-a'   = "192\.168\.$o\.$o"
    'lan-b'   = "10\.$o\.$o\.$o"
    'lan-c'   = "172\.(?:1[6-9]|2[0-9]|3[01])\.$o\.$o"
    'tailnet' = "100\.(?:6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\.$o\.$o"
}
# Tailscale's resolver address and the tailnet range itself are the same for everyone.
$allowed = @('100.100.100.100', '100.64.0.0')
$any = '(?<![0-9.])(?:' + (($classes.Keys | ForEach-Object { "(?<$($_ -replace '-', '')>$($classes[$_]))" }) -join '|') + ')(?<cidr>/[0-9]{1,2})?(?![0-9]|\.[0-9])'
$regex = New-Object Text.RegularExpressions.Regex $any

function Get-Class($match) {
    foreach ($name in $classes.Keys) { if ($match.Groups[($name -replace '-', '')].Success) { return $name } }
}

function Get-Placeholder($match) {
    $class = Get-Class $match
    if ($class -eq 'tailnet') { return '<tailnet-ip>' }
    if ($match.Groups['cidr'].Success) { return "<$class>$($match.Groups['cidr'].Value)" }
    "<$class-ip>"
}

function Test-Hit($match) { $allowed -notcontains ($match.Value -replace '/[0-9]+$', '') }

$hits = @()
if ($History) {
    $commit = ''
    $lineNo = 0
    foreach ($line in (& git log -p --all --no-color)) {
        if ($line -match '^commit ([0-9a-f]{12})') { $commit = $Matches[1]; continue }
        if ($line -notmatch '^\+') { continue }
        foreach ($m in $regex.Matches($line)) { if (Test-Hit $m) { $hits += "commit ${commit}: $(Get-Placeholder $m)" } }
    }
    $hits = @($hits | Sort-Object -Unique)
} else {
    $utf8 = New-Object Text.UTF8Encoding $false
    foreach ($file in (Get-ChildItem $Path -Recurse -File)) {
        $text = [IO.File]::ReadAllText($file.FullName)
        if ($Fix) {
            $new = $regex.Replace($text, { param($m) if (Test-Hit $m) { Get-Placeholder $m } else { $m.Value } })
            if ($new -ne $text) { [IO.File]::WriteAllText($file.FullName, $new, $utf8); $text = $new; Write-Host "fixed  $($file.FullName)" }
        }
        $n = 0
        foreach ($line in ($text -split "`n")) {
            $n++
            foreach ($m in $regex.Matches($line)) { if (Test-Hit $m) { $hits += "$($file.FullName):${n}: $(Get-Placeholder $m)" } }
        }
    }
}
$hits | ForEach-Object { Write-Host $_ }
if ($hits.Count -gt 0) { Write-Host "FAIL: $($hits.Count) private address(es) found"; exit 1 }
Write-Host 'OK: no private addresses found'
```

**Step 2. See it fail, then pass.** The sample address is put together from two pieces so that this plan does not contain one.

```powershell
$t = Join-Path $env:TEMP 'addr-check\docs'
New-Item -ItemType Directory -Force $t | Out-Null
Set-Content (Join-Path $t 'sample.md') ("the NAS is at " + '192.168' + '.1.5' + ", SDK 10.0.115, resolver 100.100.100.100")
pwsh -NoProfile -File eng/check-docs-addresses.ps1 -Path $t
pwsh -NoProfile -File eng/check-docs-addresses.ps1 -Path $t -Fix
Get-Content (Join-Path $t 'sample.md')
```

Expected: the first run prints `…sample.md:1: <lan-a-ip>` and `FAIL: 1 private address(es) found`. The second prints `fixed …` and `OK: no private addresses found`. The file then reads `the NAS is at <lan-a-ip>, SDK 10.0.115, resolver 100.100.100.100`: the version number and Tailscale's fixed resolver address are left alone.

**Step 3. Write the workflow.** It has four jobs:
- `test` runs the unit tests on `ubuntu-latest` and on `windows-latest` (ruling R4). M2–M4 have Windows-only code paths, and three of the five hosts are Windows.
- `docs-addresses` runs the check from step 1.
- `aot-win-x64` builds the native binary on a Windows runner.
- `aot-linux-x64` builds it inside `debian:12`, which fixes the glibc floor at 2.36 (design decision 8).

Each AOT job runs the binary it built.

`.github/workflows/ci.yml`:

```yaml
name: ci

on:
  push:
    branches: [main]
  pull_request:
  workflow_dispatch:

permissions:
  contents: read

env:
  DOTNET_NOLOGO: "1"
  DOTNET_CLI_TELEMETRY_OPTOUT: "1"

jobs:
  test:
    strategy:
      fail-fast: false
      matrix:
        os: [ubuntu-latest, windows-latest]
    runs-on: ${{ matrix.os }}
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
      - run: dotnet test -c Release

  docs-addresses:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - name: Fail on private IPv4 addresses under docs/
        shell: pwsh
        run: ./eng/check-docs-addresses.ps1

  aot-win-x64:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
      - name: Put vswhere on PATH (the AOT linker step needs it)
        shell: pwsh
        run: Add-Content $env:GITHUB_PATH "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
      - run: dotnet publish src/Fleetcfg -c Release -r win-x64 -o out
      - name: Smoke test the native binary
        shell: pwsh
        run: |
          $v = ./out/fleetcfg.exe --version
          if ($LASTEXITCODE -ne 0 -or -not $v) { throw "fleetcfg --version failed" }
          Write-Host "version: $v"
          Copy-Item out/fleetcfg.exe fleetcfg-win-x64.exe
      - uses: actions/upload-artifact@v4
        with:
          name: fleetcfg-win-x64
          path: fleetcfg-win-x64.exe
          if-no-files-found: error

  aot-linux-x64:
    runs-on: ubuntu-24.04
    container: debian:12
    steps:
      - name: Install build dependencies
        run: |
          apt-get update
          apt-get install -y --no-install-recommends ca-certificates curl git clang zlib1g-dev libicu72 libssl3
      - uses: actions/checkout@v4
      - name: Install the .NET SDK
        run: |
          curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
          bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet
          echo "/usr/share/dotnet" >> "$GITHUB_PATH"
      - run: dotnet publish src/Fleetcfg -c Release -r linux-x64 -o out
      - name: Smoke test the native binary
        run: |
          ./out/fleetcfg --version
          ldd --version | head -1
          ldd out/fleetcfg
          cp out/fleetcfg fleetcfg-linux-x64
      - uses: actions/upload-artifact@v4
        with:
          name: fleetcfg-linux-x64
          path: fleetcfg-linux-x64
          if-no-files-found: error
```

**Step 4. Commit.** The workflow first runs after the push in Task 3, and that run is its check.

```powershell
git add eng/check-docs-addresses.ps1 .github/workflows/ci.yml
git commit -m "ci: test on both systems, check docs for addresses, build AOT binaries"
```

## Task 3 · Scrub addresses, then publish both repos (first half of S3)

**Files**
- Modify: every file under `docs/` that holds a private address
- Creates GitHub `Graf3x/fleetcfg` and Forgejo `grafex/agent-config`, and seeds the latter.

The owner's decision (ruling F8): addresses and LAN ranges are replaced with placeholders before the first push. Hostnames and `*.int.graf3x.com` names stay.

**Step 1. Scrub the working tree.**

```powershell
pwsh -NoProfile -File eng/check-docs-addresses.ps1
pwsh -NoProfile -File eng/check-docs-addresses.ps1 -Fix
git diff --stat docs
git diff docs | Select-String '^[+-][^+-]' | Select-Object -First 40
```

Expected: the first run fails and lists the hits (on 2026-12-06 they were in four council files). The `-Fix` run ends with `OK: no private addresses found`. The script only knows the kind of address, so it writes `<lan-a-ip>`, `<lan-b-ip>`, `<lan-a>/24` or `<tailnet-ip>`. Read the diff. Where a sentence no longer says which machine it means, change the placeholder by hand to a named one from the Addresses table (`<nas-lan-ip>`, `<mini-lan-ip>`, …). Then commit:

```powershell
git add docs
git commit -m "docs: replace internal addresses with placeholders"
```

**Step 2. Check the history, and restart it if it holds an address.** A push sends every commit, not just the latest files.

```powershell
pwsh -NoProfile -File eng/check-docs-addresses.ps1 -History
```

On 2026-12-06 this failed: commit `c93e68a` added a council file with a LAN address. If it fails for you, replace the history with one commit. The old history is kept in a bundle inside the ignored `local/` folder.

```powershell
New-Item -ItemType Directory -Force local | Out-Null
git bundle create local/pre-public-history.bundle --all
git checkout --orphan public-main
git add -A
git commit -m "chore: start public history"
git branch -D main
git branch -m main
git branch --list
git tag --list
pwsh -NoProfile -File eng/check-docs-addresses.ps1 -History
```

Expected: `git branch --list` shows only `main`, `git tag --list` shows nothing, and the last command prints `OK: no private addresses found`. If another branch or a tag is listed, delete it (`git branch -D <name>`, `git tag -d <name>`) and run the check again. The commits from Tasks 1 and 2 are folded into this one commit; that is expected.

**Step 3. Owner check (O1).** Show the owner the scrub diff from step 1, or the files themselves if the history was restarted. Tell them what still becomes public: everything under `docs/`, which names internal hosts (`git.int.graf3x.com`, `fleetcfg-hub.int.graf3x.com`, the machine names) but no addresses. Push only after the owner says yes. If they would rather keep `docs/council/` private, add `docs/council/` to `.gitignore` first.

**Step 4. Create the GitHub repo and push.**

```powershell
gh repo create Graf3x/fleetcfg --public --source . --remote origin --push --description "Keeps coding-agent config in step across hosts"
Start-Sleep -Seconds 15
gh run watch (gh run list --workflow ci.yml --limit 1 --json databaseId -q '.[0].databaseId') --exit-status
```

Expected: the run ends with all five jobs green: `test (ubuntu-latest)`, `test (windows-latest)`, `docs-addresses`, `aot-win-x64` and `aot-linux-x64`. In each AOT job's log, the smoke-test step prints `0.0.0-dev`. If a job fails, fix it now: the spikes build through the same steps.

**Step 5. Owner creates the config repo (O1).** In a browser on the tailnet: `https://git.int.graf3x.com/repo/create`. Owner `grafex`, name `agent-config`, **visibility public** (leave "Make repository private" unticked), default branch `main`, no template. Do not tick "Initialize repository"; step 6 pushes the first commit.

**Step 6. Seed it.** The probe in Task 6 reads this manifest, comments and trailing comma included.

```powershell
$seed = Join-Path $env:TEMP 'agent-config-seed'
Remove-Item $seed -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $seed | Out-Null
Set-Content (Join-Path $seed 'README.md') "# agent-config`n`nConfig repo for fleetcfg. Public on the tailnet. Never put a secret here."
Set-Content (Join-Path $seed 'fleetcfg.jsonc') @'
{
  // Seed manifest for the M0 spikes. M1 replaces it.
  "agent": { "version": "0.0.0", "schema": 1 },
  "hub": "https://fleetcfg-hub.int.graf3x.com",
}
'@
git -C $seed init -b main
git -C $seed add .
git -C $seed commit -m "chore: seed manifest for bootstrap checks"
git -C $seed remote add origin https://git.int.graf3x.com/grafex/agent-config.git
git -C $seed push -u origin main
```

The push asks for the owner's Forgejo sign-in the first time. That is the owner's to enter; don't ask for it in chat.

**Step 7. Check anonymous access from navistudio.**

```powershell
curl.exe -s https://git.int.graf3x.com/api/v1/repos/grafex/agent-config/branches/main | Select-String '"id"' | Select-Object -First 1
```

Expected: one line containing a 40-character commit id. A 404 means the repo is private or misnamed; fix that before going on.

## Task 4 · Start the spike log

**Files**
- Create: `docs/spikes.md`

**Step 1. Create the log** with the pre-recorded facts and one empty table per spike. Fill the tables as Tasks 8–12 run. Addresses go in as placeholders; the literal values go into `local/addresses.md`, which step 2 starts.

`docs/spikes.md`:

````markdown
# M0 spike results

Five spikes run before any fleetcfg code depends on their answers. The runbook is `docs/council/plan-m0.md`. Fill each table as its task runs. "n/a" is a valid entry; an empty cell means the check has not run.

This file is public. Write every private address as a placeholder (`<nas-lan-ip>`, `<mini-lan-ip>`, `<nas-tailnet-ip>`, `<mini-tailnet-ip>`, `<docker-gateway>`, `<edge-addr>`), and put the literal value in `local/addresses.md`, which git ignores. CI fails on a private IPv4 address anywhere under `docs/`.

## Decisions

Filled in last (plan-m0 Task 13). One sentence per row, stated as a fact.

| Decision | From | Result |
|---|---|---|
| `FCFG_EDGE_ADDR` | S1 |  |
| What delivers a rotated key to a running app | S1 |  |
| Windowless approach on Windows | S2 |  |
| Does the task time limit kill child processes | S2 |  |
| Rename-swap of a running exe | S2 |  |
| Workers start the task by themselves after a reboot | S2 |  |
| Containers reach the internal names unaided | S3 |  |
| `linux-arm64` build needed now | S4 |  |
| `mcpServers` change needs a T3 restart | S5 |  |
| `service.env` change needs a T3 restart | S5 |  |
| Process whose start time means "T3 has restarted" (ruling O5) | S5 |  |
| Desktop T3 resolves `${NAME}` from `service.env` (ruling F5) | S5 |  |
| Desktop T3 resolves `${NAME}` from the user environment after a relaunch (F5 fallback) | S5 |  |
| An updater relaunch of desktop T3 keeps the old environment (ruling R5) | S5 |  |
| Plugin commands are safe to run from a task | S5 |  |

## Design changes

One line per sentence of the design that a result changed, with the spike that changed it. "None" if none.

## Measured before the spikes (navistudio, 2026-12-06)

- `*.int.graf3x.com` resolves to `<nas-tailnet-ip>`, the NAS's tailnet address. Caddy answers there on 443 only. Port 80 is closed. The NAS's LAN address `<nas-lan-ip>:443` refuses the same name.
- The internal names are not in public DNS (NXDOMAIN from 1.1.1.1 and 8.8.8.8).
- Raw Fleet ports are closed over the tailnet (mini:20100, mini:20440, nas:20002) and open on the LAN (`<nas-lan-ip>:20002`).
- fleet-mini's direct address is `<mini-lan-ip>`, on `<lan-b>/24`; its tailnet address is `<mini-tailnet-ip>`. The NAS is on `<lan-a>/24`.
- Forgejo is 15.0.11 and answers anonymous API calls. `grafex` is a user, not an organisation.
- A plain Docker Desktop container on navistudio resolves and reaches `git.int.graf3x.com` over HTTPS.
- Windows AOT: builds with SDK 10.0.115 once `vswhere.exe` is on `PATH`. `<ApplicationManifest>` is embedded in the native exe.
- Linux AOT: builds in `debian:12` with SDK 10.0.404 and glibc 2.36. The agent skeleton is 1.8 MB and links only libc and libm. The probe is 6.6 MB.
- Bare `debian:12-slim` has no libssl3: the process aborts at its first HTTPS call with "No usable version of libssl was found". No exception reaches the program.
- A GitHub archive starts with a `pax_global_header` entry, which `TarReader` reports with type `GlobalExtendedAttributes`.
- S2's `main` phase on navistudio (build 26200): three tasks registered without elevation; the control had a console and both windowless candidates had none; the 2-minute limit ended a hung run and the next run started by itself. The hung run's child process outlived the limit: Task Scheduler ended the process, not its tree. No one was watching the screen.
- Rename-swap on navistudio: overwrite of a running exe refused; rename allowed; the new file at the old name ran; the old process finished; deleting the renamed old file while it ran was refused.
- xUnit v3 on the .NET 10 SDK needs `"test": { "runner": "Microsoft.Testing.Platform" }` in `global.json`.
- `claude plugin list --json`, `claude plugin marketplace list` and `codex plugin marketplace list` exit 0 with standard input closed (run directly, not from a task).
- T3 on navistudio runs inside the desktop app: `t3 status --json` reports `service.installed: false`, `settings.json` has no `mcpServers` key, and `~/.t3/service.env` does not exist.

## S1 · Edge fence and key rotation

Echo app `fcfg-echo` on Fleet host `mini`, port 20900.

| Request | From | `remote_addr` | Forwarding headers seen |
|---|---|---|---|
| A: `https://fcfg-echo.int.graf3x.com/` (run 1) | navistudio | | |
| A (run 2) | navistudio | | |
| A (run 3) | navistudio | | |
| A | lainskylake | | |
| A, after `restart_app` | navistudio | | |
| B: `http://<mini LAN address>:20900/` | | | |
| B with a forged `X-Forwarded-For` | | | |
| C: `http://<mini-tailnet-ip>:20900/` | navistudio | (expect no connection) | |

Fence result (works with E = …, or off because …):

| Rotation step | `sha256_8` | `container_started` |
|---|---|---|
| 1. Before | | |
| 2. Owner set a new value, no other action | | |
| 3. After `restart_app` | | |
| 4. After `deploy_app` (only if step 3 did not change it) | | |

A new value for a Fleet key reaches a running app after:

Bundle changes Fleet required, if any:

## S2 · Scheduled task instead of a daemon

| Check | navistudio | lainskylake | minisserver |
|---|---|---|---|
| `windows` | | | |
| `manifestPolicySupported` | | | |
| `elevated` | | | |
| `autoAdminLogon` | | | |
| `register` (three exit codes) | | | |
| `runs.console` count / attached | | | |
| `runs.detached` count / attached | | | |
| `runs.winexe` count / attached | | | |
| Windows seen on screen | | not watched | not watched |
| `hang.detached` `hangStarted` / `nextTickAt` | | | |
| `hang.detached` parent before / after, child after | | | |
| `hang.winexe` `hangStarted` / `nextTickAt` | | | |
| `hang.winexe` parent before / after, child after | | | |
| `lastResultAfterKill` | | | |
| `nextTickRanAfterKill` | | | |
| `rename.overwriteRunningExe` | | | |
| `rename.renameWhileRunning` | | | |
| `rename.deletePrevWhileRunning` | | | |
| `rename.newBinaryRanAfterSwap` / `oldProcessFinished` | | | |
| `firstRunAfterBoot` (seconds, per variant) | not rebooted | | |

## S3 · Bootstrap with no credentials

| Place | Branch API | Tarball | Release asset | Checksum | Notes (`gitOnPath`, `resolv.conf`) |
|---|---|---|---|---|---|
| navistudio | | | | | |
| lainskylake | | | | | |
| minisserver | | | | | |
| Container on navistudio (Docker Desktop) | | | | n/a | |
| Container on fleet-mini (`fcfg-probe-mini`) | | | | n/a | |
| Container on grafexnas (`fcfg-probe-nas`) | | | | n/a | |

Bundle changes Fleet required, if any:

## S4 · AOT baseline

| Place | Probe result | OS / kernel | Architecture | glibc |
|---|---|---|---|---|
| navistudio | | | | n/a |
| lainskylake | | | | n/a |
| minisserver | | | | n/a |
| Container on navistudio | | | | |
| Container on fleet-mini | | | | |
| Container on grafexnas | | | | |

- SDK version in CI:
- Probe size, win-x64 / linux-x64:
- Tar entry types Forgejo sends besides files and directories:
- Output on bare `debian:12-slim` (no libssl3):

## S5 · T3 reload and plugin commands

The `mcpServers` entry exactly as T3's settings screen wrote it:

```json
```

| Question | navistudio (desktop app) | lainskylake (service) |
|---|---|---|
| T3 process to time against (`t3Processes`: name, path) | | |
| `spike=` with `FCFG_SPIKE` unset | | |
| New marker reaches a new thread without a restart | | |
| T3 rewrote `settings.json` after the edit / marker survived | | |
| `service.env` value seen: new thread, no restart | | |
| `service.env` value seen: after a T3 restart | | |
| Second value seen: new thread, no restart | | |
| Second value seen: after a T3 restart | | |
| T3 kept an entry written by file (not through the screen) | n/a | |
| F5 fallback: user variable seen, new thread, no restart | | n/a |
| F5 fallback: user variable seen, after a relaunch from the Start menu | | n/a |
| R5: updater canary set on (date); T3 root process `started=` at that time | | n/a |
| R5: canary visible after an updater relaunch (yes / no / still open) | | n/a |

F5 answer. Desktop T3 on navistudio resolves `${NAME}` from `service.env` (yes / no):

| Command (from a scheduled task, input closed) | navistudio exit / s | minisserver exit / s |
|---|---|---|
| `claude plugin list --json` | | |
| `claude plugin marketplace list` | | |
| `claude plugin marketplace add anthropics/claude-plugins-official` | | |
| `claude plugin install frontend-design@claude-plugins-official --scope user` (first) | | |
| the same (second) | | |
| `codex plugin marketplace list` | | |
| `codex plugin marketplace add cursor/plugins` (first) | | |
| the same (second) | | |

One full entry of `claude plugin list --json`:

```json
```

Full output of `codex plugin marketplace list`:

```text
```
````

**Step 2. Start the private address list.** It is ignored by git. Later spikes add to it.

```powershell
New-Item -ItemType Directory -Force local | Out-Null
$ping = { param($h) if (((tailscale ping --c 1 $h) -join ' ') -match 'via (\d+\.\d+\.\d+\.\d+):') { $Matches[1] } else { 'not direct' } }
@(
  "# Private addresses. Never commit this file.",
  "nas-tailnet-ip  = $((Resolve-DnsName git.int.graf3x.com -Type A | Select-Object -First 1).IPAddress)",
  "nas-lan-ip      = $(& $ping 'grafexnas')",
  "mini-tailnet-ip = $(tailscale ip -4 fleet-mini)",
  "mini-lan-ip     = $(& $ping 'fleet-mini')"
) | Set-Content local/addresses.md
Get-Content local/addresses.md
git status --short local
```

Expected: four lines with an address each, and `git status` prints nothing for `local` (it is ignored).

**Step 3. Commit.**

```powershell
pwsh -NoProfile -File eng/check-docs-addresses.ps1
git add docs/spikes.md
git commit -m "docs: start the M0 spike log with pre-recorded facts"
```

## Task 5 · Spike program: `sleeper` (for S2)

**Files**
- Create: `spikes/sleeper/Sleeper.csproj`, `spikes/sleeper/app.manifest`, `spikes/sleeper/Program.cs`

The sleeper appends one line to `log.txt` next to itself each time it starts, then behaves as `mode.txt` says. It is built four ways:

| Asset | Build properties | Purpose |
|---|---|---|
| `sleeper-console.exe` | none | Control. A plain console program started by Task Scheduler gets a console window. |
| `sleeper-detached.exe` | `-p:Detached=true` | Candidate A: console subsystem plus the `consoleAllocationPolicy=detached` manifest. |
| `sleeper-winexe.exe` | `-p:OutputType=WinExe` | Candidate B: GUI subsystem ("WinExe twin"). |
| `sleeper-console-b.exe` | `-p:SpikeTag=B` | Logs `tag=B`. Used as "the new version" in the rename test. |

Each log line carries `attached=<n>`: the number of processes sharing this process's console. **`attached=0` means no console exists, so no window was created.** The control should show a value above 0 under Task Scheduler; if it also shows 0 on some host, the measure tells you nothing there and a person has to watch the screen.

**Step 1. Write the three files.** They are deliberately left out of `fleetcfg.slnx`.

`spikes/sleeper/Sleeper.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <AssemblyName>sleeper</AssemblyName>
    <RootNamespace>Sleeper</RootNamespace>
    <PublishAot>true</PublishAot>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <ApplicationManifest Condition="'$(Detached)' == 'true'">app.manifest</ApplicationManifest>
    <DefineConstants Condition="'$(SpikeTag)' == 'B'">$(DefineConstants);TAG_B</DefineConstants>
  </PropertyGroup>
</Project>
```

`spikes/sleeper/app.manifest` (copied from Microsoft's "Console allocation policy" page; it needs Windows 11 24H2, build 26100, or later):

```xml
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <application>
    <windowsSettings>
      <consoleAllocationPolicy xmlns="http://schemas.microsoft.com/SMI/2024/WindowsSettings">detached</consoleAllocationPolicy>
    </windowsSettings>
  </application>
</assembly>
```

`spikes/sleeper/Program.cs`:

```csharp
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Sleeper;

// Throwaway for spike S2. Appends one line per start to log.txt next to the exe.
// Mode comes from the first argument, or from mode.txt next to the exe, or "ok".
//   ok          log and exit 0
//   hang        start a child copy of itself, then sleep forever
//   child       sleep forever (started by "hang")
//   sleep <n>   sleep n seconds, log "woke", exit 0
internal static partial class Program
{
#if TAG_B
    private const string Tag = "B";
#else
    private const string Tag = "A";
#endif

    [LibraryImport("kernel32.dll")]
    private static partial nint GetConsoleWindow();

    // Number of processes attached to this process's console; 0 means no console at all.
    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleProcessList([Out] uint[] processList, uint processCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hWnd);

    private static int Main(string[] args)
    {
        string dir = AppContext.BaseDirectory;
        string modeFile = Path.Combine(dir, "mode.txt");
        string mode = args.Length > 0 ? args[0]
            : File.Exists(modeFile) ? File.ReadAllText(modeFile).Trim()
            : "ok";

        nint console = GetConsoleWindow();
        bool visible = console != 0 && IsWindowVisible(console);
        uint attached = GetConsoleProcessList(new uint[16], 16);
        int session;
        using (var self = Process.GetCurrentProcess())
        {
            session = self.SessionId;
        }

        string exe = Path.GetFileName(Environment.ProcessPath ?? "?");
        Log(dir, $"tag={Tag} exe={exe} pid={Environment.ProcessId} session={session} mode={mode} attached={attached} console=0x{console:X} visible={visible}");

        switch (mode)
        {
            case "ok":
                return 0;
            case "child":
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "hang":
                var psi = new ProcessStartInfo(Environment.ProcessPath!, "child")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using (var child = Process.Start(psi))
                {
                    Log(dir, $"tag={Tag} exe={exe} pid={Environment.ProcessId} childpid={child!.Id}");
                }
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "sleep":
                int seconds = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 30;
                Thread.Sleep(TimeSpan.FromSeconds(seconds));
                Log(dir, $"tag={Tag} exe={exe} pid={Environment.ProcessId} woke");
                return 0;
            default:
                return 2;
        }
    }

    private static void Log(string dir, string line)
    {
        string text = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture) + " " + line + Environment.NewLine;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.AppendAllText(Path.Combine(dir, "log.txt"), text);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
```

**Step 2. Build and run it once.**

```powershell
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
dotnet publish spikes/sleeper -c Release -r win-x64 -o out/sleeper-detached -p:AssemblyName=sleeper-detached -p:Detached=true
./out/sleeper-detached/sleeper-detached.exe ok
Get-Content out/sleeper-detached/log.txt
Select-String -Path out/sleeper-detached/sleeper-detached.exe -Pattern 'consoleAllocationPolicy' -Quiet
```

Expected: no warnings; one log line like `… tag=A exe=sleeper-detached.exe pid=… session=1 mode=ok attached=… console=0x… visible=False`; and the last command prints `True` (the manifest is inside the native exe). From a terminal `attached` is above 0, which is correct: the program inherited the terminal's console.

**Step 3. Commit.**

```powershell
git add spikes/sleeper
git commit -m "chore: add sleeper spike program for the scheduled-task test"
```

## Task 6 · Spike program: `fcfg-probe` (for S3 and S4)

**Files**
- Create: `spikes/probe/Probe.csproj`, `spikes/probe/Program.cs`

The probe does what the agent's fetch will do, with the same library calls: an anonymous HTTPS request to the Forgejo branch API parsed with source-generated System.Text.Json, a tarball download unpacked with `GZipStream` and `TarReader`, a manifest with comments and a trailing comma, and a GitHub release asset download. It prints one `OK` or `FAIL` line per step and exits with the number of failures. Its unpacker checks that every directory and every file lands inside the destination folder; M2's unpacker must do the same for every entry type.

**Step 1. Write the two files.**

`spikes/probe/Probe.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <AssemblyName>fcfg-probe</AssemblyName>
    <RootNamespace>Probe</RootNamespace>
    <PublishAot>true</PublishAot>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
  </PropertyGroup>
</Project>
```

`spikes/probe/Program.cs`:

```csharp
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Probe;

// Throwaway for spikes S3 and S4. Exercises exactly what the agent's fetch will use:
// HttpClient over HTTPS, System.Text.Json source generation (with comments allowed),
// GZipStream and TarReader. Prints one line per step and exits with the failure count.
//
//   fcfg-probe [repoUrl] [assetUrl] [sha]
//
// Passing a sha skips the branch API call (used to test the tar path against any forge).
internal sealed record BranchInfo([property: JsonPropertyName("commit")] CommitInfo Commit);

internal sealed record CommitInfo([property: JsonPropertyName("id")] string Id);

internal sealed record ManifestHead(
    [property: JsonPropertyName("agent")] AgentHead Agent,
    [property: JsonPropertyName("hub")] string? Hub);

internal sealed record AgentHead(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("schema")] int Schema);

[JsonSourceGenerationOptions(ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(BranchInfo))]
[JsonSerializable(typeof(ManifestHead))]
internal sealed partial class ProbeJson : JsonSerializerContext;

internal static partial class Program
{
    private const string DefaultRepo = "https://git.int.graf3x.com/grafex/agent-config";
    private const string DefaultAsset = "https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/SHA256SUMS";

    private const string InlineJsonc = """
        {
          // a comment, then a trailing comma
          "agent": { "version": "0.0.1", "schema": 1, },
          "hub": "https://example.invalid",
        }
        """;

    [LibraryImport("libc", EntryPoint = "gnu_get_libc_version")]
    private static partial nint GnuGetLibcVersion();

    private static async Task<int> Main(string[] args)
    {
        string repo = (args.Length > 0 ? args[0] : DefaultRepo).TrimEnd('/');
        string asset = args.Length > 1 ? args[1] : DefaultAsset;
        string? sha = args.Length > 2 ? args[2] : null;

        Console.WriteLine($"probe os=\"{RuntimeInformation.OSDescription}\" arch={RuntimeInformation.OSArchitecture} rid={RuntimeInformation.RuntimeIdentifier}");
        if (OperatingSystem.IsLinux())
        {
            Step("glibc", () => Marshal.PtrToStringUTF8(GnuGetLibcVersion()) ?? "?");
        }

        int failures = 0;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("fcfg-probe/0");

        failures += Step("jsonc-inline", () =>
        {
            ManifestHead head = JsonSerializer.Deserialize(InlineJsonc, ProbeJson.Default.ManifestHead)!;
            return $"version={head.Agent.Version} schema={head.Agent.Schema}";
        });

        if (sha is null)
        {
            failures += await StepAsync("branch-api", async () =>
            {
                var uri = new Uri(repo);
                string api = $"{uri.Scheme}://{uri.Authority}/api/v1/repos{uri.AbsolutePath}/branches/main";
                await using Stream body = await http.GetStreamAsync(api);
                BranchInfo branch = (await JsonSerializer.DeserializeAsync(body, ProbeJson.Default.BranchInfo))!;
                sha = branch.Commit.Id;
                return $"sha={sha}";
            });
        }

        string dest = Path.Combine(Path.GetTempPath(), "fcfg-probe-" + Guid.NewGuid().ToString("N"));
        if (sha is not null)
        {
            failures += await StepAsync("tarball", async () =>
            {
                await using Stream body = await http.GetStreamAsync($"{repo}/archive/{sha}.tar.gz");
                await using var gzip = new GZipStream(body, CompressionMode.Decompress);
                return await UnpackAsync(gzip, dest);
            });

            failures += Step("manifest", () =>
            {
                string path = Path.Combine(dest, "fleetcfg.jsonc");
                ManifestHead head = JsonSerializer.Deserialize(File.ReadAllText(path), ProbeJson.Default.ManifestHead)!;
                return $"version={head.Agent.Version} schema={head.Agent.Schema} hub={head.Hub}";
            });
        }
        else
        {
            Console.WriteLine("SKIP tarball: no sha");
            failures++;
        }

        failures += await StepAsync("release-asset", async () =>
        {
            byte[] bytes = await http.GetByteArrayAsync(asset);
            return $"bytes={bytes.Length}";
        });

        try
        {
            Directory.Delete(dest, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        Console.WriteLine(failures == 0 ? "RESULT pass" : $"RESULT fail ({failures})");
        return failures;
    }

    // Unpacks a forge archive. Forgejo and GitHub both wrap every entry in one top-level
    // directory and put a pax global header first; both are stripped here.
    private static async Task<string> UnpackAsync(Stream tarStream, string dest)
    {
        string root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        int files = 0, dirs = 0, other = 0;
        await using var reader = new TarReader(tarStream);
        while (await reader.GetNextEntryAsync() is { } entry)
        {
            int slash = entry.Name.IndexOf('/');
            string relative = slash < 0 ? "" : entry.Name[(slash + 1)..];
            bool isDir = entry.EntryType is TarEntryType.Directory;
            bool isFile = entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;
            // The same containment check for every entry that touches the disk, directories included.
            string target = Path.GetFullPath(Path.Combine(root, relative));
            if ((isDir || isFile) && (Path.IsPathRooted(relative) || !(target + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.Ordinal)))
            {
                throw new InvalidDataException($"unsafe tar entry: {entry.Name}");
            }
            if (isDir)
            {
                dirs++;
                Directory.CreateDirectory(target);
            }
            else if (isFile)
            {
                if (relative.Length == 0)
                {
                    throw new InvalidDataException($"unsafe tar entry: {entry.Name}");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await entry.ExtractToFileAsync(target, overwrite: false);
                files++;
            }
            else
            {
                other++;
                Console.WriteLine($"  note: skipped {entry.EntryType} entry \"{entry.Name}\"");
            }
        }
        return $"files={files} dirs={dirs} skipped={other}";
    }

    private static int Step(string name, Func<string> body)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            Console.WriteLine($"OK   {name}: {body()} ({watch.ElapsedMilliseconds} ms)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL {name}: {Describe(ex)}");
            return 1;
        }
    }

    private static async Task<int> StepAsync(string name, Func<Task<string>> body)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            Console.WriteLine($"OK   {name}: {await body()} ({watch.ElapsedMilliseconds} ms)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL {name}: {Describe(ex)}");
            return 1;
        }
    }

    private static string Describe(Exception ex)
    {
        string text = $"{ex.GetType().Name}: {ex.Message}";
        for (Exception? inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            text += $" <- {inner.GetType().Name}: {inner.Message}";
        }
        return text;
    }
}
```

**Step 2. Build it and run it against the real config repo.**

```powershell
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
dotnet publish spikes/probe -c Release -r win-x64 -o out/probe
./out/probe/fcfg-probe.exe
```

Expected at this point: `OK   jsonc-inline`, `OK   branch-api: sha=…`, `OK   tarball: files=2 …` (the `dirs` and `skipped` counts and any `note: skipped …` lines depend on what Forgejo puts in its archives; keep them for Task 9), `OK   manifest: version=0.0.0 schema=1 hub=…`, then `FAIL release-asset: HttpRequestException: … 404 …` and `RESULT fail (1)`. That one failure is right: the release doesn't exist until Task 7.

**Step 3. Commit.**

```powershell
git add spikes/probe
git commit -m "chore: add fetch probe for the bootstrap and AOT spikes"
```

## Task 7 · Spike scripts, bundles and the `spike-m0` prerelease

**Files**
- Create: `spikes/s1/echo.py`, `spikes/s1/fleet.yaml`, `spikes/s1/compose.yaml`
- Create: `spikes/s2/s2-windows.ps1`
- Create: `spikes/s3/s3-s4-windows.ps1`, `spikes/s3/check.py`, `spikes/s3/fleet-mini.yaml`, `spikes/s3/fleet-nas.yaml`, `spikes/s3/compose.yaml`
- Create: `spikes/s5/s5-t3.ps1`, `spikes/s5/s5-plugins.ps1`
- Create: `.github/workflows/spikes.yml`

**Step 1. The echo app (S1).** A page that reports what the app sees of each request, plus a fingerprint of the canary key so a rotation can be seen without the value appearing anywhere.

`spikes/s1/echo.py`:

```python
# Spike S1 (throwaway): shows what a Fleet app sees of each request, and a fingerprint of
# the canary key so a rotation can be observed without printing the value.
import hashlib
import json
import os
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

STARTED = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())


def canary():
    value = os.environ.get("FCFG_CANARY", "")
    if not value:
        return {"set": False}
    return {"set": True, "length": len(value), "sha256_8": hashlib.sha256(value.encode()).hexdigest()[:8]}


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/health":
            body = {"status": "ok"}
        else:
            body = {
                "remote_addr": self.client_address[0],
                "path": self.path,
                "headers": dict(self.headers.items()),
                "container_started": STARTED,
                "canary": canary(),
            }
        data = json.dumps(body, indent=1).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, fmt, *args):
        print(self.client_address[0], fmt % args, flush=True)


ThreadingHTTPServer(("0.0.0.0", 8080), Handler).serve_forever()
```

`spikes/s1/fleet.yaml` (the hub is planned for `mini`, so the echo runs there; port 20900 was free on 2026-12-06):

```yaml
name: fcfg-echo
host: mini
keys: [FCFG_CANARY]
ports: [20900]
web: 20900
health:
  http: http://127.0.0.1:20900/health
  expectJson: { status: ok }
```

`spikes/s1/compose.yaml`:

```yaml
services:
  echo:
    image: python:3.12.8-slim-bookworm
    command: ["python", "-u", "/app/echo.py"]
    environment:
      FCFG_CANARY: ${FCFG_CANARY}
    ports:
      - "20900:8080"
    volumes:
      - ./echo.py:/app/echo.py:ro
```

**Step 2. The Windows scheduled-task script (S2).**

`spikes/s2/s2-windows.ps1`:

```powershell
# Spike S2 (throwaway): can one per-user scheduled task replace a daemon and a watchdog?
# Works in Windows PowerShell 5.1 and PowerShell 7. Needs no elevation.
#   -Phase main       register three tasks, measure, hang test, rename test (about 9 minutes)
#   -Phase rename     only the rename test (no tasks)
#   -Phase afterboot  run after a reboot: did the tasks fire on their own? then cleans up
#   -Phase cleanup    remove the tasks and the spike folder
#   -Detach           start the phase as a one-off scheduled task and return at once; the result
#                     lands in <Root>\s2-result.json. Use it when the caller cannot wait 9 minutes.
param(
    [ValidateSet('main', 'rename', 'afterboot', 'cleanup')][string]$Phase = 'main',
    [string]$Base = 'https://github.com/Graf3x/fleetcfg/releases/download/spike-m0',
    [string]$From = '',
    [string]$Root = (Join-Path $env:LOCALAPPDATA 'fcfg-spike'),
    [switch]$Detach
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$variants = 'console', 'detached', 'winexe'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()

$taskXml = @'
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>fleetcfg spike S2. Safe to delete.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>__USER__</UserId>
    </LogonTrigger>
    <TimeTrigger>
      <StartBoundary>2026-01-01T00:00:00</StartBoundary>
      <Enabled>true</Enabled>
      <Repetition>
        <Interval>PT1M</Interval>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
    </TimeTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>__USER__</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>__EXE__</Command>
      <WorkingDirectory>__DIR__</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
'@

function Invoke-Native([string]$File, [string[]]$Argv) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $text = (& $File @Argv 2>&1 | Out-String).Trim()
    $code = $LASTEXITCODE
    $ErrorActionPreference = $old
    [pscustomobject]@{ exit = $code; out = $text }
}

function Get-Exe([string]$Name) {
    $dl = Join-Path $Root 'dl'
    New-Item -ItemType Directory -Force $dl | Out-Null
    $dest = Join-Path $dl $Name
    if ($From) { Copy-Item (Join-Path $From $Name) $dest -Force }
    else { Invoke-WebRequest "$Base/$Name" -OutFile $dest -UseBasicParsing }
    $dest
}

function Read-Log([string]$Dir) {
    $path = Join-Path $Dir 'log.txt'
    if (-not (Test-Path $path)) { return @() }
    @(Get-Content $path | ForEach-Object {
        $space = $_.IndexOf(' ')
        if ($space -gt 0) {
            [pscustomobject]@{
                time = [DateTimeOffset]::Parse($_.Substring(0, $space), [Globalization.CultureInfo]::InvariantCulture)
                text = $_.Substring($space + 1)
            }
        }
    })
}

function Get-Field([string]$Text, [string]$Name) {
    if ($Text -match "(?:^| )$Name=(\S+)") { $Matches[1] } else { $null }
}

function Test-Alive($ProcessId) {
    if (-not $ProcessId) { return $false }
    $p = Get-Process -Id ([int]$ProcessId) -ErrorAction SilentlyContinue
    [bool]($p -and $p.ProcessName -like 'sleeper*')
}

function Get-LastResult([string]$TaskName) {
    $q = Invoke-Native 'schtasks.exe' @('/Query', '/TN', $TaskName, '/FO', 'LIST', '/V')
    if ($q.out -match 'Last Result:\s*(\S+)') { $Matches[1] } else { $q.out }
}

function Invoke-RenameTest {
    $dir = Join-Path $Root 'rename'
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item (Get-Exe 'sleeper-console.exe') (Join-Path $dir 'sleeper.exe')
    Copy-Item (Get-Exe 'sleeper-console-b.exe') (Join-Path $dir 'sleeper.new.exe')
    $r = [ordered]@{}
    $old = Start-Process (Join-Path $dir 'sleeper.exe') -ArgumentList 'sleep', '15' -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 3
    try {
        Copy-Item (Join-Path $dir 'sleeper.new.exe') (Join-Path $dir 'sleeper.exe') -Force
        $r.overwriteRunningExe = 'succeeded (unexpected)'
    } catch { $r.overwriteRunningExe = "refused: $($_.Exception.Message)" }
    try {
        Rename-Item (Join-Path $dir 'sleeper.exe') 'sleeper.prev.exe'
        Rename-Item (Join-Path $dir 'sleeper.new.exe') 'sleeper.exe'
        $r.renameWhileRunning = 'ok'
    } catch { $r.renameWhileRunning = "FAILED: $($_.Exception.Message)" }
    try {
        Remove-Item (Join-Path $dir 'sleeper.prev.exe') -Force
        $r.deletePrevWhileRunning = 'succeeded'
    } catch { $r.deletePrevWhileRunning = "refused: $($_.Exception.Message)" }
    if (Test-Path (Join-Path $dir 'sleeper.exe')) {
        Start-Process (Join-Path $dir 'sleeper.exe') -ArgumentList 'ok' -Wait -WindowStyle Hidden
    }
    $old.WaitForExit(30000) | Out-Null
    $lines = @(Read-Log $dir | ForEach-Object { $_.text })
    $r.newBinaryRanAfterSwap = [bool]($lines | Where-Object { $_ -match 'tag=B .*mode=ok' })
    $r.oldProcessFinished = [bool]($lines | Where-Object { $_ -match 'tag=A .*woke' })
    $r.log = $lines
    $r
}

function Remove-Spike([switch]$Runner) {
    foreach ($v in $variants) { Invoke-Native 'schtasks.exe' @('/Delete', '/TN', "fcfg-spike-$v", '/F') | Out-Null }
    # The runner task is removed only by cleanup and afterboot: the main phase may be running inside it.
    if ($Runner) { Invoke-Native 'schtasks.exe' @('/Delete', '/TN', 'fcfg-spike-runner', '/F') | Out-Null }
    Get-Process -Name 'sleeper*' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
    if (Test-Path $Root) { Remove-Item $Root -Recurse -Force }
}

if ($Detach) {
    # A child started with Start-Process can die with the shell that started it. A scheduled task does not.
    if (-not $PSCommandPath) { throw 'Save this script to a file and run it with -File to use -Detach.' }
    $argLine = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$PSCommandPath`" -Phase $Phase -Base $Base -Root `"$Root`""
    if ($From) { $argLine += " -From `"$From`"" }
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $argLine
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskName 'fcfg-spike-runner' -Action $action -Settings $settings -Force | Out-Null
    Start-ScheduledTask -TaskName 'fcfg-spike-runner'
    "started phase '$Phase' as task fcfg-spike-runner; the result will be at $(Join-Path $Root 's2-result.json')"
    return
}

$result = [ordered]@{ phase = $Phase; host = $env:COMPUTERNAME; time = (Get-Date).ToString('o') }

if ($Phase -eq 'cleanup') {
    Remove-Spike -Runner
    $result.cleaned = -not (Test-Path $Root)
}
elseif ($Phase -eq 'rename') {
    $result.rename = Invoke-RenameTest
}
elseif ($Phase -eq 'afterboot') {
    $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
    $result.lastBoot = $boot.ToString('o')
    $result.firstRunAfterBoot = [ordered]@{}
    foreach ($v in $variants) {
        $first = Read-Log (Join-Path $Root $v) | Where-Object { $_.time.LocalDateTime -gt $boot } | Select-Object -First 1
        $result.firstRunAfterBoot[$v] = if ($first) {
            '{0} ({1:n0} s after boot)' -f $first.time.ToString('o'), ($first.time.LocalDateTime - $boot).TotalSeconds
        } else { 'NO RUN SINCE BOOT' }
    }
    Remove-Spike -Runner
    $result.cleaned = -not (Test-Path $Root)
}
else {
    $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $winlogon = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    $result.windows = '{0} {1} build {2}.{3}' -f $cv.ProductName, $cv.DisplayVersion, $cv.CurrentBuildNumber, $cv.UBR
    $result.manifestPolicySupported = ([int]$cv.CurrentBuildNumber -ge 26100)
    $result.powershell = $PSVersionTable.PSVersion.ToString()
    $result.elevated = (New-Object Security.Principal.WindowsPrincipal $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    $result.sessionId = (Get-Process -Id $PID).SessionId
    $result.autoAdminLogon = "$($winlogon.AutoAdminLogon)"
    $result.gitOnPath = [bool](Get-Command git -ErrorAction SilentlyContinue)

    Remove-Spike
    $result.register = [ordered]@{}
    foreach ($v in $variants) {
        $dir = Join-Path $Root $v
        New-Item -ItemType Directory -Force $dir | Out-Null
        $exe = Join-Path $dir "sleeper-$v.exe"
        Copy-Item (Get-Exe "sleeper-$v.exe") $exe
        Set-Content (Join-Path $dir 'mode.txt') 'ok' -Encoding ASCII
        $xml = $taskXml.Replace('__USER__', [Security.SecurityElement]::Escape($identity.Name)).
            Replace('__EXE__', [Security.SecurityElement]::Escape($exe)).
            Replace('__DIR__', [Security.SecurityElement]::Escape($dir))
        $xmlPath = Join-Path $dir 'task.xml'
        [IO.File]::WriteAllText($xmlPath, $xml, [Text.Encoding]::Unicode)
        $created = Invoke-Native 'schtasks.exe' @('/Create', '/TN', "fcfg-spike-$v", '/XML', $xmlPath, '/F')
        $result.register[$v] = "exit=$($created.exit) $($created.out)"
    }

    Write-Host 'Tasks registered. Each runs once a minute. If you are at this screen, watch it for the next 3 minutes and note any window that flashes.'
    Start-Sleep -Seconds 200

    $result.runs = [ordered]@{}
    foreach ($v in $variants) {
        $lines = @(Read-Log (Join-Path $Root $v) | ForEach-Object { $_.text })
        $result.runs[$v] = [ordered]@{
            count      = $lines.Count
            attached   = @($lines | ForEach-Object { Get-Field $_ 'attached' } | Sort-Object -Unique) -join ','
            console    = @($lines | ForEach-Object { Get-Field $_ 'console' } | Sort-Object -Unique) -join ','
            visible    = @($lines | ForEach-Object { Get-Field $_ 'visible' } | Sort-Object -Unique) -join ','
            session    = @($lines | ForEach-Object { Get-Field $_ 'session' } | Sort-Object -Unique) -join ','
            lastResult = Get-LastResult "fcfg-spike-$v"
        }
    }

    # Hang test on the two windowless candidates. The control keeps running normally.
    # Timeline (T0 = now): the hung run starts within 60 s and is killed 120 s later. mode.txt goes
    # back to 'ok' at T0+90, after the hung run has read it, so only ONE run per variant hangs and
    # the first run after the kill is a normal one. That run starts by T0+240; we look at T0+290.
    $hangVariants = 'detached', 'winexe'
    $hangStart = [DateTimeOffset]::Now
    foreach ($v in $hangVariants) { Set-Content (Join-Path $Root "$v\mode.txt") 'hang' -Encoding ASCII }
    Start-Sleep -Seconds 90
    $hung = @{}
    foreach ($v in $hangVariants) {
        $after = @(Read-Log (Join-Path $Root $v) | Where-Object { $_.time -gt $hangStart })
        $parentLine = $after | Where-Object { $_.text -match 'mode=hang' } | Select-Object -First 1
        $childLine = $after | Where-Object { $_.text -match 'childpid=' } | Select-Object -First 1
        $hung[$v] = @{
            parent  = if ($parentLine) { Get-Field $parentLine.text 'pid' } else { $null }
            child   = if ($childLine) { Get-Field $childLine.text 'childpid' } else { $null }
            started = if ($parentLine) { $parentLine.time } else { $null }
        }
        Set-Content (Join-Path $Root "$v\mode.txt") 'ok' -Encoding ASCII
    }
    $result.hang = [ordered]@{}
    foreach ($v in $hangVariants) {
        $result.hang[$v] = [ordered]@{
            parentPid = $hung[$v].parent
            childPid = $hung[$v].child
            hangStarted = if ($hung[$v].started) { $hung[$v].started.ToString('o') } else { 'NO HUNG RUN SEEN' }
            parentAliveBeforeLimit = Test-Alive $hung[$v].parent
            childAliveBeforeLimit = Test-Alive $hung[$v].child
        }
    }
    Start-Sleep -Seconds 200
    foreach ($v in $hangVariants) {
        $result.hang[$v].parentAliveAfterLimit = Test-Alive $hung[$v].parent
        $result.hang[$v].childAliveAfterLimit = Test-Alive $hung[$v].child
        $result.hang[$v].lastResultAfterKill = Get-LastResult "fcfg-spike-$v"
        # IgnoreNew lets no run start while the hung one lives, so a normal run after it means
        # the limit ended the hung run and the next tick started by itself.
        $next = if ($hung[$v].started) {
            Read-Log (Join-Path $Root $v) | Where-Object { $_.time -gt $hung[$v].started -and $_.text -match 'mode=ok' } | Select-Object -First 1
        }
        $result.hang[$v].nextTickRanAfterKill = [bool]$next
        $result.hang[$v].nextTickAt = if ($next) { $next.time.ToString('o') } else { 'none' }
        # A child that outlived the limit blocks nothing, but must not be left behind.
        if (Test-Alive $hung[$v].child) { Stop-Process -Id ([int]$hung[$v].child) -Force }
    }

    $result.rename = Invoke-RenameTest
    $result.next = 'Tasks are still registered. Reboot this host, wait 5 minutes, then run this script again with -Phase afterboot.'
}

$json = $result | ConvertTo-Json -Depth 6
if (Test-Path $Root) { Set-Content (Join-Path $Root 's2-result.json') $json -Encoding UTF8 }
$json
```

**Step 3. The bootstrap checks (S3 and S4).** One script for Windows hosts, one for Linux containers.

`spikes/s3/s3-s4-windows.ps1`:

```powershell
# Spikes S3 and S4 on a Windows host (throwaway). No credentials, no git, no elevation.
# Checks: anonymous Forgejo branch API, tarball download, GitHub release asset download,
# SHA256SUMS verification, and the AOT probe (HttpClient + System.Text.Json + GZip + Tar).
param(
    [string]$Base = 'https://github.com/Graf3x/fleetcfg/releases/download/spike-m0',
    [string]$Forge = 'https://git.int.graf3x.com',
    [string]$Repo = 'grafex/agent-config'
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$work = Join-Path $env:TEMP ('fcfg-s3-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work | Out-Null
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$r = [ordered]@{
    host      = $env:COMPUTERNAME
    time      = (Get-Date).ToString('o')
    windows   = '{0} {1} build {2}.{3}' -f $cv.ProductName, $cv.DisplayVersion, $cv.CurrentBuildNumber, $cv.UBR
    arch      = $env:PROCESSOR_ARCHITECTURE
    gitOnPath = [bool](Get-Command git -ErrorAction SilentlyContinue)
}

function Step([string]$Name, [scriptblock]$Body) {
    try { $r[$Name] = 'ok ' + (& $Body) } catch { $r[$Name] = 'FAIL ' + $_.Exception.Message }
}

$sha = $null
Step 'branchApi' {
    $branch = Invoke-RestMethod "$Forge/api/v1/repos/$Repo/branches/main" -TimeoutSec 30
    $script:sha = $branch.commit.id
    $script:sha
}
Step 'tarball' {
    if (-not $script:sha) { throw 'no sha' }
    $tgz = Join-Path $work 'config.tar.gz'
    Invoke-WebRequest "$Forge/$Repo/archive/$($script:sha).tar.gz" -OutFile $tgz -UseBasicParsing -TimeoutSec 60
    $entries = @(& tar.exe -tzf $tgz)
    '{0} bytes, {1} entries, manifest present: {2}' -f (Get-Item $tgz).Length, $entries.Count, [bool]($entries -match '/fleetcfg\.jsonc$')
}
Step 'releaseAsset' {
    Invoke-WebRequest "$Base/SHA256SUMS" -OutFile (Join-Path $work 'SHA256SUMS') -UseBasicParsing -TimeoutSec 60
    Invoke-WebRequest "$Base/fcfg-probe-win-x64.exe" -OutFile (Join-Path $work 'fcfg-probe-win-x64.exe') -UseBasicParsing -TimeoutSec 120
    '{0} bytes' -f (Get-Item (Join-Path $work 'fcfg-probe-win-x64.exe')).Length
}
Step 'checksum' {
    $line = Get-Content (Join-Path $work 'SHA256SUMS') | Where-Object { $_ -match 'fcfg-probe-win-x64\.exe$' } | Select-Object -First 1
    if (-not $line) { throw 'asset not listed in SHA256SUMS' }
    $expected = ($line -split '\s+')[0].ToLowerInvariant()
    $actual = (Get-FileHash (Join-Path $work 'fcfg-probe-win-x64.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expected -ne $actual) { throw "mismatch: expected $expected, got $actual" }
    $actual
}
$old = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$probeExe = Join-Path $work 'fcfg-probe-win-x64.exe'
if (Test-Path $probeExe) {
    $r.probeOutput = @(& $probeExe 2>&1 | ForEach-Object { "$_" })
    $r.probeExit = $LASTEXITCODE
} else {
    $r.probeOutput = @('not downloaded')
    $r.probeExit = -1
}
$ErrorActionPreference = $old
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
$r | ConvertTo-Json -Depth 4
```

`spikes/s3/check.py`:

```python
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
```

`spikes/s3/fleet-mini.yaml`:

```yaml
name: fcfg-probe-mini
host: mini
```

`spikes/s3/fleet-nas.yaml`:

```yaml
name: fcfg-probe-nas
host: nas
```

`spikes/s3/compose.yaml` (shared by both; `FCFG_STAY` keeps the container up, because Fleet counts a container that exits as a failed deploy):

```yaml
services:
  probe:
    image: python:3.12.8-slim-bookworm
    command: ["python", "-u", "/check.py"]
    environment:
      FCFG_STAY: "1"
    volumes:
      - ./check.py:/check.py:ro
```

**Step 4. The T3 and plugin helpers (S5).**

`spikes/s5/s5-t3.ps1`:

```powershell
# Spike S5 (throwaway): helpers for testing what T3 reloads without a restart.
#   -Action show                     print mcpServers, file hashes, service.env state, t3 status
#   -Action add -EntryFile <json>    add mcpServers."fcfg-probe" from a JSON file (backs up first)
#   -Action marker -Value v2         change the marker text inside the fcfg-probe entry
#   -Action env -Value one           set FCFG_SPIKE="one" in ~/.t3/service.env (keeps other lines);
#                                    an empty -Value removes the line
#   -Action userenv -Value three     set FCFG_SPIKE as a user environment variable (empty -Value removes it);
#                                    -Name FCFG_UPD_CANARY sets the updater canary instead
#   -Action log                      show the last lines the probe server wrote
#   -Action remove                   remove the entry, the env line, the FCFG_SPIKE user variable and the log
#                                    (the updater canary stays until you remove it by name)
param(
    [Parameter(Mandatory = $true)][ValidateSet('show', 'add', 'marker', 'env', 'userenv', 'log', 'remove')][string]$Action,
    [string]$Value = '',
    [string]$EntryFile = '',
    [ValidateSet('FCFG_SPIKE', 'FCFG_UPD_CANARY')][string]$Name = 'FCFG_SPIKE',
    [string]$T3Home = (Join-Path $HOME '.t3')
)
$ErrorActionPreference = 'Stop'
$settings = Join-Path $T3Home 'userdata\settings.json'
$serviceEnv = Join-Path $T3Home 'service.env'
$probeLog = Join-Path $env:TEMP 'fcfg-mcp-probe.log'
$utf8 = New-Object Text.UTF8Encoding $false

function Write-Atomic([string]$Path, [string]$Text) {
    $dir = Split-Path $Path
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $tmp = Join-Path $dir ((Split-Path $Path -Leaf) + ".fcfg-$PID.tmp")
    [IO.File]::WriteAllText($tmp, $Text, $utf8)
    if (Test-Path $Path) {
        Copy-Item $Path "$Path.fcfg-backup-$stamp"
        [IO.File]::Replace($tmp, $Path, [NullString]::Value)   # a plain $null becomes '' and is refused
    } else {
        [IO.File]::Move($tmp, $Path)
    }
}

function Read-Settings {
    $text = [IO.File]::ReadAllText($settings)
    $null = $text | ConvertFrom-Json   # throws if T3's file is not plain JSON
    $text
}

switch ($Action) {
    'show' {
        $obj = Read-Settings | ConvertFrom-Json
        $out = [ordered]@{
            host         = $env:COMPUTERNAME
            settingsHash = (Get-FileHash $settings -Algorithm SHA256).Hash.Substring(0, 12)
            mcpServers   = $obj.mcpServers
            serviceEnv   = if (Test-Path $serviceEnv) { @(Get-Content $serviceEnv | ForEach-Object { ($_ -split '=', 2)[0] }) } else { 'absent' }
            userEnvSet   = [bool][Environment]::GetEnvironmentVariable('FCFG_SPIKE', 'User')
            updCanary    = "$([Environment]::GetEnvironmentVariable('FCFG_UPD_CANARY', 'User'))"
        }
        $t3 = Get-Command t3 -ErrorAction SilentlyContinue
        if (-not $t3) { $t3 = Get-Command (Join-Path $T3Home 'bin\t3.cmd') -ErrorAction SilentlyContinue }
        $out.t3Status = if ($t3) { (& $t3.Source status --json 2>&1 | Out-String).Trim() } else { 't3 CLI not found' }
        # Which process is "T3" here, and when did it start? M4 compares this with service.env's time.
        $out.t3Processes = @(Get-CimInstance Win32_Process | Where-Object {
                $_.ExecutablePath -and $_.ExecutablePath -match 't3-code|[\\/]\.t3[\\/]' -and
                $_.ExecutablePath -notmatch '[\\/]\.t3[\\/]tools[\\/]' -and "$($_.CommandLine)" -notmatch '--type='
            } | Sort-Object CreationDate | ForEach-Object {
                '{0} pid={1} parent={2} started={3:o} updated={4} path={5}' -f $_.Name, $_.ProcessId, $_.ParentProcessId, $_.CreationDate, ("$($_.CommandLine)" -match '--updated'), $_.ExecutablePath
            })
        $out | ConvertTo-Json -Depth 20
    }
    'add' {
        if (-not $EntryFile) { throw '-EntryFile is required' }
        $obj = Read-Settings | ConvertFrom-Json
        $entry = [IO.File]::ReadAllText($EntryFile) | ConvertFrom-Json
        if (-not ($obj.PSObject.Properties.Name -contains 'mcpServers') -or $null -eq $obj.mcpServers) {
            $obj | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{}) -Force
        }
        $obj.mcpServers | Add-Member -NotePropertyName 'fcfg-probe' -NotePropertyValue $entry -Force
        $json = $obj | ConvertTo-Json -Depth 100
        $null = $json | ConvertFrom-Json
        Write-Atomic $settings $json
        "added fcfg-probe; new hash $((Get-FileHash $settings -Algorithm SHA256).Hash.Substring(0, 12))"
    }
    'marker' {
        if ($Value -notmatch '^[a-z0-9]+$') { throw '-Value must be lowercase letters and digits' }
        $text = Read-Settings
        if ($text -notmatch 'fcfg-marker-[a-z0-9]+') { throw 'no fcfg-marker-* text in settings.json; add the fcfg-probe server first' }
        $new = [regex]::Replace($text, 'fcfg-marker-[a-z0-9]+', "fcfg-marker-$Value")
        $null = $new | ConvertFrom-Json
        Write-Atomic $settings $new
        "marker is now fcfg-marker-$Value; new hash $((Get-FileHash $settings -Algorithm SHA256).Hash.Substring(0, 12))"
    }
    'env' {
        $lines = @()
        if (Test-Path $serviceEnv) { $lines = @(Get-Content $serviceEnv | Where-Object { $_ -notmatch '^FCFG_SPIKE=' }) }
        if (-not $Value) {
            # An empty -Value takes the line out again, so that only the user variable is left to find.
            if ($lines.Count -eq 0) { Remove-Item $serviceEnv -ErrorAction SilentlyContinue } else { Write-Atomic $serviceEnv (($lines -join "`n") + "`n") }
            'service.env no longer has FCFG_SPIKE'
            return
        }
        $lines += "FCFG_SPIKE=`"$Value`""
        Write-Atomic $serviceEnv (($lines -join "`n") + "`n")
        "service.env now has FCFG_SPIKE=`"$Value`" plus $($lines.Count - 1) other line(s)"
    }
    'userenv' {
        # The fallback for hosts where T3 runs inside the desktop app and reads no service.env.
        [Environment]::SetEnvironmentVariable($Name, $(if ($Value) { $Value } else { $null }), 'User')
        if ($Value) { "user environment variable $Name is now `"$Value`"; programs started from now on see it" }
        else { "user environment variable $Name removed" }
    }
    'log' {
        if (Test-Path $probeLog) { Get-Content $probeLog -Tail 10 } else { 'no probe log yet: the fcfg-probe server has never been started' }
    }
    'remove' {
        $obj = Read-Settings | ConvertFrom-Json
        if ($obj.mcpServers -and ($obj.mcpServers.PSObject.Properties.Name -contains 'fcfg-probe')) {
            $obj.mcpServers.PSObject.Properties.Remove('fcfg-probe')
            Write-Atomic $settings ($obj | ConvertTo-Json -Depth 100)
        }
        if (Test-Path $serviceEnv) {
            $keep = @(Get-Content $serviceEnv | Where-Object { $_ -notmatch '^FCFG_SPIKE=' })
            if ($keep.Count -eq 0) { Remove-Item $serviceEnv } else { Write-Atomic $serviceEnv (($keep -join "`n") + "`n") }
        }
        [Environment]::SetEnvironmentVariable('FCFG_SPIKE', $null, 'User')
        Remove-Item $probeLog -ErrorAction SilentlyContinue
        'removed fcfg-probe, FCFG_SPIKE (service.env and user variable) and the probe log. Backups named *.fcfg-backup-* are left next to each file.'
    }
}
```

`spikes/s5/s5-plugins.ps1`:

```powershell
# Spike S5 (throwaway): do the plugin commands finish without a prompt when they are started
# by a scheduled task, with no console and no keyboard? Save this file to disk and run it
# with -File; it registers a one-off task that runs itself with -Worker, waits, prints the
# result and removes the task.
#   -ReadOnly   only version and list commands (changes nothing on the host)
param(
    [string]$ClaudeMarketplace = 'anthropics/claude-plugins-official',
    [string]$ClaudePlugin = 'frontend-design@claude-plugins-official',
    [string]$CodexMarketplace = 'cursor/plugins',
    [switch]$ReadOnly,
    [switch]$Worker,
    [string]$Root = (Join-Path $env:LOCALAPPDATA 'fcfg-spike-s5')
)
$ErrorActionPreference = 'Stop'
$resultPath = Join-Path $Root 'result.json'

function Invoke-NoInput([string]$Label, [string]$File, [string[]]$Argv) {
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    $psi.Arguments = ($Argv | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    $p.StandardInput.Close()                      # anything that asks a question sees end-of-file
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    $timedOut = -not $p.WaitForExit(120000)
    if ($timedOut) { & taskkill.exe /PID $p.Id /T /F | Out-Null; $p.WaitForExit(5000) | Out-Null }
    $text = ($stdout.Result + "`n" + $stderr.Result).Trim()
    [ordered]@{
        command  = "$Label $($psi.Arguments)"
        exit     = if ($timedOut) { 'TIMEOUT (killed after 120 s: it was waiting for input or hung)' } else { $p.ExitCode }
        seconds  = [math]::Round($watch.Elapsed.TotalSeconds, 1)
        output   = @($text -split "`r?`n" | Select-Object -First 12)
    }
}

if ($Worker) {
    New-Item -ItemType Directory -Force $Root | Out-Null
    $results = @()
    $session = (Get-Process -Id $PID).SessionId
    $claude = (Get-Command claude -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    $bundled = Get-ChildItem (Join-Path $HOME '.t3\tools\codex\*\bin\codex.exe') -ErrorAction SilentlyContinue |
        Sort-Object { [version]($_.Directory.Parent.Name -replace '[^\d.]', '') } | Select-Object -Last 1
    $codex = if ($bundled) { $bundled.FullName } else { (Get-Command codex -ErrorAction SilentlyContinue | Select-Object -First 1).Source }

    if ($claude) {
        $results += Invoke-NoInput 'claude' $claude @('--version')
        $results += Invoke-NoInput 'claude' $claude @('plugin', 'list', '--json')
        $results += Invoke-NoInput 'claude' $claude @('plugin', 'marketplace', 'list')
        if (-not $ReadOnly) {
            $results += Invoke-NoInput 'claude' $claude @('plugin', 'marketplace', 'add', $ClaudeMarketplace)
            $results += Invoke-NoInput 'claude' $claude @('plugin', 'install', $ClaudePlugin, '--scope', 'user')
            $results += Invoke-NoInput 'claude' $claude @('plugin', 'install', $ClaudePlugin, '--scope', 'user')
            $results += Invoke-NoInput 'claude' $claude @('plugin', 'list', '--json')
        }
    }
    if ($codex) {
        $results += Invoke-NoInput 'codex' $codex @('--version')
        $results += Invoke-NoInput 'codex' $codex @('plugin', 'marketplace', 'list')
        if (-not $ReadOnly) {
            $results += Invoke-NoInput 'codex' $codex @('plugin', 'marketplace', 'add', $CodexMarketplace)
            $results += Invoke-NoInput 'codex' $codex @('plugin', 'marketplace', 'add', $CodexMarketplace)
            $results += Invoke-NoInput 'codex' $codex @('plugin', 'marketplace', 'list')
        }
    }
    $report = [ordered]@{
        host       = $env:COMPUTERNAME
        time       = (Get-Date).ToString('o')
        sessionId  = $session
        readOnly   = [bool]$ReadOnly
        claudePath = "$claude"
        codexPath  = "$codex"
        results    = $results
    }
    [IO.File]::WriteAllText($resultPath, ($report | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding $false))
    return
}

if (-not $PSCommandPath) { throw 'Save this script to a file and run it with -File; it must be able to start itself from a task.' }
New-Item -ItemType Directory -Force $Root | Out-Null
Remove-Item $resultPath -ErrorAction SilentlyContinue
$copy = Join-Path $Root 's5-plugins.ps1'
if ($PSCommandPath -ne $copy) { Copy-Item $PSCommandPath $copy -Force }
$argLine = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$copy`" -Worker -Root `"$Root`" " +
    "-ClaudeMarketplace $ClaudeMarketplace -ClaudePlugin $ClaudePlugin -CodexMarketplace $CodexMarketplace"
if ($ReadOnly) { $argLine += ' -ReadOnly' }
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $argLine
Register-ScheduledTask -TaskName 'fcfg-spike-s5' -Action $action -Force | Out-Null
Start-ScheduledTask -TaskName 'fcfg-spike-s5'
$deadline = (Get-Date).AddMinutes(20)
while (-not (Test-Path $resultPath) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 5 }
Unregister-ScheduledTask -TaskName 'fcfg-spike-s5' -Confirm:$false
if (Test-Path $resultPath) { Get-Content $resultPath -Raw } else { throw 'the task produced no result within 20 minutes' }
```

**Step 5. The workflow that builds and publishes the assets.**

`.github/workflows/spikes.yml`:

```yaml
name: spikes

# Builds the throwaway M0 spike programs and publishes them as the prerelease "spike-m0".
# A prerelease never becomes "latest", so the real install URLs are unaffected.
on:
  workflow_dispatch:

permissions:
  contents: write

env:
  DOTNET_NOLOGO: "1"
  DOTNET_CLI_TELEMETRY_OPTOUT: "1"

jobs:
  windows:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
      - name: Put vswhere on PATH (the AOT linker step needs it)
        shell: pwsh
        run: Add-Content $env:GITHUB_PATH "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
      - name: Publish the sleeper variants and the probe
        shell: pwsh
        run: |
          New-Item -ItemType Directory -Force dist | Out-Null
          $variants = @(
            @('sleeper-console',   @()),
            @('sleeper-detached',  @('-p:Detached=true')),
            @('sleeper-winexe',    @('-p:OutputType=WinExe')),
            @('sleeper-console-b', @('-p:SpikeTag=B'))
          )
          foreach ($v in $variants) {
            $props = @("-p:AssemblyName=$($v[0])") + $v[1]
            dotnet publish spikes/sleeper -c Release -r win-x64 -o "out/$($v[0])" @props
            if ($LASTEXITCODE -ne 0) { throw "publish failed: $($v[0])" }
            Copy-Item "out/$($v[0])/$($v[0]).exe" dist/
          }
          dotnet publish spikes/probe -c Release -r win-x64 -o out/probe
          if ($LASTEXITCODE -ne 0) { throw "publish failed: probe" }
          Copy-Item out/probe/fcfg-probe.exe dist/fcfg-probe-win-x64.exe
      - uses: actions/upload-artifact@v4
        with:
          name: spike-windows
          path: dist/*
          if-no-files-found: error

  linux:
    runs-on: ubuntu-24.04
    container: debian:12
    steps:
      - name: Install build dependencies
        run: |
          apt-get update
          apt-get install -y --no-install-recommends ca-certificates curl git clang zlib1g-dev libicu72 libssl3
      - uses: actions/checkout@v4
      - name: Install the .NET SDK
        run: |
          curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
          bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet
          echo "/usr/share/dotnet" >> "$GITHUB_PATH"
      - name: Publish the probe
        run: |
          dotnet publish spikes/probe -c Release -r linux-x64 -o out/probe
          mkdir -p dist
          cp out/probe/fcfg-probe dist/fcfg-probe-linux-x64
          ldd --version | head -1
      - uses: actions/upload-artifact@v4
        with:
          name: spike-linux
          path: dist/*
          if-no-files-found: error

  release:
    needs: [windows, linux]
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@v4
      - uses: actions/download-artifact@v4
        with:
          path: dist
          merge-multiple: true
      - name: Add the scripts and the checksum file
        run: |
          cp spikes/s2/s2-windows.ps1 spikes/s3/s3-s4-windows.ps1 spikes/s3/check.py \
             spikes/s5/s5-t3.ps1 spikes/s5/s5-plugins.ps1 dist/
          cd dist
          sha256sum * > ../SHA256SUMS
          mv ../SHA256SUMS .
          cat SHA256SUMS
      - name: Publish the prerelease
        env:
          GH_TOKEN: ${{ github.token }}
        run: |
          gh release delete spike-m0 --yes --cleanup-tag || true
          gh release create spike-m0 dist/* --prerelease --target "$GITHUB_SHA" \
            --title "M0 spike assets (throwaway)" \
            --notes "Throwaway programs and scripts for the M0 spikes. Not a fleetcfg release."
```

**Step 6. Check the scripts parse, then commit and publish.**

```powershell
foreach ($f in 'spikes/s2/s2-windows.ps1','spikes/s3/s3-s4-windows.ps1','spikes/s5/s5-t3.ps1','spikes/s5/s5-plugins.ps1') {
  $errs = $null
  [void][System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path $f), [ref]$null, [ref]$errs)
  "$f parse errors: $($errs.Count)"
}
python -m py_compile spikes/s1/echo.py spikes/s3/check.py
git add spikes .github/workflows/spikes.yml
git commit -m "chore: add spike scripts, Fleet bundles and the spike asset workflow"
git push
gh workflow run spikes.yml
Start-Sleep -Seconds 10
gh run watch (gh run list --workflow spikes.yml --limit 1 --json databaseId -q '.[0].databaseId') --exit-status
gh release view spike-m0 --json assets -q '.assets[].name'
curl.exe -sL -o NUL -w "%{http_code}`n" https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/SHA256SUMS
```

Expected: every script reports `parse errors: 0`; the run is green; the release lists 12 assets (`SHA256SUMS`, `check.py`, `fcfg-probe-linux-x64`, `fcfg-probe-win-x64.exe`, `s2-windows.ps1`, `s3-s4-windows.ps1`, `s5-plugins.ps1`, `s5-t3.ps1`, and the four `sleeper-*.exe`); and the last command prints `200` with no sign-in. Whenever you change a script later, push and run the workflow again: hosts fetch the published copy, not your working tree.

---

## Task 8 · Run S3: bootstrap with no credentials

**Question.** Can every host, and a plain container on a Windows and a Linux host, read the config repo and download a release asset with no token, no git and no tailnet setup inside the container?

**Files**
- Modify: `docs/spikes.md` (the S3 table)

**Step 1. navistudio.**

```powershell
$p = Join-Path $env:TEMP 's3-s4-windows.ps1'
Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/s3-s4-windows.ps1 -OutFile $p -UseBasicParsing
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $p
```

It prints one JSON object. Keep it for Task 9 as well.

**Step 2. lainskylake and minisserver.** Send this brief to each with `delegate_task`:

```text
You are on a Windows host. Run one read-only check and report its output. Change nothing else on this machine.

Run exactly this in PowerShell:

  $p = Join-Path $env:TEMP 's3-s4-windows.ps1'
  Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/s3-s4-windows.ps1 -OutFile $p -UseBasicParsing
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File $p

It takes under a minute and prints one JSON object. Reply with that JSON, complete and unedited, in a code block. If it fails, reply with the full error text. Do not supply any credentials, do not install anything, and do not retry more than once.
```

**Step 3. A plain container on a Windows host (navistudio, Docker Desktop).**

```powershell
docker run --rm -v "${PWD}\spikes\s3:/c:ro" python:3.12.8-slim-bookworm python /c/check.py
```

**Step 4. A plain container on each Linux host.** Call the Fleet tool `deploy_app` twice. For mini: `spec_yaml` = the text of `spikes/s3/fleet-mini.yaml`, `compose_yaml` = the text of `spikes/s3/compose.yaml`, `files` = `{ "check.py": <the text of spikes/s3/check.py> }`. For nas: the same with `fleet-nas.yaml`. Then read each result with `app_logs` (`app: fcfg-probe-mini`, then `fcfg-probe-nas`, `tail: 60`).

If Fleet refuses the bundle, the refusal names the compose key it rejects. Remove or replace only that key (for example, drop `command:` and set `entrypoint:`), and note the change in `docs/spikes.md`: M4 writes a real bundle under the same rules.

**Step 5. Record** one row per place in the S3 table of `docs/spikes.md`: `branchApi`, `tarball`, `releaseAsset`, `checksum`, and `gitOnPath` (information only) for hosts; the `OK`/`FAIL` lines and the `resolv.conf:` line for containers.

**Pass.** All of:
- every Windows host shows `ok` for `branchApi`, `tarball` (with `manifest present: True`), `releaseAsset` and `checksum`;
- all three containers end with `CHECK pass`.

**If it fails.**
- `branchApi` fails on a host with a name-resolution error: that host's tailnet DNS is off. Record it; it is a host fix, not a fleetcfg change.
- A container fails name resolution while its host passes: record the `resolv.conf:` line. The design's Containers section says containers use their host's resolver, which is Docker's default (ruling F2). A failure here means the default is not enough on that host. Record which host, and try once more with an explicit resolver (`dns: [100.100.100.100]` under the service in `compose.yaml`). If only that works, the design sentence and M5's acceptance test need the explicit option.
- `releaseAsset` fails with 404: the release is missing or the repo is private.

**Step 6. Commit.**

```powershell
git add docs/spikes.md
git commit -m "docs: record S3 bootstrap results"
```

## Task 9 · Run S4: the AOT baseline

**Question.** Does a Native AOT binary do HTTPS, gzip, tar and source-generated JSON on every target, and is `linux-x64` enough?

**Files**
- Modify: `docs/spikes.md` (the S4 table)

Most of S4 already ran inside Task 8: the Windows script and `check.py` both download and run the probe.

**Step 1. Read the probe output from Task 8.** In each Windows JSON, `probeOutput` must end with `RESULT pass` and `probeExit` must be 0. In each container log, the `probe` step must be `OK` and the probe's own lines must end with `RESULT pass`.

**Step 2. Read the architecture.** In the two Fleet logs, the line starting `host Linux` ends with the machine type. `x86_64` on both means `linux-x64` is enough. `aarch64` on either means that host needs a `linux-arm64` build before the agent can run there.

**Step 3. Run the negative case on navistudio**, to record what a base image without libssl does:

```powershell
New-Item -ItemType Directory -Force dl | Out-Null
Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/fcfg-probe-linux-x64 -OutFile dl/fcfg-probe-linux-x64 -UseBasicParsing
docker run --rm -v "${PWD}\dl:/o:ro" debian:12-slim /o/fcfg-probe-linux-x64
```

Expected: `OK glibc: 2.36`, `OK jsonc-inline`, then the process dies with `No usable version of libssl was found` and prints no `RESULT` line. That is the behaviour to record, not a spike failure.

**Step 4. Record** in the S4 table: per place, the probe result, OS line, architecture and glibc; from the CI logs of the `spikes` run, the SDK version and the size of each probe binary; and the exact libssl message from step 3.

**Pass.** `RESULT pass` on all three Windows hosts and in all three containers, and both Linux hosts report `x86_64`.

**If it fails.**
- A step fails only in one place: record the full `FAIL` line. The text after `<-` is the inner cause.
- `tarball` fails on Forgejo but passed on the GitHub archive (already checked): record the entry types Forgejo sends. M2's unpacker must handle them.
- A Linux host reports `aarch64`: record it. The design's "linux-arm64 when a host needs it" then applies to that host.

**Step 5. Commit.**

```powershell
git add docs/spikes.md
git commit -m "docs: record S4 AOT baseline results"
```

## Task 10 · Run S2: one scheduled task instead of a daemon

**Question.** On each Windows host: does a per-user task register without elevation, run every minute with no window, get killed with its child at the time limit, and start by itself after a reboot? And can a running exe be swapped by renaming?

**Files**
- Modify: `docs/spikes.md` (the S2 table)

The script registers three tasks (`fcfg-spike-console`, `fcfg-spike-detached`, `fcfg-spike-winexe`), each running one sleeper variant once a minute with a 2-minute limit. The `main` phase takes about 9 minutes: 200 s of normal runs, a 290 s hang test on the two windowless candidates, then the rename test. In the hang test exactly one run per variant hangs: the script sets `mode.txt` back to `ok` 90 s in, after the hung run has read it, so the first run after the kill is a normal one. It leaves the tasks registered so the reboot can be tested, and the `afterboot` phase removes everything.

**Step 1. navistudio, with a person watching the screen.** Anyone at the desk will do.

```powershell
$p = Join-Path $env:TEMP 's2-windows.ps1'
Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/s2-windows.ps1 -OutFile $p -UseBasicParsing
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $p -Phase main
```

For the first three minutes after "Tasks registered", watch for windows that flash. Expect one flash a minute from the control only. Write down what you saw: it is the ground truth for the `attached` measure.

navistudio is not rebooted. Finish it with:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $p -Phase cleanup
```

**Step 2. lainskylake and minisserver: main phase.** Send this brief to each:

```text
You are on a Windows host. Run one test script and report its output. Change nothing else on this machine. Do not run anything elevated and do not reboot.

1. Start the script. It takes about 9 minutes, longer than a command may be allowed to run, so -Detach makes it start itself as a one-off scheduled task and return at once:

   $p = Join-Path $env:TEMP 's2-windows.ps1'
   Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/s2-windows.ps1 -OutFile $p -UseBasicParsing
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File $p -Phase main -Detach

   It prints one line starting "started phase 'main'".

2. Once a minute, for up to 13 minutes, check whether this file exists:
   %LOCALAPPDATA%\fcfg-spike\s2-result.json

3. When it exists, reply with its full contents, unedited, in a code block. If it has not appeared after 13 minutes, reply with the output of:
   schtasks /Query /TN fcfg-spike-runner /V /FO LIST

The script registers scheduled tasks named fcfg-spike-*. Leave them in place: a later step tests them across a reboot and then removes them.
```

**Step 3. Run Task 12's briefs D1–D3 on lainskylake now**, before the reboot, so that the reboot in the next step doubles as S5's "restart T3". They need Task 12 Part A steps 1–3 done first (that is where `fcfg-probe.json` comes from). If you would rather keep the tasks apart, skip this step and ask for a second lainskylake reboot in Task 12.

**Step 4. Reboot each worker (O3).** The owner reboots lainskylake and minisserver, or approves a `delegate_task` whose whole brief is `Run: shutdown.exe /r /t 30 /c "fleetcfg spike S2 reboot test". Then reply "reboot scheduled".` Nobody signs in by hand afterwards; that is the point of the test. Wait 6 minutes.

**Step 5. lainskylake and minisserver: afterboot phase.** That this brief can be delivered at all shows T3 came back by itself. Send:

```text
You are on a Windows host that was rebooted a few minutes ago. Run one script and report its output. Change nothing else.

  $p = Join-Path $env:TEMP 's2-windows.ps1'
  Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/s2-windows.ps1 -OutFile $p -UseBasicParsing
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File $p -Phase afterboot

It takes a few seconds, prints one JSON object, and removes the fcfg-spike-* tasks and its folder. Reply with the JSON, complete and unedited, in a code block.
```

**Step 6. Record** per host in the S2 table: `windows`, `manifestPolicySupported`, `elevated`, `autoAdminLogon`, each `register` line, the `runs` block, the `hang` block, the `rename` block, and `firstRunAfterBoot`. Add the screen observation for navistudio.

**Pass, per host.**

| Check | Field | Passes when |
|---|---|---|
| No elevation | `elevated`, `register.*` | `elevated` is `false` and all three lines start `exit=0`. |
| Fires on schedule | `runs.<variant>.count` | 3 or more for each variant. |
| Measure is valid | `runs.console.attached` | Contains a value above 0. |
| No window, manifest | `runs.detached.attached` | Exactly `0`. |
| No window, WinExe | `runs.winexe.attached` | Exactly `0`. |
| One run hung | `hang.*.hangStarted` | A time, not `NO HUNG RUN SEEN`. |
| Limit kills the run | `hang.*.parentAliveBeforeLimit` / `AfterLimit` | `true`, then `false`. |
| Limit kills the child | `hang.*.childAliveAfterLimit` | `false`. |
| Next tick recovers | `hang.*.nextTickRanAfterKill`, `nextTickAt` | `true`, and `nextTickAt` is 2 to 4 minutes after `hangStarted`. |
| Rename-swap | `rename.renameWhileRunning`, `newBinaryRanAfterSwap`, `oldProcessFinished` | `ok`, `true`, `true`. |
| Fires after reboot | `firstRunAfterBoot.*` (workers only) | A time within 300 s of boot for each variant. |

**Decisions this produces** (write them into `docs/spikes.md`):

- *Windowless approach.* If `detached` passes on all three hosts and all three have `manifestPolicySupported: true`, ship one console exe with the manifest. If any host fails either, ship the WinExe twin on Windows. If the measure is invalid on a host (`runs.console.attached` is `0`), trust the navistudio screen observation and choose the WinExe twin, which does not depend on the Windows build.
- *Time limit.* If the parent dies but `childAliveAfterLimit` is `true` anywhere, Task Scheduler does not kill the tree there. It was `true` on navistudio on 2026-12-06, so expect the same on the workers. The design's Scheduling section then loses the words "with Task Scheduler killing the process tree", and M5's ensure runner is the only thing that cleans up children.
- *Rename-swap.* A pass confirms design step 4 of Self-update. Also record `deletePrevWhileRunning`: on navistudio it was refused, so M3 must never try to delete `.prev` in the same run that created it.
- *Reboot.* `NO RUN SINCE BOOT` on a worker means auto-logon is not working there, whatever was configured. That is a host fix; record `autoAdminLogon`.

**Step 7. Commit.**

```powershell
git add docs/spikes.md
git commit -m "docs: record S2 scheduled-task results"
```

## Task 11 · Run S1: the edge fence and key rotation

**Question.** Can the hub tell a request that came through Fleet's edge from one sent straight to its raw port on the LAN? And after the owner changes a key, which Fleet action delivers the new value?

**Files**
- Modify: `docs/spikes.md` (the S1 table)

**Step 1. Ask for the canary key and deploy.** Call the Fleet tool `ask_owner` with `what: "key"`, `app: "fcfg-echo"`, `key: "FCFG_CANARY"`, `purpose: "Throwaway canary for the fleetcfg M0 spike. Click Generate. Delete after the spike."`. Give the owner the link from the reply (O2). Then call `deploy_app` with `spec_yaml` = the text of `spikes/s1/fleet.yaml`, `compose_yaml` = the text of `spikes/s1/compose.yaml`, `files` = `{ "echo.py": <the text of spikes/s1/echo.py> }`. Deploying before the owner approves is fine: the key is empty until then.

Expected: the report's first line says `succeeded`. If the bundle is refused, apply the same rule as Task 8 step 4.

**Step 2. Request A: through the edge, from navistudio.** Run it three times.

```powershell
curl.exe -s https://fcfg-echo.int.graf3x.com/
```

Record `remote_addr` and these headers if present: `X-Forwarded-For`, `X-Forwarded-Proto`, `X-Forwarded-Host`, `Via`, `Host`.

**Step 3. Request B: straight to the raw port over the LAN.**

```powershell
$miniLan = if (((tailscale ping --c 1 fleet-mini) -join ' ') -match 'via (\d+\.\d+\.\d+\.\d+):') { $Matches[1] }
$selfTs = tailscale ip -4
"mini LAN address found: $([bool]$miniLan)"
curl.exe -s -m 5 "http://${miniLan}:20900/"
curl.exe -s -m 5 -H "X-Forwarded-For: $selfTs" "http://${miniLan}:20900/"
```

The first line reads fleet-mini's direct address (`<mini-lan-ip>`) from `tailscale ping`. If it prints `False`, the two machines have no direct path; use the value in `local/addresses.md`. Record `remote_addr` for both requests, as a placeholder in `docs/spikes.md` and as the literal in `local/addresses.md`. The second request forges the header the edge would send: its `remote_addr` must not change, which is why the fence reads the socket address and never a header. If navistudio cannot reach that address at all, repeat request B from another LAN machine with a `delegate_task` brief of "Run `curl.exe -s -m 5 http://<mini-lan-ip>:20900/` and reply with the output", with the real address filled in. A brief is not committed, so the literal is fine there.

**Step 4. Request C: the raw port over the tailnet.**

```powershell
curl.exe -s -m 5 -o NUL -w "%{http_code}`n" "http://$(tailscale ip -4 fleet-mini):20900/"
```

Expected: `000` (no connection), matching the pre-recorded result for other raw ports.

**Step 5. Request A again from a second tailnet host, and after a restart.** Delegate "Run `curl.exe -s https://fcfg-echo.int.graf3x.com/` and reply with the output" to lainskylake. Then call `restart_app` (`app: fcfg-echo`) and repeat step 2 once. Record whether `remote_addr` is the same in every edge request.

**Step 6. Rotation.** Do these in order and record the `canary` block after each:

1. `curl.exe -s https://fcfg-echo.int.graf3x.com/`. Expect `"set": true` and a `sha256_8` value. If `"set": false`, the owner hasn't approved yet, or the first deploy ran before the approval; call `deploy_app` again with the same bundle.
2. The owner sets a new value (O2): `fleet-key set FCFG_CANARY` on the mini-PC, or the keys page. Request again with no other action. Record whether `sha256_8` changed.
3. Call `restart_app`. Request again. Record `sha256_8` and `container_started`.
4. Only if it still hasn't changed: call `deploy_app` with the same bundle. Request again.

**Step 7. Remove the app.** Call `remove_app` (`app: fcfg-echo`). Tell the owner the canary key `FCFG_CANARY` can be deleted from the key store.

**Pass (the fence works).** All of:
- `remote_addr` in every edge request (steps 2 and 5) is one and the same address, call it E;
- `remote_addr` in request B is a different address;
- the forged header in step 3 does not change `remote_addr`.

Then `FCFG_EDGE_ADDR` is E. Record E in `local/addresses.md` as `edge-addr = …`, and in `docs/spikes.md` as `<edge-addr>` with one phrase saying what kind of address it is (for example "a Docker bridge gateway on mini").

**Fail (the fence is off, as the owner already accepted).** Edge and LAN requests show the same `remote_addr` (typically a Docker gateway address such as `172.x.0.1`), or E varies between requests. Record what was seen. M4 then deploys with `FCFG_EDGE_ADDR` empty, and its acceptance test takes the "fence is documented as off" branch.

**Rotation result.** Write one line into `docs/spikes.md`: "A new value for a Fleet key reaches a running app after: nothing / `restart_app` / `deploy_app`."

**Step 8. Commit.**

```powershell
git add docs/spikes.md
git commit -m "docs: record S1 edge fence and rotation results"
```

## Task 12 · Run S5: what T3 reloads, and plugin commands from a task

**Questions.**
1. Does T3 pick up an `mcpServers` change without a restart?
2. When is `~/.t3/service.env` read?
3. **Ruling F5:** on navistudio, where T3 runs inside the desktop app and has no launcher service, does a `${NAME}` reference resolve from `service.env` at all? If not, does it resolve from a user environment variable?
4. Do the plugin commands finish without asking anything when a scheduled task starts them?

**Files**
- Create: `spikes/s5/fcfg-probe.json`
- Modify: `docs/spikes.md` (the S5 table)

The test uses a fake MCP server named `fcfg-probe`. It is a PowerShell one-liner that appends a line to `%TEMP%\fcfg-mcp-probe.log` whenever T3 starts it, then exits. T3 will show the server as failed, which is expected: a server that exits at once costs a new session nothing, where one that sat silent would make every new thread wait out the MCP start-up timeout. Each line holds a marker from the server's arguments and the value of the variable it was given, so the log shows which settings and which environment T3 actually used.

### Part A · navistudio (T3 inside the desktop app)

**Step 1. Record the starting state.**

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action show
```

Keep the `t3Processes` lines. They show which process is T3 on this host and when it started. M4 needs both for ruling O5: the restart-pending note stays until that process has a start time later than the change.

**Step 2. Owner adds the server through T3's settings screen (O4).** Using the screen, not a file edit, shows the exact shape T3 writes, which M1's `t3-settings` validator has to match.

- Name: `fcfg-probe`
- Type: stdio. Command: `powershell.exe`
- Arguments, three of them: `-NoProfile`, `-Command`, and
  `Add-Content -Path $env:TEMP\fcfg-mcp-probe.log -Value ((Get-Date -Format o) + ' fcfg-marker-v1 spike=' + $env:FCFG_SPIKE_OUT); exit 0`
- Environment variable: `FCFG_SPIKE_OUT` with the value `${FCFG_SPIKE}`, **not** marked secret.

**Step 3. Capture the shape T3 wrote.**

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action show
```

Copy the object under `mcpServers."fcfg-probe"` into `spikes/s5/fcfg-probe.json` (the object itself, without the name), and paste it into the S5 section of `docs/spikes.md`. Commit and push it now; Part B downloads it.

```powershell
git add spikes/s5/fcfg-probe.json
git commit -m "chore: record the MCP server shape T3 writes"
git push
```

**Step 4. Baseline.** The owner opens a new thread in T3 and sends any message. Then:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action log
```

Expected: a line containing `fcfg-marker-v1 spike=`. Record what follows `spike=`: it shows what an unset `${FCFG_SPIKE}` turns into (empty, or the literal text).

**Step 5. Does a settings change apply without a restart?**

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action marker -Value v2
```

The owner opens another new thread and sends a message. Run `-Action log` again. A new line with `fcfg-marker-v2` means T3 re-read the file. Only `v1` lines means it did not. Wait a minute and run `-Action show`: if `settingsHash` differs from the hash the `marker` command printed, T3 rewrote the file; record whether the marker survived.

**Step 6. When is `service.env` read?** Run each row in order. After each action the owner opens a new thread and sends a message, then you run `-Action log` and record the newest `spike=` value.

| # | Action | Record |
|---|---|---|
| 1 | `s5-t3.ps1 -Action env -Value one` | `spike=` after a new thread, no restart |
| 2 | The owner quits T3 completely and reopens it | `spike=` after a new thread |
| 3 | `s5-t3.ps1 -Action env -Value two` | `spike=` after a new thread, no restart |
| 4 | The owner quits and reopens T3 again | `spike=` after a new thread |

**Step 7. Answer F5, and test its fallback either way.**

First the question itself: does desktop T3 on navistudio resolve `${NAME}` from `service.env`? Read rows 1–4. If any row showed `one` or `two`, the answer is **yes**; write down which row first showed it. If all four still show what step 4 showed, the answer is **no**.

Then test the fallback that ruling F5 names, a user environment variable. Do this whatever the answer was: M4 must not build a fallback nobody has seen work. Row 5 first takes `FCFG_SPIKE` out of `service.env`, so the user variable is the only place left to find it.

| # | Action | Record |
|---|---|---|
| 5 | `s5-t3.ps1 -Action env` (no `-Value`: removes the line), then `s5-t3.ps1 -Action userenv -Value three` | `spike=` after a new thread, no restart |
| 6 | The owner quits T3 completely and reopens it **from the Start menu**, not from a terminal that was already open | `spike=` after a new thread |

- `three` in row 6: the fallback works and needs a T3 relaunch, which is what F5 assumes.
- `three` already in row 5: it works with no relaunch.
- `three` in neither row: desktop T3 does not resolve `${NAME}` from its own environment. If the F5 answer was also **no**, navistudio has no channel for `${NAME}` values at all. Stop, record it, and tell the owner before M4 starts.

**Step 8. Set the updater canary (ruling R5).** T3's desktop app relaunches itself after an update, and a process started that way may keep the old environment. This step records whether it does. It cannot be forced, so it stays open until T3 next updates.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action userenv -Name FCFG_UPD_CANARY -Value (Get-Date -Format yyyyMMdd)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action show
```

Write down the first `t3Processes` line (its `started=` time). Ask the owner not to quit T3 by hand until this is read, or to say so if they do. If T3's menu offers "Check for updates" and one is waiting, let it install now. Then, whenever `-Action show` next shows a first `t3Processes` line with a later `started=` and `updated=True`:

1. Open a new T3 thread and ask the agent to run `echo $env:FCFG_UPD_CANARY`. A shell that T3 starts inherits T3's environment.
2. The date printed: an updater relaunch picks up new variables. Nothing printed: it keeps the old environment, as ruling R5 expects.
3. Record the result in the Decisions table and remove the canary: `s5-t3.ps1 -Action userenv -Name FCFG_UPD_CANARY`.

If the owner quit T3 by hand before an update came, the reading is void. Set the canary again.

**Step 9. Clean up navistudio.** The owner first deletes the `fcfg-probe` server in T3's settings screen. Then:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action remove
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-t3.ps1 -Action show
```

Deleting the server in the screen first matters. If the script has to remove the entry, it rewrites the whole `settings.json` through PowerShell's JSON writer, which reorders nothing but reformats the file and escapes some characters. With the entry already gone, the script touches only `service.env`, the `FCFG_SPIKE` user variable and the log. Expected from `show`: no `fcfg-probe` server, `serviceEnv` without `FCFG_SPIKE`, `userEnvSet: false`, and `updCanary` still set.

### Part B · one worker with T3 as a background service (lainskylake)

Each new `delegate_task` is a new agent session on that host, which stands in for "open a new thread". Send the briefs in order, each as its own delegate, waiting for each reply. Every brief starts with the same two lines:

```text
You are on a Windows host. Run the commands below in PowerShell and reply with their complete output in a code block. Change nothing else on this machine.

  $s = Join-Path $env:TEMP 's5-t3.ps1'; Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/s5-t3.ps1 -OutFile $s -UseBasicParsing
```

followed by:

| Brief | Commands after the two lines above | What it shows |
|---|---|---|
| D1 | `$e = Join-Path $env:TEMP 'fcfg-probe.json'; Invoke-WebRequest https://raw.githubusercontent.com/Graf3x/fleetcfg/main/spikes/s5/fcfg-probe.json -OutFile $e -UseBasicParsing` then `powershell.exe -NoProfile -ExecutionPolicy Bypass -File $s -Action show`, `… -Action add -EntryFile $e`, `… -Action env -Value one`, `… -Action show` | Starting state. Writes the entry and the variable by file, the way fleetcfg will. |
| D2 | `… -Action log`, then `… -Action marker -Value v2`, then `… -Action env -Value two` | Did a session started after D1 launch the server (`v1`), and with which `spike=` value, with no restart? |
| D3 | `… -Action log`, then `… -Action show` | Did `v2` and `two` arrive with no restart? Did T3 keep the file-written entry? Compare the `mcpServers` object with D1's, not the hashes. |
| D4 (after the reboot in Task 10 step 4) | `… -Action log`, then `… -Action remove` | Values after a full restart. Cleans up. |

In the table, `…` stands for `powershell.exe -NoProfile -ExecutionPolicy Bypass -File $s`.

On this host the script's `add` and `remove` rewrite the whole `settings.json` through PowerShell's JSON writer. The content is the same, but the layout changes and characters such as `<`, `>` and `'` come out as `\u` escapes. So a changed `settingsHash` between D1 and D3 proves nothing; compare the parsed `mcpServers` object. Each rewrite leaves a `settings.json.fcfg-backup-<time>` copy beside the file.

### Part C · plugin commands from a scheduled task (navistudio, then minisserver)

The script registers a one-off task that runs each command with no console and with standard input closed, then prints the results and removes the task. A command that waits for an answer shows as `TIMEOUT`.

**Step 10. navistudio, read-only first, then the full run.**

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-plugins.ps1 -ReadOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File spikes/s5/s5-plugins.ps1
```

The full run adds a marketplace and installs a plugin that navistudio already has (`frontend-design@claude-plugins-official`), so here it tests the "already present" path. It also runs `codex plugin marketplace add cursor/plugins` twice.

**Step 11. minisserver, a host without them.** Tell the owner first: this installs one Claude plugin and registers one Codex marketplace on that host, both of which the fleet is meant to have. Then send:

```text
You are on a Windows host. Run one test script and report its output. Change nothing else on this machine.

  $p = Join-Path $env:TEMP 's5-plugins.ps1'
  Invoke-WebRequest https://github.com/Graf3x/fleetcfg/releases/download/spike-m0/s5-plugins.ps1 -OutFile $p -UseBasicParsing
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File $p

It can take up to 20 minutes and prints one JSON object. If your command tool has a shorter limit, start it with Start-Process and poll for %LOCALAPPDATA%\fcfg-spike-s5\result.json once a minute. Reply with the JSON, complete and unedited, in a code block.
```

**Step 12. Record** in the S5 table:
- the shape from step 3;
- the answers to steps 4–6 and briefs D1–D4;
- `t3Processes` from `-Action show` on navistudio (step 1) and on lainskylake (brief D1 prints it): the name and path of the process M4 should time against in each mode;
- the F5 answer from step 7, as one sentence: "Desktop T3 on navistudio resolves `${NAME}` from `service.env`: yes / no", and the result of rows 5 and 6;
- the updater canary from step 8: the result, or "open, canary set on <date>";
- for each plugin command: exit code, seconds and first output lines;
- one full entry of `claude plugin list --json` and the full output of `codex plugin marketplace list`. M5's `check` and `match` are written against these exact formats.

**Pass.**
- Settings: you can state, for each of desktop mode and service mode, whether an `mcpServers` change reaches a new thread without a restart.
- `service.env`: you can state, for each mode, which of rows 1–4 first showed the new value.
- F5: you can state yes or no for "desktop T3 on navistudio resolves `${NAME}` from `service.env`", and yes or no for "it resolves `${NAME}` from the user environment after a relaunch".
- R5: the canary is set. Its result may still be open when M0 ends.
- Plugins: no command shows `TIMEOUT`; the second `plugin install` and the second `marketplace add` exit 0, or fail with a message that plainly says "already"; the final `plugin list --json` contains the plugin.

**What the results change.**
- If a settings change needs no restart, `t3: restart pending` is reported only for `service.env` changes, not for managed T3 settings (design decision 10 currently says both).
- F5, answer yes: every host uses `service.env` only, and M4 drops its desktop-mode branch.
- F5, answer no, and row 6 showed `three`: M4 takes the fallback branch from DECISIONS F5. On hosts where `t3 status --json` reports `service.installed: false`, fleetcfg also sets the exported names as user environment variables and reports `t3: restart pending`. Service-mode hosts keep using `service.env` only. The note on desktop-mode hosts says "quit and start T3 Code from the Start menu" (ruling R5), whatever the canary shows.
- F5, answer no, and rows 5 and 6 both failed: neither channel works. That is a design gap. Record it under "Design changes" in `docs/spikes.md` and raise it with the owner before M4.
- If a plugin command shows `TIMEOUT`, record its output. M5 then needs whatever flag or environment variable makes it non-interactive, or reports that item as `skipped`.
- If T3 dropped or rewrote the file-written entry in D3, record the before and after. M1's merge has to produce the form T3 keeps.

**Step 13. Commit.**

```powershell
git add docs/spikes.md
git commit -m "docs: record S5 T3 reload and plugin command results"
```

## Task 13 · Decide, update the design, remove the throwaway code

**Files**
- Modify: `docs/spikes.md` (the Decisions section)
- Modify: `docs/plans/2026-12-06-fleetcfg-design.md` (only where a result changes it)
- Delete: `spikes/`, `.github/workflows/spikes.yml`. Before deleting, copy `spikes/s5/s5-t3.ps1` to `local/` if the updater canary is still open; step 8 of Task 12 needs it once more.

**Step 1. Fill in the Decisions table** in `docs/spikes.md`. The rows there carry the same labels as the list below. Each result is one sentence, stated as a fact. The other plans mark what waits on these as `DEPENDS ON S<n>`.

| Decision | From | Options |
|---|---|---|
| `FCFG_EDGE_ADDR` | S1 | `<edge-addr>` and what kind of address it is, or empty (fence off) |
| What delivers a rotated key to a running app | S1 | nothing, `restart_app`, or `deploy_app` |
| Windowless approach on Windows | S2 | the manifest on one exe, or a WinExe twin |
| Does the task time limit kill child processes | S2 | yes or no, per host |
| Rename-swap of a running exe | S2 | works or not, per host |
| Workers start the task by themselves after a reboot | S2 | yes or no, per host |
| Containers reach the internal names unaided | S3 | yes, or the option they need |
| `linux-arm64` build needed now | S4 | no, or which host |
| `mcpServers` change needs a T3 restart | S5 | yes or no, per mode |
| `service.env` change needs a T3 restart | S5 | yes or no, per mode |
| Process whose start time means "T3 has restarted" (ruling O5) | S5 | name and path, per mode |
| Desktop T3 resolves `${NAME}` from `service.env` (ruling F5) | S5 | yes or no |
| Desktop T3 resolves `${NAME}` from the user environment after a relaunch (F5 fallback) | S5 | yes, yes without a relaunch, or no |
| An updater relaunch of desktop T3 keeps the old environment (ruling R5) | S5 | yes, no, or still open |
| Plugin commands are safe to run from a task | S5 | yes, or which need what |

**Step 2. Update the design** for each result that contradicts it, and only for those. The likely places: decision 5 and the hub's "Edge fence" bullet (S1), the "Rotation" bullet (S1), the Scheduling section's windowless sentence and the "killing the process tree" words (S2), the Containers section (S3), decision 10 and the `service.env` bullet (S5, including the F5 branch). Change the sentence, and add "(spike S<n>, see `docs/spikes.md`)" after it.

**Step 3. Confirm nothing is left behind.**

- Fleet: `list_apps` shows no `fcfg-echo`, `fcfg-probe-mini` or `fcfg-probe-nas` in the running state. Call `remove_app` for any that remain.
- Each Windows host: `Get-ScheduledTask -TaskName 'fcfg-spike*'` returns nothing, and `%LOCALAPPDATA%\fcfg-spike` and `%LOCALAPPDATA%\fcfg-spike-s5` are gone. On the workers, check with a one-line delegate.
- T3 on navistudio and lainskylake: `s5-t3.ps1 -Action show` lists no `fcfg-probe` server and no `FCFG_SPIKE` name, and `userEnvSet` is `false`. `updCanary` on navistudio may still be set (Task 12 step 8).

**Step 4. Remove the spike code and the prerelease.** The results live in `docs/spikes.md`; the code stays in git history.

```powershell
gh release delete spike-m0 --yes --cleanup-tag
git rm -r spikes .github/workflows/spikes.yml
pwsh -NoProfile -File eng/check-docs-addresses.ps1
git add docs/spikes.md docs/plans/2026-12-06-fleetcfg-design.md
git commit -m "docs: record M0 decisions and remove the spike code"
git push
```

**M0 is done when** `docs/spikes.md` has a result for every row of every table and a filled Decisions table, the design agrees with it, and `ci` is green on `main`. One row may stay open: the updater canary (R5), which waits for T3's next update and changes nothing in M4.

---

## Handoff to M1 and M2–M5

- **Solution file:** `fleetcfg.slnx`. It holds `src/Fleetcfg` and `tests/Fleetcfg.Tests` only. `src/Fleetcfg.Hub` is not scaffolded; M4 creates it.
- **Test commands.** At the root: `dotnet test`. One class: `dotnet test --project tests/Fleetcfg.Tests --filter-class "Fleetcfg.Tests.SnapshotCacheTests"`, or the same with `--filter "FullyQualifiedName~SnapshotCacheTests"`. The form `dotnet test tests/Fleetcfg.Tests …` fails on this SDK with "Specifying a directory for 'dotnet test' should be via '--project' or '--solution'".
- **What exists in `src/Fleetcfg`:** `BuildInfo.Version` (keep it; `--version`, the hub status and self-update all need the running version) and a small `Program.cs` that M1 replaces. Keep `--version` working when you replace it: both CI smoke tests call it.
- **Version.** It is set once, in `Directory.Build.props` (`0.0.0-dev`). `plan-m1.md` Task 0 also lists `<Version>0.1.0</Version>` in the csproj. Don't add it: one place, overridden at release time with `-p:Version=`.
- **M1 Task 0 should find nothing to add.** M0 already sets what it checks: `fleetcfg.slnx`, the `global.json` runner, `IsAotCompatible` and `JsonSerializerIsReflectionEnabledByDefault` in the agent project, the same JSON switch plus `<Using Include="Xunit" />` and `xunit.v3` 4.0.4 in the test project. M0 has three things Task 0 doesn't list, all to keep: `InternalsVisibleTo`, `IsTestProject`, and `Version` in `Directory.Build.props`.
- **CI:** `.github/workflows/ci.yml`, jobs `test`, `docs-addresses`, `aot-win-x64`, `aot-linux-x64`, artifacts `fleetcfg-win-x64` and `fleetcfg-linux-x64`. `test` runs on `ubuntu-latest` and `windows-latest` (ruling R4), so a test that only makes sense on one system needs an explicit skip on the other. Both AOT jobs publish to `out`. The AOT jobs have **no matrix, and there is no release job**:
  - `plan-m1.md` Task 18 appends a smoke step that uses `${{ matrix.rid }}`. Append it to both AOT jobs and write the RID out (`win-x64`, `linux-x64`). Its `shell: bash` works in both.
  - `plan-m2-m5.md` assumes an existing `release.yml` with a tag job. There is none (nothing is released before M2). M2 adds the tag trigger and a release job, in `ci.yml` or a new `release.yml` that reuses these build steps. Releases must pass `-p:Version=<x.y.z>` to `dotnet publish`, or the binary reports `0.0.0-dev`.
- **Local AOT builds on navistudio** need `C:\Program Files (x86)\Microsoft Visual Studio\Installer` on `PATH`.
- **Tar unpacking:** forge archives begin with a `pax_global_header` entry of type `GlobalExtendedAttributes`. Skip entries that are not files or directories before working out the single wrapper directory. Check that every entry you do write, directories included, lands inside the destination folder.
- **Addresses (F8):** `eng/check-docs-addresses.ps1` fails CI on a private IPv4 address under `docs/`. Real addresses live in the ignored `local/addresses.md`. The check does not cover `deploy/`: M4 should take `FCFG_EDGE_ADDR` from a Fleet key or leave it out of the committed `compose.yaml`, since it is an internal address too.
- **libssl:** on Linux, a missing `libssl3` ends the process at the first HTTPS call. It cannot be caught and reported as a failed step.
- **Restart-pending (O5):** `s5-t3.ps1 -Action show` lists the T3 processes with start times. `docs/spikes.md` records which one M4 times against in desktop mode and in service mode.
- **Desktop-mode hosts (F5):** a host is in desktop mode when `t3 status --json` reports `service.installed: false`. Task 12 step 7 decides whether M4 needs the user-variable branch.

## Design issues

All settled. The issues this plan raised in rounds 3 and 4 are ruled on in `DECISIONS.md`; this is where the plan follows each ruling.

| Ruling | Subject | Where this plan follows it |
|---|---|---|
| F1 | S4 runs only as Fleet containers; glibc is recorded for the image | Tasks 8 and 9 |
| F2 | Containers use their host's resolver; S3 verifies it on Linux | Task 8 step 4 |
| F3 | `debian:12-slim` needs libssl3 and CA certificates | Task 9 step 3 records what the bare image does |
| F4 | The hub is pinned to `mini` | Task 11 tests `host: mini` |
| F5 | Desktop-mode hosts may need user environment variables | Task 12 step 7 answers the question and tests the fallback |
| F6 | The `dotnet test --project` form | Handoff |
| F7 | M0 takes a day | "Owner actions" |
| F8 | No private addresses under `docs/` | Task 2 (the check), Task 3 steps 1–3 (the scrub), "Addresses" |
| R4 | CI tests on both systems | Task 2, job `test` |
| R5 | An updater relaunch may keep the old environment | Task 12 step 8 |

One point is new in round 5 and not yet ruled on:

**Task Scheduler does not kill the process tree on navistudio.** The design's Scheduling section says the task has `ExecutionTimeLimit=PT15M`, "with Task Scheduler killing the process tree". In the S2 run on navistudio (Windows build 26200) the limit ended the hung process, and the child it had started kept running, for both windowless variants. Task 10 repeats the measurement on the two workers. If they agree, the choices are:
- **(a) Change the sentence** to "Task Scheduler ends the agent's process". Children are then cleaned up only by the agent's own per-command timeouts, which cover every case except the agent itself hanging. No acceptance test needs more: M3's reads "a run forced to hang is killed and the next tick succeeds", and that held.
- **(b) Put the agent in a kill-on-close Job Object** when it starts, so that its children die with it however it ends. That is about 30 lines of P/Invoke in M2.

I recommend (a) for v1. One consequence for my own round-4 review of `plan-m2-m5.md`: finding N5 said the task's time limit "cleans up the rest". On Windows that is wrong. The systemd half (`KillMode=control-group`) stands.

## Review disposition

Findings from `review-opus-on-m0.md` (round 4), and what was done.

| # | Finding | Disposition |
|---|---|---|
| B1 | S2's "next tick recovers" check reports a false failure | **Fixed.** `s2-windows.ps1` sets `mode.txt` back to `ok` at 90 s, so one run hangs per variant. `nextTickRanAfterKill` is now "a normal run later than the hung run's start", which `IgnoreNew` makes equivalent to "after the kill". The extra 100 s wait is gone. Run end to end on navistudio: one hung run per variant, killed at the limit, next normal run 2 min 55 s after the hang began, `nextTickRanAfterKill: true`. |
| B2 | S5 doesn't test the F5 fallback | **Fixed.** Task 12 step 7 rows 5 and 6 set a user variable, with `service.env` cleared first, and read it before and after a Start-menu relaunch. They now run whatever the F5 answer is. `-Action remove` clears the variable. Decisions has the row. |
| N1 | The fake MCP server hangs every new session | **Fixed.** The one-liner ends with `exit 0`. |
| N2 | `s5-t3.ps1` rewrites the whole `settings.json` | **Fixed in the steps.** On navistudio the owner deletes the entry in T3's screen first, so the script rewrites nothing there. On lainskylake the text says what the rewrite does, and D3 compares parsed content, not hashes. |
| N3 | The S2 background run may not survive the delegate command | **Fixed.** `-Detach` starts the phase as a one-off scheduled task; the brief uses it. |
| N4 | The probe's tar code doesn't contain directory entries | **Fixed.** One containment check for files and directories. Handoff tells M2 the same. |
| N5 | CI never runs the unit tests on Windows | **Fixed** (also ruling R4). |
| N6 | `xunit.v3` isn't pinned | **Already fixed in round 4.** The test project file is given in full with version 4.0.4; there is no `dotnet add` step. |
| N7 | Decisions labels differ; the design-issues list is stale | **Fixed.** Both tables are generated from one list of labels. The design-issues list is now the table above. |

Found while fixing these, and also fixed: `s5-t3.ps1` could not overwrite an existing file under Windows PowerShell 5.1 (its atomic write passed `$null` where the API needs a null string), so `marker`, the second `env` and `add` would all have failed on a real host. Every action has now been run in both PowerShell editions against a throwaway T3 home.
