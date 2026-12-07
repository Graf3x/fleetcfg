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
