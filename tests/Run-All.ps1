param(
    [string]$SyncRoot = "",
    [string]$DeviceId = "",
    [string]$ExpectedDeviceName = "",
    [int]$ExpectedMinCoreGames = 1,
    [string]$ExtensionDataPath = "$env:APPDATA\Playnite\ExtensionsData\afbb1a0d-04a1-4d0c-9afa-c6e42ca855b4",
    [string]$GameNameContains = "Tiny Tina's Wonderlands",
    [string[]]$ExpectedDeviceNames = @("PC-LEGION", "device2")
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$failed = $false

if (-not [string]::IsNullOrWhiteSpace($SyncRoot)) {
    Write-Host "Running sync folder regression checks..."
    $syncArgs = @(
        "-ExecutionPolicy", "Bypass",
        "-File", (Join-Path $PSScriptRoot "Test-SyncFolder.ps1"),
        "-SyncRoot", $SyncRoot,
        "-ExpectedMinCoreGames", $ExpectedMinCoreGames
    )
    if (-not [string]::IsNullOrWhiteSpace($DeviceId)) {
        $syncArgs += @("-DeviceId", $DeviceId)
    }
    if (-not [string]::IsNullOrWhiteSpace($ExpectedDeviceName)) {
        $syncArgs += @("-ExpectedDeviceName", $ExpectedDeviceName)
    }
    & powershell @syncArgs
    if ($LASTEXITCODE -ne 0) {
        $failed = $true
    }
}
else {
    Write-Host "Skipping Test-SyncFolder.ps1 (no -SyncRoot provided)."
}

Write-Host ""
Write-Host "Running GameActivity totals/day checks..."
& (Join-Path $PSScriptRoot "Test-GameActivityTotals.ps1") `
    -ExtensionDataPath $ExtensionDataPath `
    -GameNameContains $GameNameContains `
    -ExpectedDeviceNames @($ExpectedDeviceNames)
if ($LASTEXITCODE -ne 0) {
    $failed = $true
}

if ($failed) {
    exit 1
}

exit 0
