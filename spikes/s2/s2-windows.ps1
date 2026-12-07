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
