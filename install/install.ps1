& {
    $ErrorActionPreference = 'Stop'
    $installHome = if ($env:FCFG_HOME) { $env:FCFG_HOME } else { $HOME }
    $base = if ($env:FCFG_RELEASE_BASE) { $env:FCFG_RELEASE_BASE } else {
        'https://github.com/Graf3x/fleetcfg/releases/latest/download'
    }
    $state = Join-Path $installHome '.fleetcfg'
    $bin = Join-Path $state 'bin'
    [IO.Directory]::CreateDirectory($bin) | Out-Null
    $work = Join-Path $bin ('.install-' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($work) | Out-Null
    $asset = 'fleetcfg-win-x64.exe'
    $exe = Join-Path $bin 'fleetcfg.exe'
    $prev = Join-Path $bin 'fleetcfg.prev.exe'
    $lock = $null
    try {
        $until = [DateTime]::UtcNow.AddSeconds(30)
        while ($null -eq $lock) {
            try {
                $lock = [IO.File]::Open((Join-Path $state 'run.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
            } catch [IO.IOException] {
                if ([DateTime]::UtcNow -ge $until) { throw }
                Start-Sleep -Milliseconds 200
            }
        }
        if (![IO.File]::Exists($exe) -and [IO.File]::Exists($prev)) {
            [IO.File]::Copy($prev, (Join-Path $work $asset))
            [IO.File]::Move((Join-Path $work $asset), $exe)
        } else {
            foreach ($name in @('SHA256SUMS', $asset)) {
                $target = Join-Path $work $name
                if ([IO.Path]::IsPathRooted($base)) {
                    [IO.File]::Copy((Join-Path $base $name), $target)
                } elseif ($base -match '^https://') {
                    Invoke-WebRequest -UseBasicParsing -Uri ($base.TrimEnd('/') + '/' + $name) -OutFile $target -TimeoutSec 60
                } else { throw 'FCFG_RELEASE_BASE must be an absolute directory or HTTPS URL' }
            }
            $pattern = '^([0-9a-fA-F]{64}) [ *]' + [regex]::Escape($asset) + '$'
            $entries = @(Select-String -LiteralPath (Join-Path $work 'SHA256SUMS') -Pattern $pattern -CaseSensitive)
            $new = Join-Path $work $asset
            $algorithm = [Security.Cryptography.SHA256]::Create()
            $stream = [IO.File]::OpenRead($new)
            try { $digest = [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
            finally { $stream.Dispose(); $algorithm.Dispose() }
            if ($entries.Count -ne 1 -or $digest -ne $entries[0].Matches[0].Groups[1].Value) {
                throw "Checksum verification failed for $asset"
            }
            if ([IO.File]::Exists($exe)) {
                [IO.File]::Replace($new, $exe, $prev)
            } else { [IO.File]::Move($new, $exe) }
        }
    } finally {
        if ($null -ne $lock) { $lock.Dispose() }
        foreach ($name in @($asset, 'SHA256SUMS')) {
            [IO.File]::Delete((Join-Path $work $name))
        }
        [IO.Directory]::Delete($work)
    }
    & $exe install
    if ($LASTEXITCODE -ne 0) { throw "fleetcfg install exited $LASTEXITCODE" }
    & $exe run
    if ($LASTEXITCODE -ne 0) { throw "fleetcfg run exited $LASTEXITCODE" }
}
