<#
.SYNOPSIS
  Builds NEXUS Explorer.
.EXAMPLE
  ./scripts/build.ps1                      # Debug, x64
  ./scripts/build.ps1 -Configuration Release -Platform ARM64
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Debug',
    [ValidateSet('x64', 'x86', 'ARM64')] [string] $Platform = 'x64'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/NexusExplorer/NexusExplorer.csproj'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET SDK not found. Install with: winget install Microsoft.DotNet.SDK.10' }
if (-not (dotnet --list-sdks | Select-String '^10\.')) { throw '.NET 10 SDK is required. Install with: winget install Microsoft.DotNet.SDK.10' }

dotnet build $project -c $Configuration -p:Platform=$Platform -nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
