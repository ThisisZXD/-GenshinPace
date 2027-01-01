<#
.SYNOPSIS
  Builds GenshinPace v22-clean from source and produces a release folder.

.DESCRIPTION
  Requirements:
    - Windows 10/11 x64
    - PowerShell 5.1+
    - Zig 0.14.1 (run scripts\Get-Zig.ps1 or pass -ZigPath)
    - .NET Framework 4.8 csc.exe (built into Windows 10/11)

  Output goes to .\dist by default. Pass -Package to also create a zip under .\release.
#>
[CmdletBinding()]
param(
    [string]$ZigPath = '',
    [string]$OutDir = 'dist',
    [switch]$Package,
    [switch]$SkipShell,
    [switch]$BuildTests
)

$ErrorActionPreference = 'Stop'
$Root = $PSScriptRoot
Set-Location -LiteralPath $Root

function Write-Step([string]$Message) {
    Write-Host ''
    Write-Host "=== $Message ==="
}

function Resolve-Zig([string]$Requested) {
    $candidates = @()
    if ($Requested) { $candidates += $Requested }
    if ($env:ZIG_PATH) { $candidates += $env:ZIG_PATH }
    $candidates += (Join-Path $Root 'tools\zig\zig.exe')
    $cmd = Get-Command zig -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    foreach ($c in $candidates) {
        if (-not $c) { continue }
        $p = if (Test-Path -LiteralPath $c -PathType Leaf) { (Resolve-Path -LiteralPath $c).Path } else { $null }
        if (-not $p) { continue }
        $ver = & $p version 2>$null
        if ($ver -eq '0.14.1') { return $p }
        throw "Found zig at $p but version is '$ver'; this repository pins Zig 0.14.1. Run scripts\Get-Zig.ps1 or pass -ZigPath."
    }
    throw "Zig 0.14.1 not found. Run .\scripts\Get-Zig.ps1 or pass -ZigPath <path-to-zig.exe>."
}

function Invoke-Tool {
    param([string]$Exe, [string[]]$Arguments)
    Write-Host "> $Exe $($Arguments -join ' ')"
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code ${LASTEXITCODE}: $Exe" }
}

$zig = Resolve-Zig $ZigPath
Write-Host "Using Zig: $zig"
$Version = (Get-Content -LiteralPath (Join-Path $Root 'VERSION') -Raw).Trim()

$OutDirFull = if ([System.IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $Root $OutDir }
$BuildDir = Join-Path $Root 'build\obj'
if (Test-Path -LiteralPath $OutDirFull) {
    $resolvedOut = (Resolve-Path -LiteralPath $OutDirFull).Path
    if (-not $resolvedOut.StartsWith($Root, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean OutDir outside repository: $resolvedOut"
    }
    Remove-Item -LiteralPath $OutDirFull -Recurse -Force
}
New-Item -ItemType Directory -Path $OutDirFull, $BuildDir -Force | Out-Null

$CommonZig = @('c++', '-target', 'x86_64-windows-gnu', '-O2')

Write-Step 'Building MinHook (pinned third_party/minhook)'
$Mh = Join-Path $Root 'third_party\minhook'
$MhInc = Join-Path $Mh 'include'
$MhSrc = Join-Path $Mh 'src'
$MhHde = Join-Path $Mh 'src\hde'
$mhObjs = @()
foreach ($rel in @('src\buffer.c', 'src\hook.c', 'src\trampoline.c', 'src\hde\hde64.c')) {
    $in = Join-Path $Mh $rel
    $obj = Join-Path $BuildDir ([System.IO.Path]::GetFileNameWithoutExtension($in) + '.o')
    Invoke-Tool $zig @('cc', '-target', 'x86_64-windows-gnu', '-O2', '-I', $MhInc, '-I', $MhSrc, '-I', $MhHde, '-c', $in, '-o', $obj)
    $mhObjs += $obj
}

Write-Step 'Building GenshinPace.dll (Present pacer + optional hooks)'
$paceObj = Join-Path $BuildDir 'pace.o'
$paceCompileArgs = @('c++', '-target', 'x86_64-windows-gnu', '-O2', '-std=c++17', '-fms-extensions', '-I', $MhInc, '-c', (Join-Path $Root 'src\pace.cpp'), '-o', $paceObj)
Invoke-Tool $zig $paceCompileArgs
$paceDll = Join-Path $OutDirFull 'GenshinPace.dll'
$paceLinkArgs = @('c++', '-target', 'x86_64-windows-gnu', '-shared', '-o', $paceDll, $paceObj) + $mhObjs + @('-ld3d11', '-ldxgi', '-luser32', '-lgdi32', '-lwinmm', '-static')
Invoke-Tool $zig $paceLinkArgs

Write-Step 'Building GenshinPaceLauncher.exe'
$launcherExe = Join-Path $OutDirFull 'GenshinPaceLauncher.exe'
Invoke-Tool $zig (@('c++', '-target', 'x86_64-windows-gnu', '-O2', '-std=c++17', '-municode', '-static', '-s', '-o', $launcherExe, (Join-Path $Root 'src\launcher.cpp'), '-luser32', '-lshell32', '-ladvapi32'))

Write-Step 'Building MacroBoost.exe'
$macroExe = Join-Path $OutDirFull 'MacroBoost.exe'
Invoke-Tool $zig (@('c++', '-target', 'x86_64-windows-gnu', '-O2', '-std=c++17', '-municode', '-static', '-s', '-o', $macroExe, (Join-Path $Root 'src\macroblaunch.cpp'), '-luser32', '-lshell32', '-ladvapi32'))

if (-not $SkipShell) {
    Write-Step 'Building GenshinPaceShell.exe (.NET Framework 4.8)'
    $cscCandidates = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
    )
    $csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $csc) { throw '.NET Framework 4.x csc.exe not found (Windows 10/11 normally includes it).' }
    $shellName = -join @([char]0x4E5D, [char]0x91CD, [char]0x971C, [char]0x661F, [char]0x2D, [char]0x5E27, [char]0x7387, [char]0x9501, [char]0x5B9A, [char]0x2E, [char]0x65, [char]0x78, [char]0x65)
    $shellExe = Join-Path $OutDirFull $shellName
    Invoke-Tool $csc @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
        '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        "/out:$shellExe", (Join-Path $Root 'src\GenshinPaceOps.cs'), (Join-Path $Root 'src\GenshinPaceShell.cs'))

    Write-Step 'Building GenshinPaceCleaner.exe (.NET Framework 4.8)'
    $cleanerExe = Join-Path $OutDirFull 'GenshinPaceCleaner.exe'
    Invoke-Tool $csc @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
        '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        "/out:$cleanerExe", (Join-Path $Root 'src\GenshinPaceOps.cs'), (Join-Path $Root 'src\GenshinPaceCleaner.cs'))
}

if ($BuildTests) {
    Write-Step 'Building diagnostic test harness'
    $testsOut = Join-Path $BuildDir 'tests'
    New-Item -ItemType Directory -Path $testsOut -Force | Out-Null
    Invoke-Tool $zig @('c++', '-target', 'x86_64-windows-gnu', '-O2', '-o', (Join-Path $testsOut 'pace_test.exe'), (Join-Path $Root 'tests\pace_test.cpp'), '-ld3d11', '-ldxgi', '-luser32', '-lgdi32', '-static')
}

Write-Step 'Cleaning non-release build sidecars'
Get-ChildItem -LiteralPath $OutDirFull -File | Where-Object { $_.Extension -eq '.pdb' -or $_.Extension -eq '.lib' } | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Step 'Copying runtime configs and documentation'
Copy-Item -Path (Join-Path $Root 'configs\*') -Destination $OutDirFull -Force
$fufuSrc = Join-Path $Root 'fufu-plugin'
if (Test-Path -LiteralPath $fufuSrc) {
    $fufuOut = Join-Path $OutDirFull 'FufuPlugin\GenshinPace'
    New-Item -ItemType Directory -Path $fufuOut -Force | Out-Null
    Copy-Item -LiteralPath $paceDll -Destination (Join-Path $fufuOut 'GenshinPace.dll') -Force
    Copy-Item -LiteralPath (Join-Path $fufuSrc 'GenshinPace\config.ini') -Destination (Join-Path $fufuOut 'config.ini') -Force
    Copy-Item -LiteralPath (Join-Path $fufuSrc 'README.md') -Destination (Join-Path $OutDirFull 'FufuPlugin\README.md') -Force
}
foreach ($doc in @('LICENSE', 'THIRD_PARTY_NOTICES.md', 'README.md')) {
    $srcDoc = Join-Path $Root $doc
    if (Test-Path -LiteralPath $srcDoc) { Copy-Item -LiteralPath $srcDoc -Destination $OutDirFull -Force }
}
$usage = Join-Path $Root 'docs\USAGE.zh-CN.txt'
$usageName = -join @([char]0x4F7F, [char]0x7528, [char]0x8BF4, [char]0x660E, [char]0x2E, [char]0x74, [char]0x78, [char]0x74)
if (Test-Path -LiteralPath $usage) { Copy-Item -LiteralPath $usage -Destination (Join-Path $OutDirFull $usageName) -Force }
$cleanerUsage = Join-Path $Root 'docs\CLEANER_USAGE.zh-CN.txt'
if (Test-Path -LiteralPath $cleanerUsage) { Copy-Item -LiteralPath $cleanerUsage -Destination (Join-Path $OutDirFull 'Cleaner-README.txt') -Force }
if (Test-Path -LiteralPath (Join-Path $Root 'cleaner\\extra_exclude_paths.txt')) { Copy-Item -LiteralPath (Join-Path $Root 'cleaner\\extra_exclude_paths.txt') -Destination (Join-Path $OutDirFull 'extra_exclude_paths.txt') -Force }

Write-Step 'Generating SHA256SUMS.txt'
$sumPath = Join-Path $OutDirFull 'SHA256SUMS.txt'
$lines = @()
Get-ChildItem -LiteralPath $OutDirFull -Recurse -File | Where-Object { $_.FullName -ne $sumPath } | Sort-Object FullName | ForEach-Object {
    $rel = $_.FullName.Substring($OutDirFull.Length).TrimStart('\').Replace('\', '/')
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines += "$hash  $rel"
}
[System.IO.File]::WriteAllText($sumPath, ($lines -join "`r`n") + "`r`n", (New-Object System.Text.UTF8Encoding($false)))

if ($Package) {
    Write-Step 'Packaging release zip'
    $releaseDir = Join-Path $Root 'release'
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
    $zipPath = Join-Path $releaseDir ("GenshinPace-$Version-win64.zip")
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Compress-Archive -Path (Join-Path $OutDirFull '*') -DestinationPath $zipPath -Force
    $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "Package: $zipPath"
    Write-Host "SHA-256: $zipHash"

    Write-Step 'Packaging standalone cleaner zip'
    $cleanerStage = Join-Path $BuildDir 'cleaner-package'
    if (Test-Path -LiteralPath $cleanerStage) { Remove-Item -LiteralPath $cleanerStage -Recurse -Force }
    New-Item -ItemType Directory -Path $cleanerStage -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $OutDirFull 'GenshinPaceCleaner.exe') -Destination $cleanerStage -Force
    foreach ($bat in Get-ChildItem -LiteralPath (Join-Path $Root 'cleaner') -Filter '*.bat' -File) {
        Copy-Item -LiteralPath $bat.FullName -Destination $cleanerStage -Force
    }
    if (Test-Path -LiteralPath $cleanerUsage) { Copy-Item -LiteralPath $cleanerUsage -Destination (Join-Path $cleanerStage 'Cleaner-README.txt') -Force }
    if (Test-Path -LiteralPath (Join-Path $Root 'cleaner\\extra_exclude_paths.txt')) { Copy-Item -LiteralPath (Join-Path $Root 'cleaner\\extra_exclude_paths.txt') -Destination (Join-Path $cleanerStage 'extra_exclude_paths.txt') -Force }
    foreach ($doc in @('LICENSE', 'THIRD_PARTY_NOTICES.md')) {
        $srcDoc = Join-Path $Root $doc
        if (Test-Path -LiteralPath $srcDoc) { Copy-Item -LiteralPath $srcDoc -Destination $cleanerStage -Force }
    }
    $cleanerSum = Join-Path $cleanerStage 'SHA256SUMS.txt'
    $clines = @()
    Get-ChildItem -LiteralPath $cleanerStage -File | Where-Object { $_.FullName -ne $cleanerSum } | Sort-Object Name | ForEach-Object {
        $ch = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $clines += "$ch  $($_.Name)"
    }
    [System.IO.File]::WriteAllText($cleanerSum, ($clines -join "`r`n") + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
    $cleanerZip = Join-Path $releaseDir 'GenshinPaceCleaner-v7.zip'
    if (Test-Path -LiteralPath $cleanerZip) { Remove-Item -LiteralPath $cleanerZip -Force }
    Compress-Archive -Path (Join-Path $cleanerStage '*') -DestinationPath $cleanerZip -Force
    $cleanerHash = (Get-FileHash -LiteralPath $cleanerZip -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "Cleaner package: $cleanerZip"
    Write-Host "Cleaner SHA-256: $cleanerHash"
}

Write-Step 'Build complete'
Get-ChildItem -LiteralPath $OutDirFull -File | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.Substring(0, 16).ToLowerInvariant()
    "{0}  {1}" -f $h, $_.Name
}
