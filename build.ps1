# Builds everything, runs the tests, stages the plugin in artifacts\plugin\NetworkCentral, and builds the MSI.
# Usage:  .\build.ps1               (Release, with installer)
#         .\build.ps1 -NoInstaller  (skip the MSI)
#         .\build.ps1 -Preview      (also opens the Network tab with a simulated site, no XProtect needed)
param([switch]$Preview, [switch]$NoInstaller)

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot

# The .NET SDK may be installed for this user only; prefer that copy when it exists.
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' } else { $env:DOTNET_ROOT = Split-Path $dotnet }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version

& $dotnet build (Join-Path $repo 'NetworkCentral.slnx') -c Release --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

& $dotnet test (Join-Path $repo 'tests\NetworkCentral.Tests') -c Release --no-build --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

# Stage only what the plugin folder needs. XProtect supplies its own assemblies.
$out = Join-Path $repo 'src\NetworkCentral.Plugin\bin\Release'
$stage = Join-Path $repo 'artifacts\plugin\NetworkCentral'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($f in 'NetworkCentral.Plugin.dll', 'NetworkCentral.Ui.dll', 'NetworkCentral.Core.dll', 'plugin.def') {
    Copy-Item (Join-Path $out $f) $stage
}
# Every manufacturer's assembly (NetworkCentral.Vendors.<Name>.dll), so adding one needs no change here.
$vendors = @(Get-ChildItem $out -Filter 'NetworkCentral.Vendors.*.dll')
if ($vendors.Count -eq 0) { throw 'No manufacturer assemblies were built.' }
$vendors | ForEach-Object { Copy-Item $_.FullName $stage }
if (Test-Path (Join-Path $out 'licenses')) { Copy-Item (Join-Path $out 'licenses') $stage -Recurse }
"Plugin $version staged in $stage"
Get-ChildItem $stage -Recurse -File | ForEach-Object { '  {0,9}  {1}' -f $_.Length, $_.FullName.Substring($stage.Length + 1) }

if (-not $NoInstaller) {
    & $dotnet build (Join-Path $repo 'installer\NetworkCentral.Installer.wixproj') -c Release --nologo -v minimal "-p:ProductVersion=$version" "-p:StageDir=$stage"
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
    $msi = Get-ChildItem (Join-Path $repo 'installer\bin') -Recurse -Filter "NetworkCentral-$version.msi" | Select-Object -First 1
    New-Item -ItemType Directory -Force (Join-Path $repo 'artifacts') | Out-Null
    Copy-Item $msi.FullName (Join-Path $repo 'artifacts') -Force
    "Installer: " + (Join-Path $repo "artifacts\$($msi.Name)")
}

if ($Preview) {
    & (Join-Path $repo 'tools\NetworkCentral.Preview\bin\Release\NetworkCentral.Preview.exe')
}
