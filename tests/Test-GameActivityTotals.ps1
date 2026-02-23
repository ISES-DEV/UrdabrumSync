param(
    [string]$ExtensionDataPath = "$env:APPDATA\Playnite\ExtensionsData\afbb1a0d-04a1-4d0c-9afa-c6e42ca855b4",
    [string]$GameNameContains = "Tiny Tina's Wonderlands",
    [string[]]$ExpectedDeviceNames = @("PC-LEGION", "device2"),
    [ValidateSet("Utc", "Local")]
    [string]$DayBucket = "Utc"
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

function Get-DayKey {
    param(
        [Parameter(Mandatory = $true)]
        [datetime]$DateTimeValue,
        [Parameter(Mandatory = $true)]
        [string]$Mode
    )

    if ($Mode -eq "Local") {
        return $DateTimeValue.ToLocalTime().ToString("yyyy-MM-dd")
    }

    return $DateTimeValue.ToUniversalTime().ToString("yyyy-MM-dd")
}

$Results = [System.Collections.Generic.List[object]]::new()

$configsPath = Join-Path $ExtensionDataPath "Configurations.json"
$activityPath = Join-Path $ExtensionDataPath "GameActivity"

if (-not (Test-Path $configsPath)) {
    Add-Result -Status "FAIL" -Name "ConfigurationsFile" -Message "Missing file: $configsPath"
    $Results | Format-Table -AutoSize | Out-Host
    exit 1
}

if (-not (Test-Path $activityPath)) {
    Add-Result -Status "FAIL" -Name "ActivityFolder" -Message "Missing folder: $activityPath"
    $Results | Format-Table -AutoSize | Out-Host
    exit 1
}

$configs = Get-Content $configsPath -Raw | ConvertFrom-Json
if (@($configs).Count -eq 0) {
    Add-Result -Status "FAIL" -Name "ConfigurationsData" -Message "No configurations found in Configurations.json."
    $Results | Format-Table -AutoSize | Out-Host
    exit 1
}

Add-Result -Status "PASS" -Name "ConfigurationsData" -Message ("Loaded {0} configurations." -f @($configs).Count)

$files = Get-ChildItem -Path $activityPath -File -Filter "*.json"
if (@($files).Count -eq 0) {
    Add-Result -Status "FAIL" -Name "GameActivityFiles" -Message "No game activity json files found."
    $Results | Format-Table -AutoSize | Out-Host
    exit 1
}

Add-Result -Status "PASS" -Name "GameActivityFiles" -Message ("Loaded {0} game activity files." -f @($files).Count)

$targetGame = $null

foreach ($file in $files) {
    $obj = Get-Content $file.FullName -Raw | ConvertFrom-Json
    $items = @($obj.Items)
    if ($items.Count -eq 0) {
        continue
    }

    $sum = [int64](($items | Measure-Object -Property ElapsedSeconds -Sum).Sum)
    $sessionPlaytime = [int64]$obj.SessionPlaytime
    if ($sum -eq $sessionPlaytime) {
        Add-Result -Status "PASS" -Name "SessionPlaytime:$($obj.Name)" -Message ("Sum={0} matches SessionPlaytime." -f $sum)
    }
    else {
        Add-Result -Status "FAIL" -Name "SessionPlaytime:$($obj.Name)" -Message ("Sum={0} differs from SessionPlaytime={1} in {2}" -f $sum, $sessionPlaytime, $file.Name)
    }

    foreach ($item in $items) {
        $cfgIndex = [int]$item.IdConfiguration
        if ($cfgIndex -lt 0 -or $cfgIndex -ge @($configs).Count) {
            Add-Result -Status "FAIL" -Name "ConfigIndex:$($obj.Name)" -Message ("Invalid IdConfiguration={0} in {1}" -f $cfgIndex, $file.Name)
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($GameNameContains) -and $obj.Name -like "*$GameNameContains*") {
        $targetGame = $obj
    }
}

if ($null -eq $targetGame) {
    Add-Result -Status "WARN" -Name "TargetGame" -Message "Target game not found with filter '$GameNameContains'."
}
else {
    $items = @($targetGame.Items)
    $byDay = @{}
    foreach ($item in $items) {
        $day = Get-DayKey -DateTimeValue ([datetime]$item.DateSession) -Mode $DayBucket
        if (-not $byDay.ContainsKey($day)) {
            $byDay[$day] = [int64]0
        }
        $byDay[$day] += [int64]$item.ElapsedSeconds
    }

    $dayTotal = [int64](($byDay.Values | Measure-Object -Sum).Sum)
    $fullTotal = [int64](($items | Measure-Object -Property ElapsedSeconds -Sum).Sum)
    if ($dayTotal -eq $fullTotal) {
        Add-Result -Status "PASS" -Name "DayAggregation:$($targetGame.Name)" -Message ("Day totals ({0}) match full total ({1})." -f $dayTotal, $fullTotal)
    }
    else {
        Add-Result -Status "FAIL" -Name "DayAggregation:$($targetGame.Name)" -Message ("Day totals ({0}) differ from full total ({1})." -f $dayTotal, $fullTotal)
    }

    $seenDevices = @{}
    foreach ($item in $items) {
        $idx = [int]$item.IdConfiguration
        if ($idx -ge 0 -and $idx -lt @($configs).Count) {
            $n = [string]$configs[$idx].Name
            if (-not [string]::IsNullOrWhiteSpace($n)) {
                $seenDevices[$n] = $true
            }
        }
    }

    foreach ($expected in $ExpectedDeviceNames) {
        if ($seenDevices.ContainsKey($expected)) {
            Add-Result -Status "PASS" -Name "DeviceSeen:$expected" -Message "'$expected' found in $($targetGame.Name) sessions."
        }
        else {
            Add-Result -Status "WARN" -Name "DeviceSeen:$expected" -Message "'$expected' not found in $($targetGame.Name) sessions."
        }
    }

    $dayLines = $byDay.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value)s" }
    Add-Result -Status "PASS" -Name "DayBreakdown:$($targetGame.Name)" -Message ($dayLines -join ", ")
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
