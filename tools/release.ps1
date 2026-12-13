# Builds a SparkIV release: publishes the app (x64, self-contained, so no .NET install is needed) and packs it
# with Velopack. Upload every new file from the output folder to the GitHub release of the same version
# (tag v<version>; mark alpha and beta versions as pre-release). The version comes from src\Directory.Build.props.
# See docs/versioning.md.
#
#   -Out      the Velopack output folder. Copy the previous release's output folder first: Velopack builds the delta
#             package from the last full package it finds there.
#   -Publish  where the app is published before it is packed.
param(
  [string]$Version,
  [string]$Out,
  [string]$Publish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not $Version) {
  $Version = ([xml](Get-Content src\Directory.Build.props)).Project.PropertyGroup.Version
}
if (-not $Publish) { $Publish = Join-Path $root 'release\publish' }
if (-not $Out) { $Out = Join-Path $root 'release\out' }
Remove-Item $Publish -Recurse -Force -ErrorAction SilentlyContinue

dotnet tool restore
dotnet publish src\SparkIV\SparkIV.csproj -c Release -r win-x64 --self-contained -p:Version=$Version -o $Publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# The id names the install folder (%LocalAppData%\<id>), which an uninstall removes; it must not be "SparkIV",
# where the settings are kept. It can't change later, or installed versions no longer find their updates.
dotnet vpk pack --packId reditec.SparkIV --packVersion $Version --packTitle SparkIV --packAuthors reditec `
  --packDir $Publish --mainExe SparkIV.exe --icon src\SparkIV.ico --outputDir $Out
if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed' }

"Release $Version is in $Out"
