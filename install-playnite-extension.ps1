param(
    [Parameter(Mandatory = $true)]
    [string]$SourcePath,
    [switch]$ForceClosePlaynite,
    [switch]$KeepStaleFiles,
    [switch]$AllowDowngrade
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Copy-FileWithRetry {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Source,
        [Parameter(Mandatory = $true)]
        [string]$Destination,
        [int]$Attempts = 20,
        [int]$DelayMs = 300
    )

    for ($i = 1; $i -le $Attempts; $i++) {
        try {
            Copy-Item -Path $Source -Destination $Destination -Force
            return
        }
        catch {
            if ($i -eq $Attempts) {
                throw
            }
            Start-Sleep -Milliseconds $DelayMs
        }
    }
}

function Remove-FileWithRetry {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,
        [int]$Attempts = 20,
        [int]$DelayMs = 300
    )

    for ($i = 1; $i -le $Attempts; $i++) {
        try {
            if (Test-Path $Path) {
                Remove-Item -Path $Path -Force
            }
            return
        }
        catch {
            if ($i -eq $Attempts) {
                throw
            }
            Start-Sleep -Milliseconds $DelayMs
        }
    }
}

function Get-ManifestValue {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ManifestPath,
        [Parameter(Mandatory = $true)]
        [string]$Key
    )

    $line = Get-Content $ManifestPath | Where-Object { $_ -match ("^" + [regex]::Escape($Key) + ":\s*") } | Select-Object -First 1
    if (-not $line) {
        return ""
    }

    return ($line -split ":\s*", 2)[1].Trim()
}

function Compare-VersionSafely {
    param(
        [string]$Left,
        [string]$Right
    )

    if ([string]::IsNullOrWhiteSpace($Left) -or [string]::IsNullOrWhiteSpace($Right)) {
        return 0
    }

    $l = $null
    $r = $null
    if ([version]::TryParse($Left, [ref]$l) -and [version]::TryParse($Right, [ref]$r)) {
        return $l.CompareTo($r)
    }

    return [string]::Compare($Left, $Right, $true)
}

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$resolvedSourcePath = (Resolve-Path $SourcePath).Path
$manifestFile = Join-Path $resolvedSourcePath "extension.yaml"

if (-not (Test-Path $resolvedSourcePath)) {
    throw "Source path not found: $SourcePath"
}

if (-not (Test-Path $manifestFile)) {
    throw "Manifest file not found in source path: $manifestFile"
}

$extensionId = Get-ManifestValue -ManifestPath $manifestFile -Key "Id"
if (-not $extensionId) {
    throw "Extension Id is empty in $manifestFile"
}
$sourceVersion = Get-ManifestValue -ManifestPath $manifestFile -Key "Version"

$playniteExtensionsDir = Join-Path $env:APPDATA "Playnite\Extensions"
$installDir = Join-Path $playniteExtensionsDir $extensionId

if (-not (Test-Path $playniteExtensionsDir)) {
    throw "Playnite Extensions folder not found: $playniteExtensionsDir"
}

$playniteProcesses = Get-Process -Name "Playnite.DesktopApp", "Playnite.FullscreenApp", "Playnite" -ErrorAction SilentlyContinue
if ($playniteProcesses) {
    if ($ForceClosePlaynite) {
        Write-Host "Stopping running Playnite process(es) ..."
        $playniteProcesses | Stop-Process -Force
        Start-Sleep -Milliseconds 300
    }
    else {
        throw "Playnite is running and may lock extension files. Close Playnite or rerun with -ForceClosePlaynite."
    }
}

New-Item -Path $installDir -ItemType Directory -Force | Out-Null

$installedManifest = Join-Path $installDir "extension.yaml"
$installedVersion = ""
if (Test-Path $installedManifest) {
    $installedVersion = Get-ManifestValue -ManifestPath $installedManifest -Key "Version"
}

if ($installedVersion) {
    $cmp = Compare-VersionSafely -Left $sourceVersion -Right $installedVersion
    if ($cmp -lt 0 -and -not $AllowDowngrade) {
        throw ("Installed version (" + $installedVersion + ") is newer than source version (" + $sourceVersion + "). Rerun with -AllowDowngrade to force install.")
    }

    if ($cmp -eq 0) {
        Write-Host ("Reinstalling same version " + $sourceVersion)
    }
    elseif ($cmp -gt 0) {
        Write-Host ("Updating extension version " + $installedVersion + " -> " + $sourceVersion)
    }
    else {
        Write-Host ("Downgrading extension version " + $installedVersion + " -> " + $sourceVersion)
    }
}
else {
    Write-Host ("Installing extension version " + $sourceVersion)
}

$sourceFiles = Get-ChildItem -Path $resolvedSourcePath -File
$sourceFileNames = $sourceFiles | ForEach-Object { $_.Name.ToLowerInvariant() }

if (-not $KeepStaleFiles) {
    Write-Host "Removing stale installed files ..."
    Get-ChildItem -Path $installDir -File -ErrorAction SilentlyContinue | ForEach-Object {
        if ($sourceFileNames -notcontains $_.Name.ToLowerInvariant()) {
            Remove-FileWithRetry -Path $_.FullName
        }
    }
}

Write-Host "Copying package files from $resolvedSourcePath to $installDir ..."
foreach ($file in $sourceFiles) {
    Copy-FileWithRetry -Source $file.FullName -Destination (Join-Path $installDir $file.Name)
}

Write-Host ""
Write-Host "Install completed."
Write-Host "Extension folder: $installDir"
Write-Host "Installed from: $resolvedSourcePath"
if ($sourceVersion) {
    Write-Host "Installed version: $sourceVersion"
}
Write-Host "Restart Playnite (or reload extensions) to apply changes."
