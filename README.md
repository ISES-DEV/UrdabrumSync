# MyViveSync / UrdabrumSync

Playnite generic plugin for multi-device synchronization of core library metadata, GameActivity sessions, taxonomy, and optional media.

## Index

1. [What This Plugin Does](#what-this-plugin-does)
2. [Current Status and Version](#current-status-and-version)
3. [Main Features](#main-features)
4. [Requirements](#requirements)
5. [Build and Package](#build-and-package)
6. [Install in Playnite](#install-in-playnite)
7. [Quick Start](#quick-start)
8. [Configuration Reference](#configuration-reference)
9. [How Sync Works](#how-sync-works)
10. [Sync Storage Layout](#sync-storage-layout)
11. [Conflict Handling](#conflict-handling)
12. [GameActivity Integration](#gameactivity-integration)
13. [UI and Commands](#ui-and-commands)
14. [Testing Scripts](#testing-scripts)
15. [Troubleshooting](#troubleshooting)
16. [Limitations](#limitations)
17. [Developer Notes](#developer-notes)

## What This Plugin Does

`UrdabrumSync` synchronizes Playnite data between devices using a shared folder. It imports remote changes, merges them with local data, exports the local state back to shared storage, and keeps a conflict queue when values disagree.

Domains covered by sync:
- Core game fields (name, playtime, score, taxonomies, etc.)
- GameActivity sessions
- Taxonomy entities (tags, genres, categories, platforms, etc.)
- Optional media sync (icon/cover/background references or full payload)

## Current Status and Version

- Plugin ID: `7f5b17f1-6b5b-4cc4-b95f-1a8bf5e2f6bc`
- Type: `GenericPlugin`
- Module: `UrdabrumSync.dll`
- Current extension version: `1.0.1` (from `UrdabrumSync/extension.yaml`)

## Main Features

- Deterministic merge of core fields from remote snapshots
- Per-field import/export toggles for core data
- Import/export toggles for GameActivity, taxonomy, and media
- Conflict queue with actions (`KeepLocal`, `KeepRemote`, `UseNewest`, `DecideLater`)
- Daily snapshot export per device with retention pruning
- Remote snapshot loading modes:
  - Full seven-day window
  - Latest per device (without checkpoint)
  - Latest per device (with checkpoint)
- GameActivity API-bridge mode (preferred) plus direct-file fallback mode
- Manual commands in Playnite menu for sync, dump, image recompute, and conflict/status views
- Optional sidebar sync devices/info panel

## Requirements

Runtime:
- Playnite (desktop)
- A writable shared folder accessible by all participating devices

Build:
- .NET SDK that can build `net48`

Recommended for GameActivity sync:
- Forked GameActivity plugin exposing `GameActivity.Services.ExternalSyncBridge`

## Build and Package

### Option A: Standard build

Run from repository root:

```powershell
dotnet build .\UrdabrumSync\UrdabrumSync.csproj -c Release
```

Produced package file:
- `UrdabrumSync\bin\Release\net48\UrdabrumSync.pext`

### Option B: Repository packaging script

```powershell
powershell -ExecutionPolicy Bypass -File .\compile-playnite-extension.ps1
```

This script builds and copies artifacts to:
- `artifacts\playnite\<ExtensionId>\`

## Install in Playnite

1. Open Playnite.
2. Open Add-ons / Extensions manager.
3. Choose install from local file.
4. Select `UrdabrumSync.pext` from the build output.

Optional local copy install script:

```powershell
powershell -ExecutionPolicy Bypass -File .\install-playnite-extension.ps1 -SourcePath .\artifacts\playnite\7f5b17f1-6b5b-4cc4-b95f-1a8bf5e2f6bc
```

## Quick Start

1. Install plugin on each device.
2. Open plugin settings in Playnite.
3. Set a unique `Device Name` per machine.
4. Keep `Device ID` stable per machine (do not reuse across machines).
5. Set `Provider Type = Folder`.
6. Set `Folder Path` to the same shared location on all devices.
7. Enable the triggers you want (`Manual`, `OnStartup`, `OnGameStopped`, `OnLibraryUpdatedDebounced`).
8. Run `@UrdabrumSync -> Manual Sync Now` once per device.

## Configuration Reference

### Identity and provider

- `DeviceName`: Friendly device label shown in status and conflicts.
- `DeviceId`: Stable unique ID for manifest/snapshot ownership.
- `ProviderType`: Currently only `Folder`.
- `FolderPath`: Root shared folder used for sync files.

### Trigger controls

- `Manual`: Enables manual sync command.
- `OnStartup`: Runs sync when Playnite starts.
- `OnGameStopped`: Runs sync after game stop (debounced).
- `OnLibraryUpdatedDebounced`: Runs sync after library changes (debounced).

### Domain toggles (Import)

- `ImportCoreData`
- `ImportGameActivityData`
- `ImportTaxonomyData`
- `ImportMediaData`

### Domain toggles (Export)

- `ExportCoreData`
- `ExportGameActivityData`
- `ExportTaxonomyData`
- `ExportMediaData`

### Per-field core controls

Import and export each have field-level switches for:
- `Name`, `SortingName`, `Description`, `Notes`, `Version`, `ReleaseDate`
- `Playtime`, `PlayCount`, `LastActivity`, `CompletionStatusId`, `UserScore`
- `Favorite`, `Hidden`
- `TagIds`, `CategoryIds`, `GenreIds`, `FeatureIds`, `SeriesIds`
- `DeveloperIds`, `PublisherIds`, `RegionIds`, `PlatformIds`

Use these when you want partial ownership by device (for example, sync playtime but not notes).

### Media modes

`MediaSyncMode`:
- `Off`: No media sync
- `References`: Sync references only
- `Full`: Sync full media payload through provider storage

### Conflict and UI controls

- `ConflictQueueEnabled`: Keeps unresolved differences in conflict queue
- `EnableSyncDevicesTab`: Shows sidebar info tab (requires Playnite restart after changing)

### GameActivity write mode

`GameActivityWriteMode`:
- `UseApiBridge`: Preferred. Uses `ExternalSyncBridge` in forked GameActivity plugin.
- `UseDirectFileEdit`: Fallback. Writes directly to GameActivity files.

Advanced fallback flag:
- `EnableUnsafeGameActivityFileFallback`: Allows fallback file-edit behavior when bridge path fails.

### Remote snapshot processing mode

`RemoteSnapshotSyncMode`:
- `FullSevenDayWindow`: Loads up to seven days per remote device.
- `LatestPerDeviceNoCheckpoint`: Loads latest snapshot per device every run.
- `LatestPerDeviceWithCheckpoint`: Loads latest snapshot only when token changed since last processed state.

## How Sync Works

At each sync run:

1. Validate provider health (folder writable/readable).
2. Read combined manifest state and existing conflicts.
3. Build local snapshot from current Playnite DB.
4. Load remote snapshots according to remote mode.
5. Merge remote core data into local snapshot model.
6. Apply merged core changes to Playnite DB (subject to settings).
7. Import remote GameActivity (bridge mode first, optional fallback).
8. Export current local snapshot if any export domain is enabled.
9. Update manifest/checkpoint state and write conflicts.

If all export domains are disabled, plugin still writes heartbeat/device status to manifest.

## Sync Storage Layout

All data is under the configured `FolderPath`, using base path:
- `urd/v1`

Structure:

```text
<FolderPath>/
  urd/v1/
    manifest.json
    conflicts.json
    manifests/
      <device-id>.json
    snapshots/
      <device-id>/
        YYYY-MM-DD.json
    media/
      ... (only when media mode needs payloads)
```

Important notes:
- Current code uses `urd/v1` paths.
- Some older docs/tests in this repo still reference `myvivesync/v1` and may need alignment.

## Conflict Handling

Conflicts are stored in `urd/v1/conflicts.json` and shown in the conflict UI.

Conflict row core fields:
- Domain (`Core`, `GameActivity`, `Identity`, etc.)
- Canonical game key
- Field name
- Local vs remote value
- Local vs remote timestamps
- Remote device metadata
- Status

Supported actions:
- `KeepLocal`
- `KeepRemote`
- `UseNewest`
- `DecideLater`

You can apply actions to a selected conflict and optionally to similar rows.

## GameActivity Integration

Preferred path:
- Uses reflection to call `GameActivity.Services.ExternalSyncBridge`
- Expects methods that export/import session JSON

Fallback path:
- Directly edits `ExtensionsData/<GameActivityPluginId>/GameActivity/*.json`
- May generate write-lock or verification conflicts if files are busy or invalid

GameActivity plugin ID expected by this plugin:
- `afbb1a0d-04a1-4d0c-9afa-c6e42ca855b4`

If bridge mode is selected but unavailable, plugin raises notification and conflict details.

## UI and Commands

### Main menu (`@UrdabrumSync`)

- `Manual Sync Now`
- `Dump local copy`
- `Recompute All Images Import`
- `Show Sync Status Devices Menu`
- `Open Conflicts Review`

### Sidebar item

When `EnableSyncDevicesTab = true`:
- Sidebar view: `UrdabrumSync Info`
- Shows last sync result, pending conflict count, and known devices

## Testing Scripts

Available in `tests/`:
- `Test-SyncFolder.ps1`
- `Test-GameActivityTotals.ps1`
- `Inject-FakeMismatches.ps1`
- `Run-All.ps1`

Read `tests/README.md` for usage examples.

## Troubleshooting

- Provider health-check fails:
  - Confirm `FolderPath` exists and is writable.
  - Confirm path is shared/accessible on all devices.
- No remote updates imported:
  - Check remote mode; checkpoint mode may intentionally skip unchanged snapshots.
  - Verify other devices are exporting.
- GameActivity not importing:
  - Verify forked GameActivity with bridge exists.
  - Or switch write mode to `UseDirectFileEdit` (with caution).
- Too many conflicts:
  - Review field-level ownership strategy.
  - Disable import/export of fields owned by only one device.
- Sidebar tab not appearing/disappearing:
  - Restart Playnite after changing `Show Sync Devices Tab`.

## Limitations

- Only folder provider is currently implemented.
- Snapshot naming is daily (`YYYY-MM-DD.json`), so multiple same-day runs overwrite that day's snapshot for a device.
- Older auxiliary scripts/tests in this repo may still target legacy path naming.
