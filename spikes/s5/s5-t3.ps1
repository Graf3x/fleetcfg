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
