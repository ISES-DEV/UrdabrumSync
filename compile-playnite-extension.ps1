param(
    [string]$Configuration = "Release",
    [string]$TargetFramework = "net48",
    [string]$OutputPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectDir = Join-Path $scriptRoot "UrdabrumSync"
$projectFile = Join-Path $projectDir "UrdabrumSync.csproj"
$manifestFile = Join-Path $projectDir "extension.yaml"

if (-not (Test-Path $projectFile)) {
    throw "Project file not found: $projectFile"
}

if (-not (Test-Path $manifestFile)) {
    throw "Manifest file not found: $manifestFile"
}

$manifestIdLine = Get-Content $manifestFile | Where-Object { $_ -match "^Id:\s*" } | Select-Object -First 1
if (-not $manifestIdLine) {
    throw "Could not find 'Id:' in $manifestFile"
}

$manifestModuleLine = Get-Content $manifestFile | Where-Object { $_ -match "^Module:\s*" } | Select-Object -First 1
if (-not $manifestModuleLine) {
    throw "Could not find 'Module:' in $manifestFile"
}

$extensionId = ($manifestIdLine -split ":\s*", 2)[1].Trim()
if (-not $extensionId) {
    throw "Extension Id is empty in $manifestFile"
}

$manifestModule = ($manifestModuleLine -split ":\s*", 2)[1].Trim()
if (-not $manifestModule) {
    throw "Manifest Module is empty in $manifestFile"
}

Write-Host "Building $projectFile ..."
dotnet build $projectFile -c $Configuration -t:Rebuild | Out-Host

$buildOutputDir = Join-Path $projectDir "bin\$Configuration\$TargetFramework"
if (-not (Test-Path $buildOutputDir)) {
    throw "Build output folder not found: $buildOutputDir"
}

$cleanPackageDir = Join-Path $buildOutputDir "playnite-package"
if (-not (Test-Path $cleanPackageDir)) {
    throw "Clean package folder not found: $cleanPackageDir"
}

$modulePath = Join-Path $cleanPackageDir $manifestModule
if (-not (Test-Path $modulePath)) {
    throw "Manifest module not found in clean package folder: $modulePath"
}

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $packageDir = Join-Path $scriptRoot "artifacts\playnite\$extensionId"
}
else {
    $packageDir = (Resolve-Path -Path $OutputPath -ErrorAction SilentlyContinue).Path
    if (-not $packageDir) {
        $packageDir = $OutputPath
    }
}

New-Item -Path $packageDir -ItemType Directory -Force | Out-Null
Get-ChildItem -Path $packageDir -File -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host "Copying clean package artifacts from $cleanPackageDir ..."
Get-ChildItem -Path $cleanPackageDir -File | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $packageDir $_.Name) -Force
}

Write-Host ""
Write-Host "Compile package completed."
Write-Host "Package folder: $packageDir"

