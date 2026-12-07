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
