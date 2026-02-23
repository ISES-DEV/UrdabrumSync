param(
    [string]$Configuration = "Release",
    [string]$TargetFramework = "net48"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Get-ManifestValue {
    param(
        [Parameter(Mandatory = $true)][string]$ManifestPath,
        [Parameter(Mandatory = $true)][string]$Key
    )

    $line = Get-Content $ManifestPath | Where-Object { $_ -match ("^" + [regex]::Escape($Key) + ":\s*") } | Select-Object -First 1
    if (-not $line) {
        throw "Could not find '${Key}:' in $ManifestPath"
    }

    $value = ($line -split ":\s*", 2)[1].Trim()
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "'$Key' is empty in $ManifestPath"
    }
    return $value
}

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectDir = Join-Path $scriptRoot "UrdabrumSync"
$manifestPath = Join-Path $projectDir "extension.yaml"

if (-not (Test-Path $manifestPath)) { throw "Manifest file not found: $manifestPath" }

$extensionId = Get-ManifestValue -ManifestPath $manifestPath -Key "Id"
$extensionName = Get-ManifestValue -ManifestPath $manifestPath -Key "Name"
$version = Get-ManifestValue -ManifestPath $manifestPath -Key "Version"
$module = Get-ManifestValue -ManifestPath $manifestPath -Key "Module"

Write-Host "Compiling clean package..."
& powershell -ExecutionPolicy Bypass -File (Join-Path $scriptRoot "compile-playnite-extension.ps1") `
    -Configuration $Configuration `
    -TargetFramework $TargetFramework
if ($LASTEXITCODE -ne 0) {
    throw "Compile script failed."
}

$buildOutputDir = Join-Path $projectDir "bin\$Configuration\$TargetFramework"
$packageDir = Join-Path $buildOutputDir "playnite-package"
$pextSourcePath = Join-Path $buildOutputDir "$($extensionName).pext"

if (-not (Test-Path $packageDir)) { throw "Package folder not found: $packageDir" }
if (-not (Test-Path (Join-Path $packageDir $module))) { throw "Module missing in package folder: $module" }
if (-not (Test-Path $pextSourcePath)) { throw "Built .pext not found: $pextSourcePath" }

$unexpected = Get-ChildItem -Path $packageDir -File | Where-Object { $_.Name -like "SynPlayniteExtension*" -or $_.Name -like "HelloPlayniteExtension*" }
if ($unexpected) {
    throw ("Unexpected stale binaries in package: " + (($unexpected | ForEach-Object { $_.Name }) -join ", "))
}

$releaseDir = Join-Path $scriptRoot "artifacts\release"
New-Item -Path $releaseDir -ItemType Directory -Force | Out-Null

$releasePext = Join-Path $releaseDir ("{0}-{1}.pext" -f $extensionName, $version)
$releaseHash = $releasePext + ".sha256"

Copy-Item -Path $pextSourcePath -Destination $releasePext -Force
$hash = (Get-FileHash -Path $releasePext -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $([IO.Path]::GetFileName($releasePext))" | Set-Content -Path $releaseHash -NoNewline

Write-Host ""
Write-Host "Publish assets generated"
Write-Host "Extension Id: $extensionId"
Write-Host "Version: $version"
Write-Host "Release package: $releasePext"
Write-Host "SHA256 file: $releaseHash"
