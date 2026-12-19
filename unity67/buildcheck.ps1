# buildcheck.ps1 (0.4.0 port). Builds a private copy of Coop\ so several chats can check at the same time without
# locking each other's obj\ folder. Never starts the game, never writes into the test copies.
# Usage: powershell -File D:\coop-test\src\dinao-coop-u67\buildcheck.ps1 -Name helperA [-Files Mirror.cs,Vfx.cs]
# Output: unique errors (only for -Files if given), then "ERRORS <file>: n" per file and "TOTAL n".
param([Parameter(Mandatory)] [string]$Name, [string[]]$Files)
$ErrorActionPreference = 'Stop'
if ($Files) { $Files = @($Files | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) } # -File passes "a.cs,b.cs" as one string
$src = Join-Path $PSScriptRoot 'Coop'
$dst = Join-Path $PSScriptRoot "_check\$Name\Coop"
New-Item -ItemType Directory -Force $dst | Out-Null
robocopy $src $dst *.cs *.csproj /MIR /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
$log = & dotnet build (Join-Path $dst 'DinaoCoop.csproj') -c Release 2>&1 | Out-String
$errs = [regex]::Matches($log, '([A-Za-z0-9_]+\.cs)\((\d+),(\d+)\): error (CS\d+): ([^\[\r\n]*)') |
    ForEach-Object { [pscustomobject]@{ File = $_.Groups[1].Value; Line = [int]$_.Groups[2].Value; Text = $_.Value.Trim() } } |
    Sort-Object Text -Unique
if ($Files) { $errs = $errs | Where-Object { $Files -contains $_.File } }
$errs | Sort-Object File, Line | ForEach-Object { $_.Text }
$errs | Group-Object File | Sort-Object Count -Descending | ForEach-Object { "ERRORS $($_.Name): $($_.Count)" }
"TOTAL $(@($errs).Count)"
if ($log -match 'Build succeeded') { 'BUILD OK' }
