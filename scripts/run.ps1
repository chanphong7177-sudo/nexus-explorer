<#
.SYNOPSIS
  Builds (unless -NoBuild) and launches NEXUS Explorer.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Debug',
    [ValidateSet('x64', 'x86', 'ARM64')] [string] $Platform = 'x64',
    [switch] $NoBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $NoBuild) { & (Join-Path $PSScriptRoot 'build.ps1') -Configuration $Configuration -Platform $Platform }

$rid = "win-$($Platform.ToLowerInvariant())"
$exe = Join-Path $root "src/NexusExplorer/bin/$Platform/$Configuration/net10.0-windows10.0.19041.0/$rid/NexusExplorer.exe"
if (-not (Test-Path $exe)) { throw "Executable not found: $exe" }
Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe)
Write-Host "Launched $exe"
