<#
.SYNOPSIS
  Downloads the pinned Zig toolchain used for reproducible Windows builds.

.DESCRIPTION
  Zig 0.14.1 (x86_64-windows) is pinned by version, URL and SHA-256.
  The extracted toolchain is placed so that <Dest>\zig.exe exists.
#>
[CmdletBinding()]
param(
    [string]$Dest = (Join-Path (Split-Path $PSScriptRoot -Parent) 'tools\zig'),
    [string]$Version = '0.14.1'
)

$ErrorActionPreference = 'Stop'
if ($Version -ne '0.14.1') {
    throw "Only the pinned Zig 0.14.1 is supported by this repository (got $Version)."
}

$Url  = 'https://ziglang.org/download/0.14.1/zig-x86_64-windows-0.14.1.zip'
$Sha  = '554f5378228923ffd558eac35e21af020c73789d87afeabf4bfd16f2e6feed2c'

$destFull = [System.IO.Path]::GetFullPath($Dest)
if (Test-Path -LiteralPath (Join-Path $destFull 'zig.exe')) {
    $existing = & (Join-Path $destFull 'zig.exe') version 2>$null
    if ($existing -eq $Version) {
        Write-Host "Zig $Version already present at $destFull"
        exit 0
    }
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('genshinpace-zig-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
try {
    $zip = Join-Path $tempRoot 'zig.zip'
    Write-Host "Downloading $Url"
    Invoke-WebRequest -Uri $Url -OutFile $zip -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Sha) {
        throw "Zig archive SHA-256 mismatch: expected $Sha, got $actual"
    }
    Expand-Archive -LiteralPath $zip -DestinationPath $tempRoot -Force
    $found = Get-ChildItem -LiteralPath $tempRoot -Recurse -File -Filter 'zig.exe' | Select-Object -First 1
    if (-not $found) { throw 'zig.exe not found in downloaded archive' }
    $srcDir = $found.Directory.FullName
    if (Test-Path -LiteralPath $destFull) { Remove-Item -LiteralPath $destFull -Recurse -Force }
    New-Item -ItemType Directory -Path $destFull -Force | Out-Null
    Get-ChildItem -LiteralPath $srcDir -Force | Copy-Item -Destination $destFull -Recurse -Force
    $ver = & (Join-Path $destFull 'zig.exe') version
    if ($ver -ne $Version) { throw "Installed Zig version mismatch: $ver" }
    Write-Host "Installed Zig $ver to $destFull"
}
finally {
    if (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue }
}
