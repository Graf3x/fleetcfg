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
