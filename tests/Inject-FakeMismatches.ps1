param(
    [Parameter(Mandatory = $true)]
    [string]$SyncRoot,
    [string]$SourceDeviceId = "",
    [string]$RemoteDeviceId = "deviceTestMismatch",
    [string]$RemoteDeviceName = "Device Test Mismatch",
    [string]$SnapshotDate = "",
    [string]$GameNameContains = "Minecraft Launcher"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Nz {
    param($Value, $Fallback = "")
    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $Fallback
    }
    return [string]$Value
}

function Get-Sha256Hex {
    param([Parameter(Mandatory = $true)][string]$Text)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
        $hash = $sha.ComputeHash($bytes)
        return ([BitConverter]::ToString($hash).Replace("-", "").ToLowerInvariant())
    }
    finally {
        $sha.Dispose()
    }
}

function To-JsonDepth {
    param([Parameter(Mandatory = $true)]$Value)
    return ($Value | ConvertTo-Json -Depth 32)
}

$v1Root = Join-Path $SyncRoot "myvivesync\v1"
$manifestPath = Join-Path $v1Root "manifest.json"
if (-not (Test-Path $manifestPath)) {
    throw "manifest.json not found: $manifestPath"
}

$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
$fileEntries = @($manifest.Files.PSObject.Properties)
if ($fileEntries.Count -eq 0) {
    throw "Manifest contains no snapshot entries."
}

if ([string]::IsNullOrWhiteSpace($SourceDeviceId)) {
    $candidate = $fileEntries |
        Where-Object { $_.Name -match '^myvivesync/v1/snapshots/([^/]+)/\d{4}-\d{2}-\d{2}\.json$' } |
        Sort-Object { $_.Value.UpdatedUtc } -Descending |
        Select-Object -First 1
    if (-not $candidate) {
        throw "Could not infer source device from manifest."
    }
    $SourceDeviceId = [regex]::Match($candidate.Name, '^myvivesync/v1/snapshots/([^/]+)/').Groups[1].Value
}

$sourceEntry = $fileEntries |
    Where-Object { $_.Name -match ("^myvivesync/v1/snapshots/" + [regex]::Escape($SourceDeviceId) + "/\d{4}-\d{2}-\d{2}\.json$") } |
    Sort-Object { $_.Value.UpdatedUtc } -Descending |
    Select-Object -First 1

if (-not $sourceEntry) {
    throw "No snapshot found in manifest for source device '$SourceDeviceId'."
}

$sourceSnapshotPath = Join-Path $SyncRoot ($sourceEntry.Name -replace '/', '\')
if (-not (Test-Path $sourceSnapshotPath)) {
    throw "Source snapshot file not found: $sourceSnapshotPath"
}

$sourceSnapshot = Get-Content $sourceSnapshotPath -Raw | ConvertFrom-Json
$remoteSnapshot = (To-JsonDepth $sourceSnapshot | ConvertFrom-Json)

$nowUtc = [DateTime]::UtcNow
$dateToken = if ([string]::IsNullOrWhiteSpace($SnapshotDate)) { $nowUtc.ToString("yyyy-MM-dd") } else { $SnapshotDate }

$remoteSnapshot.DeviceId = $RemoteDeviceId
$remoteSnapshot.DeviceName = $RemoteDeviceName
$remoteSnapshot.CreatedUtc = $nowUtc.ToString("o")

$coreGames = @($remoteSnapshot.CoreGames)
if ($coreGames.Count -lt 1) {
    throw "Need at least 1 CoreGame in source snapshot."
}

$targetGame = $coreGames | Where-Object { $_.Name -like ("*" + $GameNameContains + "*") } | Select-Object -First 1
if (-not $targetGame) {
    throw "Target game not found in snapshot. GameNameContains='$GameNameContains'"
}

$changedFields = New-Object System.Collections.Generic.List[string]

function Set-FieldIfDifferent {
    param(
        [Parameter(Mandatory = $true)]$Obj,
        [Parameter(Mandatory = $true)][string]$FieldName,
        [Parameter(Mandatory = $true)]$NewValue,
        [Parameter(Mandatory = $true)]$ChangedList
    )
    $current = $Obj.$FieldName
    if ($null -eq $current -and $null -eq $NewValue) {
        return
    }
    if ($current -is [System.Array] -or $NewValue -is [System.Array]) {
        $Obj.$FieldName = $NewValue
        $ChangedList.Add($FieldName) | Out-Null
        return
    }
    if ([string]$current -ne [string]$NewValue) {
        $Obj.$FieldName = $NewValue
        $ChangedList.Add($FieldName) | Out-Null
    }
}

Set-FieldIfDifferent -Obj $targetGame -FieldName "Name" -NewValue ($targetGame.Name + " DeviceMismatch") -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "SortingName" -NewValue ((Nz $targetGame.SortingName $targetGame.Name) + " DeviceMismatch") -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "Description" -NewValue ("Remote mismatch injected at " + $nowUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC") -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "Notes" -NewValue ("Note mismatch " + $nowUtc.ToString("HH:mm:ss")) -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "Version" -NewValue "Mismatch-1.0" -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "ReleaseDate" -NewValue $nowUtc.ToString("o") -ChangedList $changedFields

$newPlaytime = [uint64]$targetGame.Playtime + 777
Set-FieldIfDifferent -Obj $targetGame -FieldName "Playtime" -NewValue $newPlaytime -ChangedList $changedFields
$newPlayCount = [uint64]$targetGame.PlayCount + 3
Set-FieldIfDifferent -Obj $targetGame -FieldName "PlayCount" -NewValue $newPlayCount -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "LastActivity" -NewValue $nowUtc.ToString("o") -ChangedList $changedFields

$newScore = if ($null -eq $targetGame.UserScore) { 7 } else { ([int]$targetGame.UserScore % 10) + 1 }
Set-FieldIfDifferent -Obj $targetGame -FieldName "UserScore" -NewValue $newScore -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "Favorite" -NewValue (-not [bool]$targetGame.Favorite) -ChangedList $changedFields
Set-FieldIfDifferent -Obj $targetGame -FieldName "Hidden" -NewValue (-not [bool]$targetGame.Hidden) -ChangedList $changedFields

# For list/taxonomy fields, append one existing id from other games if available and not present.
$listFields = @(
    "TagIds","CategoryIds","GenreIds","FeatureIds","SeriesIds",
    "DeveloperIds","PublisherIds","RegionIds","PlatformIds"
)
foreach ($field in $listFields) {
    $targetList = @($targetGame.$field)
    $pool = @($coreGames | ForEach-Object { @($_.$field) }) | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) }
    $candidate = $pool | Where-Object { $targetList -notcontains $_ } | Select-Object -First 1
    if ($candidate) {
        $updated = @($targetList + $candidate)
        Set-FieldIfDifferent -Obj $targetGame -FieldName $field -NewValue $updated -ChangedList $changedFields
    }
}

$targetGame.UpdatedUtc = $nowUtc.AddSeconds(10).ToString("o")
if (-not $changedFields.Contains("UpdatedUtc")) {
    $changedFields.Add("UpdatedUtc") | Out-Null
}

if ($null -eq $remoteSnapshot.GameActivities) {
    $remoteSnapshot | Add-Member -NotePropertyName "GameActivities" -NotePropertyValue @()
}

$srcId1 = if ([string]::IsNullOrWhiteSpace($targetGame.SourceId)) { [Guid]::Empty.ToString() } else { [string]$targetGame.SourceId }

$ga1 = [pscustomobject]@{
    CanonicalGameKey = $targetGame.CanonicalGameKey
    SourceId = $srcId1
    GameActionName = "Default action"
    ConfigurationName = $RemoteDeviceName
    DateSession = $nowUtc.AddMinutes(-4).ToString("o")
    ElapsedSeconds = 45
    SessionPlaytime = 45
    ItemsDetails = @{}
    UpdatedUtc = $nowUtc.ToString("o")
}

$ga2 = [pscustomobject]@{
    CanonicalGameKey = $targetGame.CanonicalGameKey
    SourceId = $srcId1
    GameActionName = "Default action"
    ConfigurationName = $RemoteDeviceName
    DateSession = $nowUtc.AddMinutes(-6).ToString("o")
    ElapsedSeconds = 600
    SessionPlaytime = 600
    ItemsDetails = @{}
    UpdatedUtc = $nowUtc.ToString("o")
}

$remoteSnapshot.GameActivities += @($ga1, $ga2)

$remoteSnapshotRel = "myvivesync/v1/snapshots/$RemoteDeviceId/$dateToken.json"
$remoteSnapshotPath = Join-Path $SyncRoot ($remoteSnapshotRel -replace '/', '\')
$remoteDir = Split-Path -Parent $remoteSnapshotPath
if (-not (Test-Path $remoteDir)) {
    New-Item -Path $remoteDir -ItemType Directory -Force | Out-Null
}

$remoteJson = To-JsonDepth $remoteSnapshot
[System.IO.File]::WriteAllText($remoteSnapshotPath, $remoteJson, (New-Object System.Text.UTF8Encoding($false)))

if (-not $manifest.Devices.PSObject.Properties.Name.Contains($RemoteDeviceId)) {
    $manifest.Devices | Add-Member -NotePropertyName $RemoteDeviceId -NotePropertyValue ([pscustomobject]@{
        DeviceName = $RemoteDeviceName
        LastSeenUtc = $nowUtc.ToString("o")
    })
}
else {
    $manifest.Devices.$RemoteDeviceId.DeviceName = $RemoteDeviceName
    $manifest.Devices.$RemoteDeviceId.LastSeenUtc = $nowUtc.ToString("o")
}

$fileHash = Get-Sha256Hex -Text $remoteJson
if (-not $manifest.Files.PSObject.Properties.Name.Contains($remoteSnapshotRel)) {
    $manifest.Files | Add-Member -NotePropertyName $remoteSnapshotRel -NotePropertyValue ([pscustomobject]@{
        Sha256 = $fileHash
        UpdatedUtc = $nowUtc.ToString("o")
    })
}
else {
    $manifest.Files.$remoteSnapshotRel.Sha256 = $fileHash
    $manifest.Files.$remoteSnapshotRel.UpdatedUtc = $nowUtc.ToString("o")
}

if (-not $manifest.LastSuccessfulSyncUtcByDevice.PSObject.Properties.Name.Contains($RemoteDeviceId)) {
    $manifest.LastSuccessfulSyncUtcByDevice | Add-Member -NotePropertyName $RemoteDeviceId -NotePropertyValue $nowUtc.ToString("o")
}
else {
    $manifest.LastSuccessfulSyncUtcByDevice.$RemoteDeviceId = $nowUtc.ToString("o")
}

$manifestJson = To-JsonDepth $manifest
[System.IO.File]::WriteAllText($manifestPath, $manifestJson, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Injected fake mismatches successfully."
Write-Host ("Source device: " + $SourceDeviceId)
Write-Host ("Remote device: " + $RemoteDeviceId + " (" + $RemoteDeviceName + ")")
Write-Host ("Snapshot: " + $remoteSnapshotRel)
Write-Host ("Target game: " + $targetGame.Name)
Write-Host ("Changed fields: " + ($changedFields -join ", "))
Write-Host "Injected GameActivity sessions: +45s and +600s"
