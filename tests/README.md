# Sync Regression Tests

Use this script to validate sync output after changes:

- Script: `tests\Test-SyncFolder.ps1`
- Sync root argument: folder that contains `myvivesync\`

## 1) Initial baseline

Run after a known-good sync:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Test-SyncFolder.ps1 `
  -SyncRoot "H:\Documentos\TestSync" `
  -ExpectedDeviceName "PC-LEGIONRenamed" `
  -ExpectedMinCoreGames 1 `
  -SaveBaseline
```

## 2) Compare after updates

After installing a new plugin build and running sync at least once:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Test-SyncFolder.ps1 `
  -SyncRoot "H:\Documentos\TestSync" `
  -ExpectedDeviceName "PC-LEGIONRenamed" `
  -ExpectedMinCoreGames 1 `
  -CheckAgainstBaseline
```

## 3) Retention test (7-day prune)

1. Seed old fake snapshots:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Test-SyncFolder.ps1 `
  -SyncRoot "H:\Documentos\TestSync" `
  -SeedOldSnapshots
```

2. Run manual sync in Playnite once.

3. Verify old snapshots were removed:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Test-SyncFolder.ps1 `
  -SyncRoot "H:\Documentos\TestSync" `
  -CheckRetention
```

## Notes

- Exit code `0` means pass (or warnings only).
- Exit code `1` means at least one failed check.
- Baselines are stored under `tests\.state\`.

## GameActivity Time Tests

Validate total/session/day math and device mapping from GameActivity files:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Test-GameActivityTotals.ps1 `
  -ExtensionDataPath "$env:APPDATA\Playnite\ExtensionsData\afbb1a0d-04a1-4d0c-9afa-c6e42ca855b4" `
  -GameNameContains "Tiny Tina's Wonderlands" `
  -ExpectedDeviceNames @("PC-LEGION","device2")
```

## Run All Tests

Run both sync-layout and GameActivity checks:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Run-All.ps1 `
  -SyncRoot "H:\Documentos\TestSync" `
  -ExpectedDeviceName "PC-LEGIONRenamed" `
  -ExpectedMinCoreGames 1
```

## Inject Fake Mismatches

Generate synthetic remote mismatch data (core fields + GameActivity sessions) into sync folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Inject-FakeMismatches.ps1 `
  -SyncRoot "H:\Documentos\TestSync" `
  -RemoteDeviceId "deviceTestMismatch" `
  -RemoteDeviceName "Device Test Mismatch" `
  -GameNameContains "Minecraft Launcher"
```

Then run manual sync in Playnite and validate:
- conflicts are detected for changed Minecraft Launcher core fields
- conflict actions apply correctly
- GameActivity sessions are imported according to selected `GameActivity Write Mode`
