<#
.SYNOPSIS
  Builds the NEXUS Explorer installer: Setup.exe, plus a portable zip.

.DESCRIPTION
  1. Publishes the app (self-contained: .NET and the Windows App SDK are bundled, nothing to install first).
  2. Publishes NexusExplorer.Setup without a payload and copies it into the app folder as Uninstall.exe.
  3. Zips the app folder (this is the payload, and also the portable build).
  4. Publishes NexusExplorer.Setup again with the zip embedded. That exe is the installer.

  Output goes to artifacts\package\<version>\:
    NexusExplorer-Setup-<version>-x64.exe     the installer to hand out
    NexusExplorer-<version>-x64-portable.zip  unzip anywhere and run NexusExplorer.exe
    SHA256SUMS.txt                            checksums of both

.EXAMPLE
  ./scripts/package.ps1
.EXAMPLE
  ./scripts/package.ps1 -SkipAppPublish   # reuse the app publish from the last run (faster when only Setup changed)
#>
[CmdletBinding()]
param(
    [ValidateSet('x64')] [string] $Platform = 'x64',
    [switch] $SkipAppPublish
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $root 'src/NexusExplorer/NexusExplorer.csproj'
$setupProject = Join-Path $root 'src/NexusExplorer.Setup/NexusExplorer.Setup.csproj'
$rid = 'win-' + $Platform.ToLowerInvariant()

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET SDK not found. Install with: winget install Microsoft.DotNet.SDK.10' }

# Version comes from Directory.Build.props, the single source for every project.
[xml] $props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw 'Could not read <Version> from Directory.Build.props' }

$out = Join-Path $root "artifacts/package/$version"
$appDir = Join-Path $out 'app'
$uninstallDir = Join-Path $out 'uninstaller'
$setupDir = Join-Path $out 'setup'
$payloadZip = Join-Path $out 'payload.zip'
$setupExe = Join-Path $out "NexusExplorer-Setup-$version-$Platform.exe"
$portableZip = Join-Path $out "NexusExplorer-$version-$Platform-portable.zip"

function Invoke-Dotnet {
    param([string[]] $Arguments, [string] $What)
    Write-Host "==> $What" -ForegroundColor Cyan
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$What failed with exit code $LASTEXITCODE" }
}

function Remove-IfPresent([string] $Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
}

New-Item -ItemType Directory -Force -Path $out | Out-Null

# 1. The app ------------------------------------------------------------------------------------
if (-not $SkipAppPublish -or -not (Test-Path (Join-Path $appDir 'NexusExplorer.exe'))) {
    Remove-IfPresent $appDir
    # The trailing separator on -o matters: without it some WinUI files land next to the folder, not in it.
    # It is '/' on purpose: a trailing backslash before the closing quote breaks Windows PowerShell 5.1 argument passing.
    Invoke-Dotnet -What "Publish NEXUS Explorer $version ($rid)" -Arguments @(
        'publish', $appProject, '-c', 'Release', "-p:Platform=$Platform", '-r', $rid,
        '--self-contained', 'true', '-o', ($appDir + '/'), '-nologo')
}

foreach ($required in @('NexusExplorer.exe', 'NexusExplorer.pri', 'App.xbf', 'MainWindow.xbf')) {
    if (-not (Test-Path (Join-Path $appDir $required))) {
        throw "Publish output is missing $required. The app would crash at start, so packaging stopped."
    }
}

# Debug symbols are not needed by users and add size.
Get-ChildItem $appDir -Recurse -Filter *.pdb | Remove-Item -Force

# 2. The uninstaller ----------------------------------------------------------------------------
Remove-IfPresent $uninstallDir
Invoke-Dotnet -What 'Publish the uninstaller (Setup without payload)' -Arguments @(
    'publish', $setupProject, '-c', 'Release', "-p:Platform=$Platform", '-r', $rid,
    '-p:NexusPayloadZip=', '-o', ($uninstallDir + '/'), '-nologo')
Copy-Item (Join-Path $uninstallDir 'NexusExplorer.Setup.exe') (Join-Path $appDir 'Uninstall.exe') -Force

# 3. The payload --------------------------------------------------------------------------------
Write-Host '==> Zip the app' -ForegroundColor Cyan
Remove-IfPresent $payloadZip
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($appDir, $payloadZip, [IO.Compression.CompressionLevel]::Optimal, $false)

# 4. The installer ------------------------------------------------------------------------------
# --no-incremental is not available on publish, so remove the Setup obj output to be sure the new zip is embedded.
Remove-IfPresent (Join-Path $root 'src/NexusExplorer.Setup/obj/Release')
Remove-IfPresent $setupDir
Invoke-Dotnet -What 'Publish Setup with the app embedded' -Arguments @(
    'publish', $setupProject, '-c', 'Release', "-p:Platform=$Platform", '-r', $rid,
    "-p:NexusPayloadZip=$payloadZip", '-o', ($setupDir + '/'), '-nologo')

Copy-Item (Join-Path $setupDir 'NexusExplorer.Setup.exe') $setupExe -Force
Copy-Item $payloadZip $portableZip -Force

# Sanity check: an installer smaller than its payload did not embed it.
$setupSize = (Get-Item $setupExe).Length
$zipSize = (Get-Item $payloadZip).Length
if ($setupSize -lt $zipSize) { throw "Setup ($setupSize bytes) is smaller than the payload ($zipSize bytes). The payload was not embedded." }

# Checksums -------------------------------------------------------------------------------------
$sums = foreach ($file in @($setupExe, $portableZip)) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $file)"
}
$sums | Set-Content -Encoding ascii (Join-Path $out 'SHA256SUMS.txt')

Write-Host ''
Write-Host "Done. NEXUS Explorer $version" -ForegroundColor Green
foreach ($file in @($setupExe, $portableZip)) {
    '{0,-48} {1,8:N1} MB' -f (Split-Path -Leaf $file), ((Get-Item $file).Length / 1MB) | Write-Host
}
Write-Host "Folder: $out"
Write-Host 'Note: the files are not code-signed, so Windows SmartScreen will warn on first run.' -ForegroundColor Yellow
