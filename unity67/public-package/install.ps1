# DinaoCoop 0.4.10 (Unity 6.7) - install / uninstall
# Unofficial fan mod for "Diplomacy is Not an Option". Not affiliated with the developers or the publisher of the game.
#
# Usage: Installieren.cmd / Deinstallieren.cmd (or Install.cmd / Uninstall.cmd), or
#   powershell -ExecutionPolicy Bypass -File install.ps1 [-Game "<game folder>"] [-Uninstall] [-Force] [-Lang de|en]
#
# This package contains no files of the game. The bridge DLLs the mod loader needs (BepInEx\interop) are built on
# your PC from your own game files (GameAssembly.dll and global-metadata.dat of the normal Steam version):
#   1. Cpp2IL (tools\cpp2il) reads them and writes stand-in DLLs ("dummy DLLs", type and member lists only)
#   2. InteropGen, fixptr and fixlayout (tools) build the bridge DLLs from these stand-ins
# Nothing is downloaded. Everything is written inside the game folder only; the stand-ins are deleted afterwards.
param([string]$Game = "", [switch]$Uninstall, [switch]$Force, [string]$Lang = "")
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$files = Join-Path $here "files"
$tools = Join-Path $here "tools"
# the game version this package was built for: Steam full version (default branch), build 27604689, Unity 6000.7.0f1
$expected = "73c89d0bdfc89863d8e674d12ed6be2488a047d8fcd72aa068e331238a762b0f"
$exeBase = "Diplomacy is Not an Option"
$exeName = "$exeBase.exe"
$metaRel = "${exeBase}_Data\il2cpp_data\Metadata\global-metadata.dat"
$backupName = "_vor-coop-0.4.0"
$workName = "_dinaocoop-work"
$ours = @("BepInEx", "dotnet", "winhttp.dll", "doorstop_config.ini")
# left in the game folder by older mods (BepInEx 5 / co-op 0.3.x): only moved into the backup, never installed
$oldOnly = @(".doorstop_version", "changelog.txt", "LIES-MICH.txt")
$toolFiles = @("InteropGen.exe", "InteropGen.dll", "InteropGen.runtimeconfig.json", "fixptr.exe", "fixptr.dll", "fixptr.runtimeconfig.json",
    "fixlayout.exe", "fixlayout.dll", "fixlayout.runtimeconfig.json", "hostfxr.dll", "interop-expected.sha256")
# Cpp2IL, built unchanged from commit 984832ed of pull request #636 (see LICENSES\THIRD-PARTY-NOTICES.txt); runs on .NET Framework 4.7.2+
$cpp2ilFiles = @("Cpp2IL.exe", "Cpp2IL.exe.config", "Cpp2IL.Core.dll", "LibCpp2IL.dll", "StableNameDotNet.dll", "WasmDisassembler.dll",
    "AsmResolver.dll", "AsmResolver.DotNet.dll", "AsmResolver.PE.dll", "AsmResolver.PE.File.dll", "AssetRipper.CIL.dll", "AssetRipper.Primitives.dll",
    "CommandLine.dll", "Disarm.dll", "Gee.External.Capstone.dll", "capstone.dll", "Iced.dll", "Microsoft.Bcl.HashCode.dll", "MonoMod.Backports.dll",
    "MonoMod.ILHelpers.dll", "Pastel.dll", "System.Buffers.dll", "System.Memory.dll", "System.Numerics.Vectors.dll", "System.Runtime.CompilerServices.Unsafe.dll")
# libraries the three tools need; they are taken from files\BepInEx\core
$coreDeps = @("AsmResolver.dll", "AsmResolver.DotNet.dll", "AsmResolver.PE.dll", "AsmResolver.PE.File.dll", "Iced.dll",
    "Il2CppInterop.Common.dll", "Il2CppInterop.Generator.dll", "Mono.Cecil.dll", "MonoMod.Backports.dll", "MonoMod.ILHelpers.dll")
# 0.4.9: install, update and uninstall touch only our own files. BepInEx\DinaoCoop-files.txt lists them, one per line:
#   D <folder>  a folder of the mod loader that is ours as a whole (other mods do not put files there)
#   F <file>    one file of ours (the co-op mod, the loader start files, BepInEx.cfg, our logs)
#   N <folder>  a folder this installer created (removed on uninstall, but only when it is empty)
# Other mods in BepInEx\plugins, BepInEx\patchers and their files in BepInEx\config are never moved or deleted.
$manifestRel = "BepInEx\DinaoCoop-files.txt"
$ownDirs = @("dotnet", "BepInEx\core", "BepInEx\interop", "BepInEx\unity-libs", "BepInEx\cache")
$newDirs = @("BepInEx", "BepInEx\plugins", "BepInEx\patchers", "BepInEx\config")
# 0.4.0 to 0.4.8 wrote no list; they installed the folders above and these files
$legacyFiles = @("winhttp.dll", "doorstop_config.ini", "BepInEx\config\BepInEx.cfg", "BepInEx\plugins\DinaoCoop.dll", "BepInEx\DinaoCoop-install.log")
# written while the game runs (the co-op mod, the update button, BepInEx itself); removed on uninstall
$runFiles = @("BepInEx\dinao_coop.log", "BepInEx\dinao_watchdog.log", "BepInEx\DinaoCoop-update-result.txt", "BepInEx\LogOutput.log", "BepInEx\ErrorLog.log")
$stubDlls = 150      # stand-in DLLs Cpp2IL writes for this game version
$unityStubDlls = 55  # of these, UnityEngine*.dll: input "unity-libs" of the generator
$interopDlls = 150

$de = $false
if ($Lang) { $de = ($Lang -eq "de") } else { try { $de = ((Get-UICulture).TwoLetterISOLanguageName -eq "de") } catch {} }
function Say([string]$DeText, [string]$EnText, [string]$Color = "") {
    $t = $EnText; if ($de) { $t = $DeText }
    if ($Color) { Write-Host $t -ForegroundColor $Color } else { Write-Host $t }
}

function Find-Game {
    $cands = @()
    $steam = $null
    foreach ($k in "HKCU:\Software\Valve\Steam", "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam") {
        try { $p = (Get-ItemProperty $k -ErrorAction Stop); if ($p.SteamPath) { $steam = $p.SteamPath } elseif ($p.InstallPath) { $steam = $p.InstallPath } } catch {}
        if ($steam) { break }
    }
    if ($steam) {
        $libs = @($steam)
        $vdf = Join-Path $steam "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            foreach ($m in [regex]::Matches((Get-Content $vdf -Raw), '"path"\s+"([^"]+)"')) { $libs += ($m.Groups[1].Value -replace '\\\\', '\') }
        }
        foreach ($l in $libs) { $cands += (Join-Path $l "steamapps\common\Diplomacy is Not an Option") }
    }
    $cands += (Get-Location).Path
    foreach ($c in $cands) { if (Test-Path (Join-Path $c $exeName)) { return $c } }
    return $null
}

# SHA-256 of a file. For a .NET DLL the 16 bytes of its module id (MVID) are set to zero first: the generator gives
# every DLL a new random id on each run, everything else is the same on every PC.
function Get-MaskedHash([string]$Path) {
    $d = [IO.File]::ReadAllBytes($Path)
    try {
        if ($d.Length -gt 512 -and $d[0] -eq 0x4D -and $d[1] -eq 0x5A) {
            $pe = [BitConverter]::ToInt32($d, 0x3C)
            $nsec = [int][BitConverter]::ToUInt16($d, $pe + 6)
            $optsz = [int][BitConverter]::ToUInt16($d, $pe + 20)
            $opt = $pe + 24
            $ddir = $opt + 112; if ([BitConverter]::ToUInt16($d, $opt) -eq 0x10B) { $ddir = $opt + 96 }
            $secs = New-Object System.Collections.ArrayList
            for ($i = 0; $i -lt $nsec; $i++) {
                $so = $opt + $optsz + 40 * $i
                [void]$secs.Add(@([long][BitConverter]::ToUInt32($d, $so + 12), [long][BitConverter]::ToUInt32($d, $so + 8),
                        [long][BitConverter]::ToUInt32($d, $so + 20), [long][BitConverter]::ToUInt32($d, $so + 16)))  # va, vsize, raw, rawsize
            }
            $toOff = {
                param([long]$rva)
                foreach ($s in $secs) { if ($rva -ge $s[0] -and $rva -lt ($s[0] + [Math]::Max($s[1], $s[3]))) { return [int]($s[2] + $rva - $s[0]) } }
                return -1
            }
            $cliRva = [long][BitConverter]::ToUInt32($d, $ddir + 14 * 8)
            if ($cliRva -gt 0) {
                $co = & $toOff $cliRva
                $mo = & $toOff ([long][BitConverter]::ToUInt32($d, $co + 8))
                $vlen = [BitConverter]::ToInt32($d, $mo + 12)
                $p = $mo + 16 + $vlen
                $nstreams = [int][BitConverter]::ToUInt16($d, $p + 2)
                $p += 4
                for ($i = 0; $i -lt $nstreams; $i++) {
                    $off = [BitConverter]::ToInt32($d, $p); $size = [BitConverter]::ToInt32($d, $p + 4)
                    $q = $p + 8; $e = $q; while ($d[$e] -ne 0) { $e++ }
                    $name = [Text.Encoding]::ASCII.GetString($d, $q, $e - $q)
                    $p = $q + ((($e - $q + 1) + 3) -band -4)
                    if ($name -eq "#GUID" -and $size -ge 16) { [Array]::Clear($d, $mo + $off, 16) }
                }
            }
        }
    } catch {}
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($d)) -replace "-", "").ToLower() } finally { $sha.Dispose() }
}

function Read-HashList([string]$Path) {
    $h = @{}
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        if ($line -match '^([0-9a-f]{64}) \*(.+)$') { $h[$Matches[2]] = $Matches[1] }
    }
    return $h
}

# runs one tool, appends its output to the log, returns @{ Code; Text }
function Invoke-Tool([string]$Exe, [string[]]$ToolArgs, [string]$Log, [string]$WorkDir = "") {
    $q = ($ToolArgs | ForEach-Object { if ($_ -like "--*") { $_ } else { '"' + $_ + '"' } }) -join " "
    $o = "$Log.out"; $e = "$Log.err"
    # working directory = the work folder, NOT the tool folder: with a <tool>.runtimeconfig.json in the current directory
    # the .NET host would not start the tool on the runtime that lies next to it
    if (-not $WorkDir) { $WorkDir = Split-Path -Parent (Split-Path -Parent $Exe) }
    $p = Start-Process -FilePath $Exe -ArgumentList $q -WorkingDirectory $WorkDir -NoNewWindow -Wait -PassThru -RedirectStandardOutput $o -RedirectStandardError $e
    $text = ""
    foreach ($f in $o, $e) { if (Test-Path $f) { $text += [IO.File]::ReadAllText($f); Remove-Item -Force $f } }
    [IO.File]::AppendAllText($Log, "=== " + (Split-Path -Leaf $Exe) + " " + $q + "`r`n" + $text + "`r`n=== exit " + $p.ExitCode + "`r`n")
    return @{ Code = $p.ExitCode; Text = $text }
}

# a path from our list must stay inside the game folder: no drive, no leading "\", no ".."
function Test-RelPath([string]$Rel) {
    return [bool]($Rel -and $Rel -notmatch ':' -and -not $Rel.StartsWith("\") -and -not $Rel.StartsWith("/") -and (($Rel -split '[\\/]') -notcontains '..'))
}

# our files of the installed version: from BepInEx\DinaoCoop-files.txt, or (0.4.0 to 0.4.8 wrote no list) the fixed list of these versions
function Read-OwnList([string]$GameDir) {
    $l = @{ D = @(); F = @(); N = @(); Legacy = $false }
    $m = Join-Path $GameDir $manifestRel
    if (Test-Path -LiteralPath $m -PathType Leaf) {
        foreach ($line in [IO.File]::ReadAllLines($m)) {
            if ($line -notmatch '^([DFN]) (.+)$') { continue }
            $k = $Matches[1]; $r = $Matches[2].Trim()
            if (-not (Test-RelPath $r)) { continue }
            # whole folders only from the fixed lists, so that a damaged list can never remove a folder of another mod
            if ($k -eq "D" -and $ownDirs -notcontains $r) { continue }
            if ($k -eq "N" -and $newDirs -notcontains $r) { continue }
            $l[$k] += $r
        }
    } else {
        $l.D = $ownDirs; $l.F = $legacyFiles; $l.N = $newDirs; $l.Legacy = $true
    }
    return $l
}

# removes the files of our list; files of other mods are not on it and stay where they are
function Remove-Own([string]$GameDir, $List, [string[]]$Extra) {
    foreach ($r in $List.D) {
        $p = Join-Path $GameDir $r
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force; Say "entfernt: $r" "removed: $r" }
    }
    foreach ($r in @($List.F) + @($Extra)) {
        if (-not (Test-RelPath $r)) { continue }
        $p = Join-Path $GameDir $r
        if (Test-Path -LiteralPath $p -PathType Leaf) { Remove-Item -LiteralPath $p -Force; Say "entfernt: $r" "removed: $r" }
    }
    # the co-op mod itself, wherever it lies under plugins: no second copy may stay
    $pl = Join-Path $GameDir "BepInEx\plugins"
    if (Test-Path -LiteralPath $pl -PathType Container) {
        foreach ($f in @(Get-ChildItem -LiteralPath $pl -Recurse -Force -File -Filter "DinaoCoop.dll")) {
            Remove-Item -LiteralPath $f.FullName -Force; Say "entfernt: $($f.FullName.Substring($GameDir.Length + 1))" "removed: $($f.FullName.Substring($GameDir.Length + 1))"
        }
    }
}

# folders this installer created: removed only when nothing else is in them (deepest first)
function Remove-EmptyNew([string]$GameDir, [string[]]$Dirs) {
    foreach ($r in @($Dirs | Sort-Object { $_.Length } -Descending)) {
        $p = Join-Path $GameDir $r
        if ((Test-Path -LiteralPath $p -PathType Container) -and @(Get-ChildItem -LiteralPath $p -Force).Count -eq 0) { Remove-Item -LiteralPath $p -Force }
    }
}

# moves the saved files back into the game folder. Where the player has put a file of the same name since the install,
# the player's file stays and the saved one stays in the backup. Returns how many saved items could not go back.
function Restore-Merge([string]$Src, [string]$Dst, [string]$Rel) {
    $left = 0
    foreach ($i in @(Get-ChildItem -LiteralPath $Src -Force)) {
        $t = Join-Path $Dst $i.Name
        $r = $i.Name; if ($Rel) { $r = "$Rel\$($i.Name)" }
        if (-not (Test-Path -LiteralPath $t)) {
            Move-Item -LiteralPath $i.FullName $t; Say "zurück: $r" "restored: $r"
        } elseif ($i.PSIsContainer -and (Test-Path -LiteralPath $t -PathType Container)) {
            $left += Restore-Merge $i.FullName $t $r
            if (@(Get-ChildItem -LiteralPath $i.FullName -Force).Count -eq 0) { Remove-Item -LiteralPath $i.FullName -Force }
        } else { $left++; Say "nicht zurück (dort liegt schon eine Datei): $r" "not restored (a file is already there): $r" Yellow }
    }
    return $left
}

if (-not $Game) { $Game = Find-Game }
if (-not $Game -or -not (Test-Path (Join-Path $Game $exeName))) {
    Say "Spielordner nicht gefunden. Aufruf mit -Game `"<Ordner mit $exeName>`"." "Game folder not found. Call with -Game `"<folder with $exeName>`"." Red
    exit 2
}
$Game = (Resolve-Path $Game).Path.TrimEnd("\")
Say "Spielordner: $Game" "Game folder: $Game"
$backup = Join-Path $Game $backupName
$work = Join-Path $Game $workName

$running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -and $_.Path.StartsWith($Game + "\", [StringComparison]::OrdinalIgnoreCase) } catch { $false } })
if ($running.Count -gt 0) {
    Say "Das Spiel läuft noch. Bitte erst beenden. Nichts wurde geändert." "The game is still running. Please close it first. Nothing was changed." Red
    exit 10
}

if ($Uninstall) {
    if (Test-Path $work) { Remove-Item -Recurse -Force $work }
    $old = Join-Path $Game "DinaoCoop-install-fehler.log"; if (Test-Path $old) { Remove-Item -Force $old }
    # 0.4.8: the folder of the in-game update (downloaded package, helper script)
    $upd = Join-Path $Game "_dinaocoop-update"; if (Test-Path $upd) { Remove-Item -Recurse -Force $upd -ErrorAction SilentlyContinue }
    if (-not (Test-Path $backup)) {
        Say "Co-op 0.4.10 ist hier nicht installiert (kein Ordner $backupName). Nichts geändert." "Co-op 0.4.10 is not installed here (no folder $backupName). Nothing changed." Yellow
        exit 0
    }
    # 0.4.9: only our files go; other mods (also ones added after the install) stay in BepInEx
    $own = Read-OwnList $Game
    Remove-Own $Game $own $runFiles
    Remove-EmptyNew $Game $own.N
    $left = Restore-Merge $backup $Game ""
    if ($left -eq 0) { Remove-Item -Force -Recurse $backup }
    else {
        $rest = Join-Path $Game "$backupName-rest"
        if (Test-Path $rest) { $rest = "$rest-" + (Get-Date -Format "yyyyMMdd-HHmmss") }
        Move-Item -LiteralPath $backup $rest
        Say "$left gesicherte Dateien blieben in $(Split-Path -Leaf $rest) (am selben Platz liegt jetzt eine neuere Datei)." "$left saved files stayed in $(Split-Path -Leaf $rest) (a newer file is now at the same place)." Yellow
    }
    Say "Co-op 0.4.10 deinstalliert. Das Spiel ist wieder wie vorher; andere Mods sind geblieben." "Co-op 0.4.10 uninstalled. The game is as it was before; other mods have stayed." Green
    exit 0
}

$ga = Join-Path $Game "GameAssembly.dll"
if (-not (Test-Path $ga)) {
    Say "Keine GameAssembly.dll: das ist nicht die neue Spielversion (Unity 6.7). Bitte das Spiel in Steam aktualisieren. Abbruch." "No GameAssembly.dll: this is not the new game version (Unity 6.7). Please update the game in Steam. Stopped." Red
    exit 3
}
$h = (Get-FileHash -Algorithm SHA256 $ga).Hash.ToLower()
if ($h -ne $expected -and -not $Force) {
    Say "Die Spielversion passt nicht zu diesem Paket (GameAssembly.dll $h)." "The game version does not match this package (GameAssembly.dll $h)." Red
    Say "Gebaut für: Steam-Vollversion, Build 27604689. Nach einem Spiel-Update braucht es ein neues Paket." "Built for: Steam full version, build 27604689. After a game update a new package is needed."
    Say "Nichts wurde geändert." "Nothing was changed."
    exit 4
}
if (-not (Test-Path (Join-Path $Game $metaRel))) {
    Say "Spieldatei fehlt: $metaRel. Bitte in Steam die Spieldateien überprüfen lassen. Nichts wurde geändert." "Game file missing: $metaRel. Please let Steam verify the game files. Nothing was changed." Red
    exit 3
}
foreach ($n in $ours) { if (-not (Test-Path (Join-Path $files $n))) { Say "Paket unvollständig: files\$n fehlt." "Package incomplete: files\$n is missing." Red; exit 5 } }
foreach ($n in $toolFiles) { if (-not (Test-Path (Join-Path $tools $n))) { Say "Paket unvollständig: tools\$n fehlt." "Package incomplete: tools\$n is missing." Red; exit 5 } }
foreach ($n in $cpp2ilFiles) { if (-not (Test-Path (Join-Path $tools "cpp2il\$n"))) { Say "Paket unvollständig: tools\cpp2il\$n fehlt." "Package incomplete: tools\cpp2il\$n is missing." Red; exit 5 } }
foreach ($n in $coreDeps) { if (-not (Test-Path (Join-Path $files "BepInEx\core\$n"))) { Say "Paket unvollständig: files\BepInEx\core\$n fehlt." "Package incomplete: files\BepInEx\core\$n is missing." Red; exit 5 } }

# Cpp2IL runs on the .NET Framework that comes with Windows; it needs 4.7.2 or newer (Windows 10 since 1803 and Windows 11 have it)
$fw = 0
try { $fw = [int](Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" -ErrorAction Stop).Release } catch {}
if ($fw -lt 461808) {
    Say ".NET Framework 4.7.2 oder neuer fehlt (gefunden: $fw). Es ist in Windows 10 und 11 enthalten; bitte Windows aktualisieren. Nichts wurde geändert." ".NET Framework 4.7.2 or newer is missing (found: $fw). It comes with Windows 10 and 11; please update Windows. Nothing was changed." Red
    exit 11
}

# --- 1. build the bridge DLLs in a work folder inside the game folder; the game itself is not changed yet ---
$sw = [Diagnostics.Stopwatch]::StartNew()
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
$run = Join-Path $work "run"; $stub = Join-Path $work "stubs"; $ul = Join-Path $work "unity-libs"; $out = Join-Path $work "interop"
$tmp = Join-Path $work "tmp"; $log = Join-Path $work "install.log"
foreach ($d in $run, $stub, $ul, $out, $tmp) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
function Stop-Failed([string]$DeText, [string]$EnText, [int]$Code) {
    Say $DeText $EnText Red
    $keep = Join-Path $Game "DinaoCoop-install-fehler.log"
    if (Test-Path $log) { Copy-Item -Force $log $keep; Say "Protokoll: $keep" "Log: $keep" }
    Remove-Item -Recurse -Force $work
    Say "Das Spiel wurde nicht verändert." "The game was not changed."
    exit $Code
}
[IO.File]::WriteAllText($log, "DinaoCoop 0.4.10 install log`r`n")

Say "Schritt 1 von 4: Cpp2IL liest deine Spieldateien (dauert etwa eine Minute) ..." "Step 1 of 4: Cpp2IL reads your game files (takes about a minute) ..."
$oldEnv = @{ NO_COLOR = $env:NO_COLOR; TEMP = $env:TEMP; TMP = $env:TMP }
$env:NO_COLOR = "1"; $env:TEMP = $tmp; $env:TMP = $tmp
try {
    $r = Invoke-Tool (Join-Path $tools "cpp2il\Cpp2IL.exe") @("--game-path", $Game, "--exe-name", $exeBase, "--use-processor", "attributeanalyzer",
        "--output-as", "dummydll", "--output-to", $stub) $log $work
} finally { foreach ($k in $oldEnv.Keys) { Set-Item "env:$k" -Value $oldEnv[$k] -ErrorAction SilentlyContinue; if ($null -eq $oldEnv[$k]) { Remove-Item "env:$k" -ErrorAction SilentlyContinue } } }
$nStub = @(Get-ChildItem $stub -Filter *.dll -File).Count
$nUnity = @(Get-ChildItem $stub -Filter "UnityEngine*.dll" -File).Count
if ($r.Code -ne 0 -or $nStub -ne $stubDlls -or $nUnity -ne $unityStubDlls) {
    Stop-Failed "Schritt 1 von 4 (Cpp2IL) ist fehlgeschlagen ($nStub DLLs, erwartet $stubDlls)." "Step 1 of 4 (Cpp2IL) failed ($nStub DLLs, expected $stubDlls)." 8
}
Copy-Item -Recurse -Force (Join-Path $files "dotnet\*") $run
foreach ($n in $coreDeps) { Copy-Item -Force (Join-Path $files "BepInEx\core\$n") $run }
foreach ($n in $toolFiles) { if ($n -notlike "*.sha256") { Copy-Item -Force (Join-Path $tools $n) $run } }
Copy-Item -Force (Join-Path $stub "UnityEngine*.dll") $ul

Say "Schritt 2 bis 4: Brücken-DLLs bauen (dauert etwa eine Minute) ..." "Steps 2 to 4: building the bridge DLLs (takes about a minute) ..."
$r = Invoke-Tool (Join-Path $run "InteropGen.exe") @($stub, $ul, $ga, $out) $log
if ($r.Code -ne 0 -or $r.Text -notmatch "done in \d+ s, $interopDlls dlls") { Stop-Failed "Schritt 2 von 4 (Generator) ist fehlgeschlagen." "Step 2 of 4 (generator) failed." 8 }
$r = Invoke-Tool (Join-Path $run "fixptr.exe") @($out) $log
if ($r.Code -ne 0 -or $r.Text -notmatch "TOTAL fixed \d+") { Stop-Failed "Schritt 3 von 4 (Zeiger-Korrektur) ist fehlgeschlagen." "Step 3 of 4 (pointer fix) failed." 8 }
$r = Invoke-Tool (Join-Path $run "fixlayout.exe") @($out, $stub) $log
if ($r.Code -ne 0 -or $r.Text -notmatch "TOTAL fixed \d+") { Stop-Failed "Schritt 4 von 4 (Struktur-Korrektur) ist fehlgeschlagen." "Step 4 of 4 (layout fix) failed." 8 }

# --- 2. check the result ---
$r = Invoke-Tool (Join-Path $run "fixptr.exe") @($out, "checkonly") $log
if ($r.Code -ne 0 -or $r.Text -notmatch "TOTAL fixed 0 ") { Stop-Failed "Prüfung der Zeiger-Korrektur ist fehlgeschlagen." "The check of the pointer fix failed." 9 }
$r = Invoke-Tool (Join-Path $run "fixlayout.exe") @($out, $stub, "checkonly") $log
if ($r.Code -ne 0 -or $r.Text -notmatch "TOTAL would fix 0,") { Stop-Failed "Prüfung der Struktur-Korrektur ist fehlgeschlagen." "The check of the layout fix failed." 9 }
$exp = Read-HashList (Join-Path $tools "interop-expected.sha256")
$same = 0; $diff = @()
foreach ($n in $exp.Keys) {
    $p = Join-Path $out $n
    if ((Test-Path $p) -and ((Get-MaskedHash $p) -eq $exp[$n])) { $same++ } else { $diff += $n }
}
$extra = @(Get-ChildItem $out -File | Where-Object { -not $exp.ContainsKey($_.Name) })
[IO.File]::AppendAllText($log, "=== result check: $same of $($exp.Count) files equal to the tested set; different: " + ($diff -join ", ") + "; extra: " + (($extra | ForEach-Object { $_.Name }) -join ", ") + "`r`n")
if (($diff.Count -gt 0 -or $extra.Count -gt 0) -and -not $Force) {
    Say "Die gebauten Brücken-DLLs weichen von der getesteten Fassung ab ($($diff.Count) anders, $($extra.Count) zusätzlich)." "The built bridge DLLs differ from the tested set ($($diff.Count) different, $($extra.Count) extra)." Red
    $diff | Select-Object -First 10 | ForEach-Object { Write-Host "  $_" }
    Stop-Failed "Abbruch, damit kein ungetesteter Stand installiert wird." "Stopped, so that no untested state gets installed." 9
}
Say "Brücken-DLLs gebaut und geprüft: $same von $($exp.Count) gleich der getesteten Fassung ($([int]$sw.Elapsed.TotalSeconds) s)." "Bridge DLLs built and checked: $same of $($exp.Count) equal to the tested set ($([int]$sw.Elapsed.TotalSeconds) s)."

# --- 3. install ---
# 0.4.9: only our own files are written over or removed. Other mods in BepInEx\plugins, BepInEx\patchers and
# their files in BepInEx\config stay where they are, on the first install and on every update.
$filesFull = (Get-Item -LiteralPath $files).FullName.TrimEnd("\")
$pkgFiles = @(Get-ChildItem -LiteralPath $filesFull -Recurse -Force -File | ForEach-Object { $_.FullName.Substring($filesFull.Length + 1) })
$inOwnDir = { param([string]$r) foreach ($d in $ownDirs) { if ($r.StartsWith($d + "\", [StringComparison]::OrdinalIgnoreCase)) { return $true } }; return $false }
$pkgSingle = @($pkgFiles | Where-Object { -not (& $inOwnDir $_) })   # winhttp.dll, doorstop_config.ini, BepInEx.cfg, DinaoCoop.dll
$oldN = @()
if (-not (Test-Path $backup)) {
    # first install. The backup folder is also the "installed" marker, so it is created even when there is nothing to save
    New-Item -ItemType Directory -Path $backup | Out-Null
    $core = Join-Path $Game "BepInEx\core"
    if ((Test-Path $core) -and -not (Test-Path (Join-Path $core "BepInEx.Unity.IL2CPP.dll"))) {
        # an older mod loader (BepInEx 5 of the co-op 0.3.x mod for the old game version): neither it nor its mods can
        # run on this game version, so it is saved as a whole, as before 0.4.9
        foreach ($n in $ours + $oldOnly) {
            $p = Join-Path $Game $n
            if (Test-Path $p) { Move-Item $p (Join-Path $backup $n); Say "gesichert: $n -> $backupName\$n" "saved: $n -> $backupName\$n" }
        }
    } else {
        # save only what this install writes over (a mod loader of the player, its logs, old files of 0.3.x)
        $save = @($ownDirs) + $pkgSingle + @("BepInEx\LogOutput.log", "BepInEx\ErrorLog.log") + $oldOnly
        $pl = Join-Path $Game "BepInEx\plugins"
        if (Test-Path $pl -PathType Container) {
            $save += @(Get-ChildItem -LiteralPath $pl -Recurse -Force -File -Filter "DinaoCoop.dll" | ForEach-Object { $_.FullName.Substring($Game.Length + 1) })
        }
        foreach ($r in @($save | Sort-Object -Unique)) {
            $p = Join-Path $Game $r
            if (-not (Test-Path -LiteralPath $p)) { continue }
            $t = Join-Path $backup $r
            $td = Split-Path -Parent $t; if (-not (Test-Path $td)) { New-Item -ItemType Directory -Path $td -Force | Out-Null }
            Move-Item -LiteralPath $p $t
            Say "gesichert: $r -> $backupName\$r" "saved: $r -> $backupName\$r"
        }
        # left by an install whose backup folder was deleted by hand: ours, not worth saving
        foreach ($r in "BepInEx\DinaoCoop-install.log", $manifestRel) { $p = Join-Path $Game $r; if (Test-Path $p) { Remove-Item -Force $p } }
    }
} else {
    # reinstall / update (also from 0.4.0 to 0.4.8): remove the files of the installed version, keep the backup and the logs
    $prev = Read-OwnList $Game
    Remove-Own $Game $prev @()
    $oldN = @($prev.N)
}
# folders that are not there now are created by this install (or by the mod loader later): removed on uninstall when empty
$created = @($newDirs | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Game $_) -PathType Container) })
foreach ($r in $pkgFiles) {
    $t = Join-Path $Game $r
    $td = Split-Path -Parent $t; if (-not (Test-Path -LiteralPath $td)) { New-Item -ItemType Directory -Path $td -Force | Out-Null }
    # BepInEx.cfg holds UpdateInteropAssemblies = false (the bridge DLLs come from this installer): always ours
    Copy-Item -LiteralPath (Join-Path $filesFull $r) $t -Force
}
Move-Item $out (Join-Path $Game "BepInEx\interop")
Copy-Item -Force $log (Join-Path $Game "BepInEx\DinaoCoop-install.log")
$ml = @("# DinaoCoop 0.4.10: the files of the co-op mod in this game folder. install.ps1 reads this list on update and uninstall.",
    "# D = folder of the mod loader (ours as a whole), F = file, N = folder created by the install (removed when empty)")
$ml += @($ownDirs | ForEach-Object { "D $_" })
$ml += @($pkgSingle + @("BepInEx\DinaoCoop-install.log", $manifestRel) | ForEach-Object { "F $_" })
$ml += @(@($oldN) + $created | Sort-Object -Unique | ForEach-Object { "N $_" })
[IO.File]::WriteAllLines((Join-Path $Game $manifestRel), [string[]]$ml)
Remove-Item -Recurse -Force $work
$old = Join-Path $Game "DinaoCoop-install-fehler.log"; if (Test-Path $old) { Remove-Item -Force $old }
Say "Co-op 0.4.10 installiert. Andere Mods in BepInEx wurden nicht verändert." "Co-op 0.4.10 installed. Other mods in BepInEx were not changed." Green
Say "Deinstallieren: Deinstallieren.cmd (stellt den alten Stand aus $backupName wieder her)." "Uninstall: Uninstall.cmd (restores the previous state from $backupName)."
exit 0
