param(
    [Parameter(Mandatory = $true)]
    [string]$SyncRoot,
    [string]$DeviceId,
    [string]$ExpectedDeviceName,
    [int]$ExpectedMinCoreGames = 1,
    [int]$RetentionDays = 7,
    [switch]$SaveBaseline,
    [switch]$CheckAgainstBaseline,
    [switch]$SeedOldSnapshots,
    [switch]$CheckRetention
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Add-Result {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet("PASS", "FAIL", "WARN")]
        [string]$Status,
        [Parameter(Mandatory = $true)]
        [string]$Name,
        [Parameter(Mandatory = $true)]
        [string]$Message
    )

    $script:Results.Add([PSCustomObject]@{
            Status  = $Status
            Name    = $Name
            Message = $Message
        })
}

function Assert-True {
    param(
        [Parameter(Mandatory = $true)]
        [bool]$Condition,
        [Parameter(Mandatory = $true)]
        [string]$Name,
        [Parameter(Mandatory = $true)]
        [string]$SuccessMessage,
        [Parameter(Mandatory = $true)]
        [string]$FailureMessage
    )

    if ($Condition) {
        Add-Result -Status "PASS" -Name $Name -Message $SuccessMessage
    }
    else {
        Add-Result -Status "FAIL" -Name $Name -Message $FailureMessage
    }
}

function Try-ReadJson {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    try {
        $raw = Get-Content -Path $Path -Raw
        return @{
            Ok   = $true
            Raw  = $raw
            Json = ($raw | ConvertFrom-Json)
        }
    }
    catch {
        return @{
            Ok    = $false
            Error = $_.Exception.Message
        }
    }
}

function Get-Sha256Hex {
    param([Parameter(Mandatory = $true)][string]$Text)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
        $hash = $sha.ComputeHash($bytes)
        return ([BitConverter]::ToString($hash)).Replace("-", "").ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

$Results = [System.Collections.Generic.List[object]]::new()

$v1Path = Join-Path $SyncRoot "myvivesync\v1"
$manifestPath = Join-Path $v1Path "manifest.json"
$conflictsPath = Join-Path $v1Path "conflicts.json"
$snapshotsRoot = Join-Path $v1Path "snapshots"

Assert-True -Condition (Test-Path $v1Path) -Name "RootExists" `
    -SuccessMessage "Sync root exists: $v1Path" `
    -FailureMessage "Sync root missing: $v1Path"

Assert-True -Condition (Test-Path $manifestPath) -Name "ManifestExists" `
    -SuccessMessage "Found manifest.json" `
    -FailureMessage "Missing manifest.json"

Assert-True -Condition (Test-Path $conflictsPath) -Name "ConflictsExists" `
    -SuccessMessage "Found conflicts.json" `
    -FailureMessage "Missing conflicts.json"

if (-not ((Test-Path $manifestPath) -and (Test-Path $conflictsPath))) {
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}

$manifestRead = Try-ReadJson -Path $manifestPath
if (-not $manifestRead.Ok) {
    Add-Result -Status "FAIL" -Name "ManifestJson" -Message "Invalid JSON: $($manifestRead.Error)"
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}
Add-Result -Status "PASS" -Name "ManifestJson" -Message "manifest.json parsed correctly."

$conflictsRead = Try-ReadJson -Path $conflictsPath
if (-not $conflictsRead.Ok) {
    Add-Result -Status "FAIL" -Name "ConflictsJson" -Message "Invalid JSON: $($conflictsRead.Error)"
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}
Add-Result -Status "PASS" -Name "ConflictsJson" -Message "conflicts.json parsed correctly."

$manifest = $manifestRead.Json
$conflicts = $conflictsRead.Json

Assert-True -Condition ($manifest.SchemaVersion -eq 1) -Name "SchemaVersion" `
    -SuccessMessage "SchemaVersion is 1." `
    -FailureMessage "SchemaVersion is '$($manifest.SchemaVersion)', expected 1."

if (($conflicts -is [System.Array]) -or ($null -eq $conflicts) -or ($conflicts -is [System.Collections.IEnumerable])) {
    Add-Result -Status "PASS" -Name "ConflictsType" -Message "conflicts.json is array-like."
}
else {
    Add-Result -Status "FAIL" -Name "ConflictsType" -Message "conflicts.json is not an array."
}

if ([string]::IsNullOrWhiteSpace($DeviceId)) {
    $DeviceId = ($manifest.Devices.PSObject.Properties | Select-Object -First 1 -ExpandProperty Name)
}

if ([string]::IsNullOrWhiteSpace($DeviceId)) {
    Add-Result -Status "FAIL" -Name "DeviceIdResolve" -Message "No device found in manifest."
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}
else {
    Add-Result -Status "PASS" -Name "DeviceIdResolve" -Message "Using DeviceId: $DeviceId"
}

$deviceProp = $manifest.Devices.PSObject.Properties | Where-Object { $_.Name -eq $DeviceId } | Select-Object -First 1
if ($null -eq $deviceProp) {
    Add-Result -Status "FAIL" -Name "DeviceInManifest" -Message "Device '$DeviceId' not found in manifest."
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}
else {
    Add-Result -Status "PASS" -Name "DeviceInManifest" -Message "Device '$DeviceId' found in manifest."
}

$deviceInfo = $deviceProp.Value
if (-not [string]::IsNullOrWhiteSpace($ExpectedDeviceName)) {
    Assert-True -Condition ($deviceInfo.DeviceName -eq $ExpectedDeviceName) -Name "DeviceName" `
        -SuccessMessage "DeviceName matches expected '$ExpectedDeviceName'." `
        -FailureMessage "DeviceName is '$($deviceInfo.DeviceName)', expected '$ExpectedDeviceName'."
}
else {
    Add-Result -Status "WARN" -Name "DeviceName" -Message "ExpectedDeviceName not provided; actual is '$($deviceInfo.DeviceName)'."
}

$deviceSnapshotEntries = @()
foreach ($fileProp in $manifest.Files.PSObject.Properties) {
    if ($fileProp.Name -like "myvivesync/v1/snapshots/$DeviceId/*.json") {
        $deviceSnapshotEntries += [PSCustomObject]@{
            RelativePath = $fileProp.Name
            Meta         = $fileProp.Value
        }
    }
}

if ($deviceSnapshotEntries.Count -eq 0) {
    Add-Result -Status "FAIL" -Name "DeviceSnapshotEntries" -Message "No snapshot entries found in manifest for $DeviceId."
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}

$latestEntry = $deviceSnapshotEntries | Sort-Object { [DateTime]$_.Meta.UpdatedUtc } -Descending | Select-Object -First 1
$latestDiskPath = Join-Path $SyncRoot ($latestEntry.RelativePath -replace "/", "\")

Assert-True -Condition (Test-Path $latestDiskPath) -Name "LatestSnapshotExists" `
    -SuccessMessage "Latest snapshot exists: $latestDiskPath" `
    -FailureMessage "Latest snapshot file missing: $latestDiskPath"

if (-not (Test-Path $latestDiskPath)) {
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}

$snapshotRead = Try-ReadJson -Path $latestDiskPath
if (-not $snapshotRead.Ok) {
    Add-Result -Status "FAIL" -Name "SnapshotJson" -Message "Invalid JSON in latest snapshot: $($snapshotRead.Error)"
    $Results | Format-Table -AutoSize | Out-Host
    exit 2
}
Add-Result -Status "PASS" -Name "SnapshotJson" -Message "Latest snapshot parsed correctly."

$snapshot = $snapshotRead.Json
Assert-True -Condition ($snapshot.SchemaVersion -eq 1) -Name "SnapshotSchema" `
    -SuccessMessage "Snapshot schema is 1." `
    -FailureMessage "Snapshot schema is '$($snapshot.SchemaVersion)', expected 1."

Assert-True -Condition ($snapshot.DeviceId -eq $DeviceId) -Name "SnapshotDeviceId" `
    -SuccessMessage "Snapshot DeviceId matches manifest device." `
    -FailureMessage "Snapshot DeviceId '$($snapshot.DeviceId)' does not match '$DeviceId'."

$coreGamesCount = @($snapshot.CoreGames).Count
Assert-True -Condition ($coreGamesCount -ge $ExpectedMinCoreGames) -Name "CoreGamesCount" `
    -SuccessMessage "CoreGames count is $coreGamesCount (>= $ExpectedMinCoreGames)." `
    -FailureMessage "CoreGames count is $coreGamesCount (< $ExpectedMinCoreGames)."

$manifestHash = [string]$latestEntry.Meta.Sha256
$raw = $snapshotRead.Raw
$hashRaw = Get-Sha256Hex -Text $raw
$hashLf = Get-Sha256Hex -Text (($raw -replace "`r`n", "`n"))
$hashCrLf = Get-Sha256Hex -Text (($raw -replace "(?<!`r)`n", "`r`n"))
$hashTrimmed = Get-Sha256Hex -Text ($raw.TrimEnd("`r", "`n"))

if (($manifestHash -eq $hashRaw) -or ($manifestHash -eq $hashLf) -or ($manifestHash -eq $hashCrLf) -or ($manifestHash -eq $hashTrimmed)) {
    Add-Result -Status "PASS" -Name "SnapshotHash" -Message "Snapshot hash matches manifest (raw or normalized variant)."
}
else {
    Add-Result -Status "WARN" -Name "SnapshotHash" -Message "Snapshot hash differs from manifest. Manifest: $manifestHash Raw: $hashRaw"
}

$deviceSnapshotDir = Join-Path $snapshotsRoot $DeviceId
if ($SeedOldSnapshots) {
    New-Item -ItemType Directory -Path $deviceSnapshotDir -Force | Out-Null
    $seedDates = @(
        [DateTime]::UtcNow.Date.AddDays(-($RetentionDays + 1)),
        [DateTime]::UtcNow.Date.AddDays(-($RetentionDays + 2)),
        [DateTime]::UtcNow.Date.AddDays(-($RetentionDays + 3))
    )

    foreach ($d in $seedDates) {
        $seedPath = Join-Path $deviceSnapshotDir ("{0:yyyy-MM-dd}.json" -f $d)
        if (-not (Test-Path $seedPath)) {
            '{"seed":true}' | Set-Content -Path $seedPath -Encoding UTF8
            Add-Result -Status "PASS" -Name "SeedOldSnapshots" -Message "Created old snapshot seed: $seedPath"
        }
        else {
            Add-Result -Status "WARN" -Name "SeedOldSnapshots" -Message "Old snapshot seed already exists: $seedPath"
        }
    }
}

if ($CheckRetention) {
    if (-not (Test-Path $deviceSnapshotDir)) {
        Add-Result -Status "FAIL" -Name "RetentionDir" -Message "Device snapshot directory missing: $deviceSnapshotDir"
    }
    else {
        $files = Get-ChildItem -Path $deviceSnapshotDir -File -Filter "*.json"
        $cutoff = [DateTime]::UtcNow.Date.AddDays(-$RetentionDays)
        $oldFiles = @()
        foreach ($f in $files) {
            $base = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
            $dt = $null
            if ([DateTime]::TryParseExact($base, "yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$dt)) {
                if ($dt -lt $cutoff) {
                    $oldFiles += $f.FullName
                }
            }
        }

        if ($oldFiles.Count -eq 0) {
            Add-Result -Status "PASS" -Name "Retention" -Message "No snapshot files older than $RetentionDays days."
        }
        else {
            Add-Result -Status "FAIL" -Name "Retention" -Message ("Old snapshots still present: " + ($oldFiles -join "; "))
        }
    }
}

$stateDir = Join-Path $PSScriptRoot ".state"
New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
$baselinePath = Join-Path $stateDir ("baseline-{0}.json" -f $DeviceId)

$lastSeenUtc = [DateTime]$deviceInfo.LastSeenUtc
$latestUpdatedUtc = [DateTime]$latestEntry.Meta.UpdatedUtc
$snapshotFilesCount = @(Get-ChildItem -Path $deviceSnapshotDir -File -Filter "*.json" -ErrorAction SilentlyContinue).Count
$baselineCurrent = [PSCustomObject]@{
    DeviceId          = $DeviceId
    DeviceName        = [string]$deviceInfo.DeviceName
    LastSeenUtc       = $lastSeenUtc.ToString("o")
    LatestSnapshotUtc = $latestUpdatedUtc.ToString("o")
    SnapshotSha256    = $manifestHash
    SnapshotFiles     = $snapshotFilesCount
    CheckedAtUtc      = [DateTime]::UtcNow.ToString("o")
}

if ($SaveBaseline) {
    ($baselineCurrent | ConvertTo-Json -Depth 5) | Set-Content -Path $baselinePath -Encoding UTF8
    Add-Result -Status "PASS" -Name "BaselineSave" -Message "Saved baseline to $baselinePath"
}

if ($CheckAgainstBaseline) {
    if (-not (Test-Path $baselinePath)) {
        Add-Result -Status "FAIL" -Name "BaselineCompare" -Message "Baseline missing: $baselinePath"
    }
    else {
        $baselinePrev = Get-Content -Path $baselinePath -Raw | ConvertFrom-Json
        $prevLastSeen = [DateTime]$baselinePrev.LastSeenUtc
        $prevLatest = [DateTime]$baselinePrev.LatestSnapshotUtc

        if ($lastSeenUtc -gt $prevLastSeen) {
            Add-Result -Status "PASS" -Name "BaselineLastSeen" -Message "LastSeenUtc increased ($prevLastSeen -> $lastSeenUtc)."
        }
        elseif ($lastSeenUtc -eq $prevLastSeen) {
            Add-Result -Status "WARN" -Name "BaselineLastSeen" -Message "LastSeenUtc unchanged. Sync might not have run since baseline."
        }
        else {
            Add-Result -Status "FAIL" -Name "BaselineLastSeen" -Message "LastSeenUtc moved backwards ($prevLastSeen -> $lastSeenUtc)."
        }

        if ($latestUpdatedUtc -gt $prevLatest) {
            Add-Result -Status "PASS" -Name "BaselineLatestSnapshot" -Message "Latest snapshot timestamp increased."
        }
        elseif ($latestUpdatedUtc -eq $prevLatest) {
            Add-Result -Status "WARN" -Name "BaselineLatestSnapshot" -Message "Latest snapshot timestamp unchanged."
        }
        else {
            Add-Result -Status "FAIL" -Name "BaselineLatestSnapshot" -Message "Latest snapshot timestamp moved backwards."
        }
    }
}

$Results | Format-Table -AutoSize | Out-Host

$failCount = @($Results | Where-Object { $_.Status -eq "FAIL" }).Count
$warnCount = @($Results | Where-Object { $_.Status -eq "WARN" }).Count
Write-Host ""
Write-Host ("Summary: FAIL={0} WARN={1} PASS={2}" -f $failCount, $warnCount, (@($Results | Where-Object { $_.Status -eq "PASS" }).Count))

if ($failCount -gt 0) {
    exit 1
}

exit 0
