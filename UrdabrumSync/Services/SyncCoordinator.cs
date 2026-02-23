using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Playnite.SDK;
using Playnite.SDK.Models;
using UrdabrumSync.Models.Settings;
using UrdabrumSync.Models.Snapshot;
using UrdabrumSync.Sync;
using UrdabrumSync.ViewModels;

namespace UrdabrumSync.Services
{
    public class SyncCoordinator
    {
        private class BridgeImportResult
        {
            public int Applied { get; set; }
            public int Updated { get; set; }
            public int Skipped { get; set; }
            public int Errors { get; set; }
            public string Error { get; set; }
        }

        private class BridgeExportSession
        {
            public string GameId { get; set; }
            public string SourceId { get; set; }
            public List<string> PlatformIds { get; set; } = new List<string>();
            public int IdConfiguration { get; set; } = -1;
            public string ConfigurationName { get; set; }
            public string GameActionName { get; set; }
            public DateTime DateSessionUtc { get; set; }
            public ulong ElapsedSeconds { get; set; }
        }

        private enum MergeWriteResult
        {
            None = 0,
            Applied = 1,
            Updated = 2,
            Locked = 3,
            VerificationFailed = 4
        }

        private const string SyncBase = "urd/v1";
        private const string ManifestPath = SyncBase + "/manifest.json";
        private const string ManifestsBasePath = SyncBase + "/manifests";
        private const string ConflictsPath = SyncBase + "/conflicts.json";
        private const string GameActivityPluginId = "afbb1a0d-04a1-4d0c-9afa-c6e42ca855b4";

        private sealed class TaxonomyBinding
        {
            public string CollectionName { get; set; }
            public string ModelTypeName { get; set; }
            public Func<TaxonomySnapshotV1, Dictionary<string, string>> SnapshotMap { get; set; }
        }

        private sealed class RemoteSnapshotLoadResult
        {
            public List<SnapshotEnvelopeV1> Snapshots { get; set; } = new List<SnapshotEnvelopeV1>();
            public Dictionary<string, string> ProcessedTokensByRemoteDevice { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly List<TaxonomyBinding> TaxonomyBindings = new List<TaxonomyBinding>
        {
            new TaxonomyBinding { CollectionName = "Tags", ModelTypeName = "Tag", SnapshotMap = t => t.Tags },
            new TaxonomyBinding { CollectionName = "Categories", ModelTypeName = "Category", SnapshotMap = t => t.Categories },
            new TaxonomyBinding { CollectionName = "Genres", ModelTypeName = "Genre", SnapshotMap = t => t.Genres },
            new TaxonomyBinding { CollectionName = "Features", ModelTypeName = "GameFeature", SnapshotMap = t => t.Features },
            new TaxonomyBinding { CollectionName = "Series", ModelTypeName = "Series", SnapshotMap = t => t.Series },
            new TaxonomyBinding { CollectionName = "Developers", ModelTypeName = "Developer", SnapshotMap = t => t.Developers },
            new TaxonomyBinding { CollectionName = "Publishers", ModelTypeName = "Publisher", SnapshotMap = t => t.Publishers },
            new TaxonomyBinding { CollectionName = "Regions", ModelTypeName = "Region", SnapshotMap = t => t.Regions },
            new TaxonomyBinding { CollectionName = "Platforms", ModelTypeName = "Platform", SnapshotMap = t => t.Platforms },
            new TaxonomyBinding { CollectionName = "CompletionStatuses", ModelTypeName = "CompletionStatus", SnapshotMap = t => t.CompletionStatuses }
        };

        private readonly IPlayniteAPI api;
        private readonly UrdabrumSyncSettingsViewModel settingsVm;
        private readonly SemaphoreSlim syncGate = new SemaphoreSlim(1, 1);

        public DateTime? LastRunUtc { get; private set; }
        public string LastResultText { get; private set; } = "Never synced";
        public int PendingConflictCount { get; private set; }
        public bool IsApplyingLocalChanges { get; private set; }

        public SyncCoordinator(IPlayniteAPI api, UrdabrumSyncSettingsViewModel settingsVm)
        {
            this.api = api;
            this.settingsVm = settingsVm;
        }

        public async Task RunSyncAsync(SyncTrigger trigger, CancellationToken cancellationToken = default)
        {
            await syncGate.WaitAsync(cancellationToken);
            try
            {
                if (!IsTriggerEnabled(trigger))
                {
                    LastResultText = "Sync skipped. Trigger disabled: " + trigger;
                    return;
                }

                var settings = settingsVm.Settings;
                var provider = new FolderSyncProvider(settings.FolderPath);
                var health = provider.CheckHealth();
                if (!health.IsHealthy)
                {
                    LastResultText = health.Message;
                    api.Notifications.Add("urdabrumSyncProviderError", health.Message, NotificationType.Error);
                    return;
                }

                var manifest = ReadCombinedManifest(provider, settings.DeviceId);
                var existingConflicts = ReadJsonOrDefault(provider, ConflictsPath, new List<ConflictItemV1>());

                var localSnapshot = BuildLocalSnapshot(settings);
                var remoteMode = settings.RemoteSnapshotSyncMode;
                var remoteLoad = (settings.ImportCoreData || settings.ImportGameActivityData || settings.ImportTaxonomyData)
                    ? LoadRemoteSnapshots(provider, manifest, settings.DeviceId, remoteMode)
                    : new RemoteSnapshotLoadResult();
                var remoteSnapshots = remoteLoad.Snapshots;
                var remoteGameActivityAvailable = remoteSnapshots.Sum(x => x?.GameActivities?.Count ?? 0);

                List<ConflictItemV1> mergedConflicts;
                if (settings.ImportCoreData)
                {
                    var remoteMergedByCanonical = BuildRemoteMergedCoreState(remoteSnapshots);
                    mergedConflicts = MergeRemoteIntoLocalSnapshot(
                        localSnapshot,
                        remoteMergedByCanonical,
                        existingConflicts,
                        settings.ConflictQueueEnabled,
                        settings.ImportMediaData && settings.MediaSyncMode != MediaSyncMode.Off);
                }
                else
                {
                    mergedConflicts = existingConflicts ?? new List<ConflictItemV1>();
                }

                var syncedTaxonomy = settings.ImportTaxonomyData ? SyncTaxonomyFromRemoteSnapshots(remoteSnapshots) : 0;
                var updatedGames = settings.ImportCoreData
                    ? ApplyMergedSnapshotToDatabase(localSnapshot, provider, manifest, settings.DeviceId, settings.ImportMediaData)
                    : 0;
                var appliedGameActivitySessions = settings.ImportGameActivityData
                    ? ApplyRemoteGameActivity(remoteSnapshots, localSnapshot, mergedConflicts, settings.ConflictQueueEnabled)
                    : 0;

                var exportedSnapshots = 0;
                var exportedGameActivitySessions = 0;
                if (HasAnyExportEnabled(settings))
                {
                    var exportSnapshot = BuildExportSnapshot(localSnapshot, settings, provider, manifest, forceMediaRecompute: false);
                    exportedGameActivitySessions = exportSnapshot?.GameActivities?.Count ?? 0;
                    PersistSnapshotAndManifest(provider, manifest, settings, exportSnapshot, pruneSnapshots: true);
                    exportedSnapshots = 1;
                }
                else
                {
                    PersistManifestHeartbeatOnly(provider, manifest, settings);
                }

                UpdateRemoteSnapshotCheckpoint(manifest, settings.DeviceId, remoteLoad.ProcessedTokensByRemoteDevice);
                provider.WriteTextAtomic(ConflictsPath, Serialize(mergedConflicts));
                provider.WriteTextAtomic(GetDeviceManifestPath(settings.DeviceId), Serialize(manifest));


                PendingConflictCount = mergedConflicts.Count(IsPendingConflict);
                LastRunUtc = DateTime.UtcNow;
                var noNewSnapshotsDetected = remoteMode == RemoteSnapshotSyncMode.LatestPerDeviceWithCheckpoint &&
                                             (settings.ImportCoreData || settings.ImportGameActivityData || settings.ImportTaxonomyData) &&
                                             remoteSnapshots.Count == 0;
                LastResultText = $"Sync complete. Applied {updatedGames} core update(s), {appliedGameActivitySessions} GameActivity session(s), {syncedTaxonomy} taxonomy item(s), exported {exportedSnapshots} snapshot(s), exported GameActivity sessions: {exportedGameActivitySessions}, remote GameActivity sessions available: {remoteGameActivityAvailable}." +
                                 (noNewSnapshotsDetected ? " No new snapshots detected." : string.Empty);
                api.Notifications.Add(
                    "urdabrumSyncStatus",
                    $"urdabrumSync: {LastResultText} Conflicts: {PendingConflictCount}",
                    NotificationType.Info);
            }
            catch (Exception ex)
            {
                LastResultText = "Sync failed: " + ex.Message;
                api.Notifications.Add("urdabrumSyncSyncError", LastResultText, NotificationType.Error);
            }
            finally
            {
                syncGate.Release();
            }
        }

        private bool IsTriggerEnabled(SyncTrigger trigger)
        {
            var settings = settingsVm.Settings;
            switch (trigger)
            {
                case SyncTrigger.Manual:
                    return settings.Manual;
                case SyncTrigger.OnStartup:
                    return settings.OnStartup;
                case SyncTrigger.OnGameStopped:
                    return settings.OnGameStopped;
                case SyncTrigger.OnLibraryUpdatedDebounced:
                    return settings.OnLibraryUpdatedDebounced;
                default:
                    return false;
            }
        }

        public async Task RunManualDumpToSyncAsync(CancellationToken cancellationToken = default)
        {
            await syncGate.WaitAsync(cancellationToken);
            try
            {
                var settings = settingsVm.Settings;
                if (!HasAnyExportEnabled(settings))
                {
                    LastResultText = "Manual dump skipped. All export toggles are disabled.";
                    api.Notifications.Add("urdabrumSyncDumpSkipped", "urdabrumSync: manual dump skipped (no export options enabled).", NotificationType.Info);
                    return;
                }

                var provider = new FolderSyncProvider(settings.FolderPath);
                var health = provider.CheckHealth();
                if (!health.IsHealthy)
                {
                    LastResultText = health.Message;
                    api.Notifications.Add("urdabrumSyncProviderError", health.Message, NotificationType.Error);
                    return;
                }

                var manifest = ReadCombinedManifest(provider, settings.DeviceId);
                var localSnapshot = BuildLocalSnapshot(settings);
                var exportSnapshot = BuildExportSnapshot(localSnapshot, settings, provider, manifest, forceMediaRecompute: false);
                PersistSnapshotAndManifest(provider, manifest, settings, exportSnapshot, pruneSnapshots: true);
                var exportedGameActivitySessions = exportSnapshot?.GameActivities?.Count ?? 0;

                var existingConflicts = ReadJsonOrDefault(provider, ConflictsPath, new List<ConflictItemV1>());
                PendingConflictCount = existingConflicts.Count(IsPendingConflict);
                LastRunUtc = DateTime.UtcNow;
                LastResultText = $"Manual dump complete. Local data exported without import/apply. Exported GameActivity sessions: {exportedGameActivitySessions}.";
                api.Notifications.Add("urdabrumSyncDumpStatus", "urdabrumSync: manual dump exported local snapshot.", NotificationType.Info);
            }
            catch (Exception ex)
            {
                LastResultText = "Manual dump failed: " + ex.Message;
                api.Notifications.Add("urdabrumSyncDumpError", LastResultText, NotificationType.Error);
            }
            finally
            {
                syncGate.Release();
            }
        }

        public void RunShutdownExport()
        {
            try
            {
                RunManualDumpToSyncAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch
            {
                // App is shutting down, avoid surfacing UI errors here.
            }
        }

        public async Task RunRecomputeAllImagesImportAsync(CancellationToken cancellationToken = default)
        {
            await syncGate.WaitAsync(cancellationToken);
            try
            {
                var settings = settingsVm.Settings;
                if (!settings.ImportCoreData || !settings.ImportMediaData || settings.MediaSyncMode != MediaSyncMode.Full)
                {
                    LastResultText = "Recompute images import skipped. Requires Import Core Data + Import Media Data + Media Sync Mode Full.";
                    api.Notifications.Add("urdabrumSyncRecomputeImagesSkipped", "urdabrumSync: enable import core/media and Full media mode first.", NotificationType.Info);
                    return;
                }

                var provider = new FolderSyncProvider(settings.FolderPath);
                var health = provider.CheckHealth();
                if (!health.IsHealthy)
                {
                    LastResultText = health.Message;
                    api.Notifications.Add("urdabrumSyncProviderError", health.Message, NotificationType.Error);
                    return;
                }

                var manifest = ReadCombinedManifest(provider, settings.DeviceId);
                var existingConflicts = ReadJsonOrDefault(provider, ConflictsPath, new List<ConflictItemV1>());
                var localSnapshot = BuildLocalSnapshot(settings);
                var remoteLoad = LoadRemoteSnapshots(provider, manifest, settings.DeviceId, RemoteSnapshotSyncMode.FullSevenDayWindow);
                var remoteSnapshots = remoteLoad.Snapshots;
                if (remoteSnapshots.Count == 0)
                {
                    LastResultText = "Recompute images import skipped. No remote snapshots available.";
                    api.Notifications.Add("urdabrumSyncRecomputeImagesSkipped", "urdabrumSync: no remote snapshots available for image import.", NotificationType.Info);
                    return;
                }

                var remoteMergedByCanonical = BuildRemoteMergedCoreState(remoteSnapshots);
                var mergedConflicts = MergeRemoteIntoLocalSnapshot(localSnapshot, remoteMergedByCanonical, existingConflicts, settings.ConflictQueueEnabled, includeMediaConflicts: true);
                var updatedGames = ApplyMergedSnapshotToDatabase(localSnapshot, provider, manifest, settings.DeviceId, allowMediaImport: true, forceMediaImport: true);
                PendingConflictCount = mergedConflicts.Count(IsPendingConflict);

                provider.WriteTextAtomic(ConflictsPath, Serialize(mergedConflicts));
                provider.WriteTextAtomic(GetDeviceManifestPath(settings.DeviceId), Serialize(manifest));
                LastRunUtc = DateTime.UtcNow;
                LastResultText = $"Force image import complete. Applied {updatedGames} game update(s).";
                api.Notifications.Add("urdabrumSyncRecomputeImagesStatus", "urdabrumSync: forced image import completed.", NotificationType.Info);
            }
            catch (Exception ex)
            {
                LastResultText = "Recompute images import failed: " + ex.Message;
                api.Notifications.Add("urdabrumSyncRecomputeImagesError", LastResultText, NotificationType.Error);
            }
            finally
            {
                syncGate.Release();
            }
        }

        private SnapshotEnvelopeV1 BuildLocalSnapshot(SyncSettings settings)
        {
            var envelope = new SnapshotEnvelopeV1
            {
                DeviceId = settings.DeviceId,
                DeviceName = settings.DeviceName,
                CreatedUtc = DateTime.UtcNow,
                Taxonomy = BuildLocalTaxonomySnapshot()
            };

            foreach (var game in api.Database.Games)
            {
                envelope.CoreGames.Add(new CoreGameRecordV1
                {
                    CanonicalGameKey = BuildCanonicalKey(game.SourceId, game.GameId, game.Name),
                    PlayniteId = game.Id,
                    SourceId = game.SourceId,
                    GameId = game.GameId?.ToString(),
                    Name = game.Name,
                    SortingName = game.SortingName,
                    Description = game.Description,
                    Notes = game.Notes,
                    Version = game.Version,
                    ReleaseDate = game.ReleaseDate?.ToString(),
                    IconRef = game.Icon,
                    CoverImageRef = game.CoverImage,
                    BackgroundImageRef = game.BackgroundImage,
                    Playtime = game.Playtime,
                    PlayCount = game.PlayCount,
                    LastActivity = game.LastActivity,
                    CompletionStatusId = game.CompletionStatusId,
                    UserScore = game.UserScore,
                    Favorite = game.Favorite,
                    Hidden = game.Hidden,
                    TagIds = game.TagIds?.ToList() ?? new List<Guid>(),
                    CategoryIds = game.CategoryIds?.ToList() ?? new List<Guid>(),
                    GenreIds = game.GenreIds?.ToList() ?? new List<Guid>(),
                    FeatureIds = game.FeatureIds?.ToList() ?? new List<Guid>(),
                    SeriesIds = game.SeriesIds?.ToList() ?? new List<Guid>(),
                    DeveloperIds = game.DeveloperIds?.ToList() ?? new List<Guid>(),
                    PublisherIds = game.PublisherIds?.ToList() ?? new List<Guid>(),
                    RegionIds = game.RegionIds?.ToList() ?? new List<Guid>(),
                    PlatformIds = game.PlatformIds?.ToList() ?? new List<Guid>(),
                    UpdatedUtc = DateTime.UtcNow
                });
            }

            if (settings.ExportGameActivityData)
            {
                PopulateLocalGameActivitySnapshot(envelope);
            }

            return envelope;
        }

        private void PopulateLocalGameActivitySnapshot(SnapshotEnvelopeV1 envelope)
        {
            if (envelope == null)
            {
                return;
            }

            envelope.Configurations = new ConfigurationsRecordV1();
            envelope.GameActivities = new List<GameActivityRecordV1>();

            if (envelope.CoreGames == null || envelope.CoreGames.Count == 0)
            {
                return;
            }

            if (TryPopulateLocalGameActivityViaBridge(envelope))
            {
                return;
            }

            PopulateLocalGameActivityFromFiles(envelope);
        }

        private bool TryPopulateLocalGameActivityViaBridge(SnapshotEnvelopeV1 envelope)
        {
            try
            {
                var gameActivityAssembly = AppDomain.CurrentDomain
                    .GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "GameActivity", StringComparison.OrdinalIgnoreCase));
                if (gameActivityAssembly == null)
                {
                    return false;
                }

                var bridgeType = gameActivityAssembly.GetType("GameActivity.Services.ExternalSyncBridge");
                var exportMethod = bridgeType?.GetMethod("ExportSessionsJson", BindingFlags.Public | BindingFlags.Static);
                if (exportMethod == null)
                {
                    return false;
                }

                var raw = exportMethod.Invoke(null, null)?.ToString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return false;
                }

                var sessions = JsonConvert.DeserializeObject<List<BridgeExportSession>>(raw) ?? new List<BridgeExportSession>();
                if (sessions.Count == 0)
                {
                    return false;
                }
                var coreByPlayniteId = envelope.CoreGames
                    .GroupBy(x => x.PlayniteId)
                    .ToDictionary(x => x.Key, x => x.First());

                var configIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var session in sessions)
                {
                    if (session == null || !Guid.TryParse(session.GameId, out var playniteId))
                    {
                        continue;
                    }

                    if (!coreByPlayniteId.TryGetValue(playniteId, out var core))
                    {
                        continue;
                    }

                    var configName = string.IsNullOrWhiteSpace(session.ConfigurationName)
                        ? "Default"
                        : session.ConfigurationName.Trim();
                    if (!configIndexByName.ContainsKey(configName))
                    {
                        configIndexByName[configName] = configIndexByName.Count;
                    }

                    var sourceGuid = Guid.TryParse(session.SourceId, out var parsedSource)
                        ? parsedSource
                        : (core.SourceId ?? Guid.Empty);
                    var dateUtc = session.DateSessionUtc.ToUniversalTime();
                    var action = string.IsNullOrWhiteSpace(session.GameActionName) ? "Default action" : session.GameActionName;
                    var key = BuildSessionKey(dateUtc, sourceGuid, action, configName);
                    if (!dedup.Add(core.CanonicalGameKey + "|" + key))
                    {
                        continue;
                    }

                    envelope.GameActivities.Add(new GameActivityRecordV1
                    {
                        CanonicalGameKey = core.CanonicalGameKey,
                        SourceId = sourceGuid.ToString("D"),
                        GameActionName = action,
                        ConfigurationName = configName,
                        DateSession = dateUtc,
                        ElapsedSeconds = (int)Math.Min(session.ElapsedSeconds, int.MaxValue),
                        SessionPlaytime = (int)Math.Min(session.ElapsedSeconds, int.MaxValue),
                        ItemsDetails = new Dictionary<string, int>(),
                        UpdatedUtc = DateTime.UtcNow
                    });
                }

                envelope.Configurations.Mappings = configIndexByName
                    .Select(kv => new ConfigurationMapItemV1 { Name = kv.Key, Index = kv.Value })
                    .OrderBy(x => x.Index)
                    .ToList();
                if (envelope.Configurations.Mappings.Count == 0)
                {
                    envelope.Configurations.Mappings.Add(new ConfigurationMapItemV1 { Name = "Default", Index = 0 });
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private void PopulateLocalGameActivityFromFiles(SnapshotEnvelopeV1 envelope)
        {
            var root = ResolveGameActivityDataRoot();
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            var configPath = Path.Combine(root, "Configurations.json");
            var configs = ReadOrInitConfigurations(configPath);
            var configNames = configs
                .Select((x, index) => new ConfigurationMapItemV1
                {
                    Name = x?["Name"]?.ToString() ?? "Default",
                    Index = index
                })
                .ToList();
            if (configNames.Count == 0)
            {
                configNames.Add(new ConfigurationMapItemV1 { Name = "Default", Index = 0 });
            }
            envelope.Configurations.Mappings = configNames;

            var gameActivityDir = Path.Combine(root, "GameActivity");
            if (!Directory.Exists(gameActivityDir))
            {
                return;
            }

            var coreByPlayniteId = envelope.CoreGames
                .GroupBy(x => x.PlayniteId)
                .ToDictionary(x => x.Key, x => x.First());
            var configNameByIndex = configNames.ToDictionary(x => x.Index, x => x.Name ?? "Default");
            var dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in Directory.GetFiles(gameActivityDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var fileWriteUtc = File.GetLastWriteTimeUtc(file);
                    var rootJson = JObject.Parse(ReadTextFileWithRetry(file));
                    var playniteId = rootJson["Id"]?.ToObject<Guid?>() ?? ParseGuidFromFileName(file);
                    if (!playniteId.HasValue || !coreByPlayniteId.TryGetValue(playniteId.Value, out var core))
                    {
                        continue;
                    }

                    var sessions = rootJson["Items"] as JArray;
                    if (sessions == null)
                    {
                        continue;
                    }

                    foreach (var token in sessions.OfType<JObject>())
                    {
                        var dateSession = token["DateSession"]?.ToObject<DateTime?>()?.ToUniversalTime();
                        if (!dateSession.HasValue)
                        {
                            continue;
                        }

                        var elapsedLong = token["ElapsedSeconds"]?.ToObject<long?>() ?? 0L;
                        if (elapsedLong < 0)
                        {
                            elapsedLong = 0;
                        }
                        var elapsed = (int)Math.Min(elapsedLong, int.MaxValue);

                        var sourceGuid = token["SourceID"]?.ToObject<Guid?>() ?? (core.SourceId ?? Guid.Empty);
                        var configIndex = token["IdConfiguration"]?.ToObject<int?>() ?? 0;
                        var configName = configNameByIndex.TryGetValue(configIndex, out var foundConfigName)
                            ? foundConfigName
                            : "Default";
                        var action = token["GameActionName"]?.ToString();
                        if (string.IsNullOrWhiteSpace(action))
                        {
                            action = "Default action";
                        }

                        var key = BuildSessionKey(dateSession.Value, sourceGuid, action, configName);
                        if (!dedup.Add(core.CanonicalGameKey + "|" + key))
                        {
                            continue;
                        }

                        envelope.GameActivities.Add(new GameActivityRecordV1
                        {
                            CanonicalGameKey = core.CanonicalGameKey,
                            SourceId = sourceGuid.ToString("D"),
                            GameActionName = action,
                            ConfigurationName = configName,
                            DateSession = dateSession.Value,
                            ElapsedSeconds = elapsed,
                            SessionPlaytime = elapsed,
                            ItemsDetails = new Dictionary<string, int>(),
                            UpdatedUtc = fileWriteUtc
                        });
                    }
                }
                catch
                {
                    // Skip unreadable activity file and keep processing others.
                }
            }
        }

        private static Guid? ParseGuidFromFileName(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (Guid.TryParse(name, out var parsed))
            {
                return parsed;
            }

            return null;
        }

        private TaxonomySnapshotV1 BuildLocalTaxonomySnapshot()
        {
            var snapshot = new TaxonomySnapshotV1();
            foreach (var binding in TaxonomyBindings)
            {
                var map = binding.SnapshotMap(snapshot);
                foreach (var item in GetTaxonomyNameMap(binding.CollectionName))
                {
                    map[item.Key.ToString("D")] = item.Value;
                }
            }

            return snapshot;
        }

        private static bool HasAnyExportEnabled(SyncSettings settings)
        {
            if (settings == null)
            {
                return false;
            }

            return settings.ExportCoreData ||
                   settings.ExportGameActivityData ||
                   settings.ExportTaxonomyData ||
                   settings.ExportMediaData;
        }

        private SnapshotEnvelopeV1 BuildExportSnapshot(SnapshotEnvelopeV1 localSnapshot, SyncSettings settings, ISyncProvider provider, ManifestV1 manifest, bool forceMediaRecompute)
        {
            var exportSnapshot = new SnapshotEnvelopeV1
            {
                SchemaVersion = localSnapshot?.SchemaVersion ?? 1,
                DeviceId = settings.DeviceId,
                DeviceName = settings.DeviceName,
                CreatedUtc = DateTime.UtcNow,
                Configurations = (settings.ExportGameActivityData && localSnapshot != null)
                    ? localSnapshot.Configurations ?? new ConfigurationsRecordV1()
                    : new ConfigurationsRecordV1(),
                UnresolvedConflicts = localSnapshot?.UnresolvedConflicts?.ToList() ?? new List<ConflictItemV1>(),
                Taxonomy = settings.ExportTaxonomyData ? BuildLocalTaxonomySnapshot() : new TaxonomySnapshotV1()
            };

            if (settings.ExportCoreData && localSnapshot?.CoreGames != null)
            {
                foreach (var game in localSnapshot.CoreGames)
                {
                    var clone = CloneCoreGameRecord(game);
                    ApplyCoreExportPolicy(clone, settings);
                    var canExportMedia = settings.ExportMediaData && settings.MediaSyncMode != MediaSyncMode.Off;

                    if (!canExportMedia)
                    {
                        clone.IconRef = null;
                        clone.CoverImageRef = null;
                        clone.BackgroundImageRef = null;
                        clone.IconFullPayloadPath = null;
                        clone.CoverFullPayloadPath = null;
                        clone.BackgroundFullPayloadPath = null;
                    }
                    else if (settings.MediaSyncMode == MediaSyncMode.References)
                    {
                        clone.IconFullPayloadPath = null;
                        clone.CoverFullPayloadPath = null;
                        clone.BackgroundFullPayloadPath = null;
                    }
                    else if (settings.MediaSyncMode == MediaSyncMode.Full)
                    {
                        clone.IconFullPayloadPath = TryExportMediaPayload(provider, manifest, settings.DeviceId, clone.PlayniteId, "icon", clone.IconRef, forceMediaRecompute);
                        clone.CoverFullPayloadPath = TryExportMediaPayload(provider, manifest, settings.DeviceId, clone.PlayniteId, "cover", clone.CoverImageRef, forceMediaRecompute);
                        clone.BackgroundFullPayloadPath = TryExportMediaPayload(provider, manifest, settings.DeviceId, clone.PlayniteId, "background", clone.BackgroundImageRef, forceMediaRecompute);
                    }

                    exportSnapshot.CoreGames.Add(clone);
                }
            }

            if (settings.ExportGameActivityData && localSnapshot?.GameActivities != null)
            {
                exportSnapshot.GameActivities = localSnapshot.GameActivities.ToList();
            }

            return exportSnapshot;
        }

        private void PersistSnapshotAndManifest(ISyncProvider provider, ManifestV1 manifest, SyncSettings settings, SnapshotEnvelopeV1 snapshot, bool pruneSnapshots)
        {
            manifest = MergeWithLatestManifestOnDisk(provider, manifest, settings.DeviceId);
            var snapshotPath = BuildDailySnapshotPath(settings.DeviceId, DateTime.UtcNow);
            var snapshotJson = Serialize(snapshot ?? new SnapshotEnvelopeV1
            {
                DeviceId = settings.DeviceId,
                DeviceName = settings.DeviceName,
                CreatedUtc = DateTime.UtcNow
            });

            provider.WriteTextAtomic(snapshotPath, snapshotJson);

            var nowUtc = DateTime.UtcNow;
            manifest.Devices[settings.DeviceId] = new DeviceManifestEntryV1
            {
                DeviceName = settings.DeviceName,
                LastSeenUtc = nowUtc
            };
            manifest.Files[snapshotPath] = new SnapshotManifestEntryV1
            {
                Sha256 = ComputeSha256(snapshotJson),
                UpdatedUtc = nowUtc
            };
            manifest.LastSuccessfulSyncUtcByDevice[settings.DeviceId] = nowUtc;

            if (pruneSnapshots)
            {
                PruneSnapshots(provider, settings.DeviceId, manifest);
            }

            provider.WriteTextAtomic(GetDeviceManifestPath(settings.DeviceId), Serialize(manifest));
        }

        private void PersistManifestHeartbeatOnly(ISyncProvider provider, ManifestV1 manifest, SyncSettings settings)
        {
            manifest = MergeWithLatestManifestOnDisk(provider, manifest, settings.DeviceId);
            var nowUtc = DateTime.UtcNow;
            manifest.Devices[settings.DeviceId] = new DeviceManifestEntryV1
            {
                DeviceName = settings.DeviceName,
                LastSeenUtc = nowUtc
            };
            manifest.LastSuccessfulSyncUtcByDevice[settings.DeviceId] = nowUtc;
            provider.WriteTextAtomic(GetDeviceManifestPath(settings.DeviceId), Serialize(manifest));
        }

        private static Dictionary<string, string> GetRemoteSnapshotCheckpoint(ManifestV1 manifest, string localDeviceId)
        {
            if (manifest?.LastCheckedRemoteSnapshotByDevice == null || string.IsNullOrWhiteSpace(localDeviceId))
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            if (manifest.LastCheckedRemoteSnapshotByDevice.TryGetValue(localDeviceId, out var existing) && existing != null)
            {
                return new Dictionary<string, string>(existing, StringComparer.OrdinalIgnoreCase);
            }

            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static void UpdateRemoteSnapshotCheckpoint(ManifestV1 manifest, string localDeviceId, Dictionary<string, string> processedTokens)
        {
            if (manifest == null || string.IsNullOrWhiteSpace(localDeviceId) || processedTokens == null || processedTokens.Count == 0)
            {
                return;
            }

            if (manifest.LastCheckedRemoteSnapshotByDevice == null)
            {
                manifest.LastCheckedRemoteSnapshotByDevice = new Dictionary<string, Dictionary<string, string>>();
            }

            if (!manifest.LastCheckedRemoteSnapshotByDevice.TryGetValue(localDeviceId, out var byRemote) || byRemote == null)
            {
                byRemote = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var kv in processedTokens)
            {
                byRemote[kv.Key] = kv.Value;
            }

            manifest.LastCheckedRemoteSnapshotByDevice[localDeviceId] = byRemote;
        }

        private static string BuildSnapshotToken(string relativePath, SnapshotManifestEntryV1 fileMeta)
        {
            return (relativePath ?? string.Empty) + "|" + (fileMeta?.Sha256 ?? string.Empty);
        }

        private static void ApplyCoreImportPolicy(CoreGameRecordV1 local, CoreGameRecordV1 remote, SyncSettings settings)
        {
            if (local == null || remote == null || settings == null)
            {
                return;
            }

            if (!settings.ImportCoreName) { remote.Name = local.Name; }
            if (!settings.ImportCoreSortingName) { remote.SortingName = local.SortingName; }
            if (!settings.ImportCoreDescription) { remote.Description = local.Description; }
            if (!settings.ImportCoreNotes) { remote.Notes = local.Notes; }
            if (!settings.ImportCoreVersion) { remote.Version = local.Version; }
            if (!settings.ImportCoreReleaseDate) { remote.ReleaseDate = local.ReleaseDate; }
            if (!settings.ImportCorePlaytime) { remote.Playtime = local.Playtime; }
            if (!settings.ImportCorePlayCount) { remote.PlayCount = local.PlayCount; }
            if (!settings.ImportCoreLastActivity) { remote.LastActivity = local.LastActivity; }
            if (!settings.ImportCoreCompletionStatus) { remote.CompletionStatusId = local.CompletionStatusId; }
            if (!settings.ImportCoreUserScore) { remote.UserScore = local.UserScore; }
            if (!settings.ImportCoreFavorite) { remote.Favorite = local.Favorite; }
            if (!settings.ImportCoreHidden) { remote.Hidden = local.Hidden; }
            if (!settings.ImportCoreTagIds) { remote.TagIds = local.TagIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCoreCategoryIds) { remote.CategoryIds = local.CategoryIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCoreGenreIds) { remote.GenreIds = local.GenreIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCoreFeatureIds) { remote.FeatureIds = local.FeatureIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCoreSeriesIds) { remote.SeriesIds = local.SeriesIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCoreDeveloperIds) { remote.DeveloperIds = local.DeveloperIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCorePublisherIds) { remote.PublisherIds = local.PublisherIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCoreRegionIds) { remote.RegionIds = local.RegionIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportCorePlatformIds) { remote.PlatformIds = local.PlatformIds?.ToList() ?? new List<Guid>(); }
            if (!settings.ImportMediaData)
            {
                remote.IconRef = local.IconRef;
                remote.CoverImageRef = local.CoverImageRef;
                remote.BackgroundImageRef = local.BackgroundImageRef;
                remote.IconFullPayloadPath = local.IconFullPayloadPath;
                remote.CoverFullPayloadPath = local.CoverFullPayloadPath;
                remote.BackgroundFullPayloadPath = local.BackgroundFullPayloadPath;
            }
        }

        private static void ApplyCoreExportPolicy(CoreGameRecordV1 record, SyncSettings settings)
        {
            if (record == null || settings == null)
            {
                return;
            }

            if (!settings.ExportCoreName) { record.Name = null; }
            if (!settings.ExportCoreSortingName) { record.SortingName = null; }
            if (!settings.ExportCoreDescription) { record.Description = null; }
            if (!settings.ExportCoreNotes) { record.Notes = null; }
            if (!settings.ExportCoreVersion) { record.Version = null; }
            if (!settings.ExportCoreReleaseDate) { record.ReleaseDate = null; }
            if (!settings.ExportCorePlaytime) { record.Playtime = 0; }
            if (!settings.ExportCorePlayCount) { record.PlayCount = 0; }
            if (!settings.ExportCoreLastActivity) { record.LastActivity = null; }
            if (!settings.ExportCoreCompletionStatus) { record.CompletionStatusId = Guid.Empty; }
            if (!settings.ExportCoreUserScore) { record.UserScore = null; }
            if (!settings.ExportCoreFavorite) { record.Favorite = false; }
            if (!settings.ExportCoreHidden) { record.Hidden = false; }
            if (!settings.ExportCoreTagIds) { record.TagIds = new List<Guid>(); }
            if (!settings.ExportCoreCategoryIds) { record.CategoryIds = new List<Guid>(); }
            if (!settings.ExportCoreGenreIds) { record.GenreIds = new List<Guid>(); }
            if (!settings.ExportCoreFeatureIds) { record.FeatureIds = new List<Guid>(); }
            if (!settings.ExportCoreSeriesIds) { record.SeriesIds = new List<Guid>(); }
            if (!settings.ExportCoreDeveloperIds) { record.DeveloperIds = new List<Guid>(); }
            if (!settings.ExportCorePublisherIds) { record.PublisherIds = new List<Guid>(); }
            if (!settings.ExportCoreRegionIds) { record.RegionIds = new List<Guid>(); }
            if (!settings.ExportCorePlatformIds) { record.PlatformIds = new List<Guid>(); }
        }

        private int SyncTaxonomyFromRemoteSnapshots(IEnumerable<SnapshotEnvelopeV1> remoteSnapshots)
        {
            var incomingByCollection = TaxonomyBindings.ToDictionary(
                b => b.CollectionName,
                _ => new Dictionary<Guid, string>());

            foreach (var snapshot in remoteSnapshots ?? Enumerable.Empty<SnapshotEnvelopeV1>())
            {
                var taxonomy = snapshot?.Taxonomy;
                if (taxonomy == null)
                {
                    continue;
                }

                foreach (var binding in TaxonomyBindings)
                {
                    var sourceMap = binding.SnapshotMap(taxonomy);
                    if (sourceMap == null)
                    {
                        continue;
                    }

                    var target = incomingByCollection[binding.CollectionName];
                    foreach (var kv in sourceMap)
                    {
                        if (!Guid.TryParse(kv.Key, out var id))
                        {
                            continue;
                        }

                        var name = kv.Value?.Trim();
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            continue;
                        }

                        if (!target.ContainsKey(id))
                        {
                            target[id] = name;
                        }
                    }
                }
            }

            var added = 0;
            foreach (var binding in TaxonomyBindings)
            {
                added += EnsureTaxonomyItemsExist(binding, incomingByCollection[binding.CollectionName]);
            }

            return added;
        }

        private RemoteSnapshotLoadResult LoadRemoteSnapshots(
            ISyncProvider provider,
            ManifestV1 manifest,
            string localDeviceId,
            RemoteSnapshotSyncMode mode)
        {
            var snapshotEntries = CollectRemoteSnapshotEntries(provider, manifest, localDeviceId);
            var groupedByDevice = snapshotEntries
                .GroupBy(x => x.DeviceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.SortUtc).ToList(), StringComparer.OrdinalIgnoreCase);

            var result = new RemoteSnapshotLoadResult();
            var existingCheckpoint = GetRemoteSnapshotCheckpoint(manifest, localDeviceId);
            var usesCheckpoint = mode == RemoteSnapshotSyncMode.LatestPerDeviceWithCheckpoint;
            var utcToday = DateTime.UtcNow.Date;

            foreach (var byDevice in groupedByDevice)
            {
                var remoteDeviceId = byDevice.Key;
                var ordered = byDevice.Value;
                if (ordered == null || ordered.Count == 0)
                {
                    continue;
                }

                if (mode == RemoteSnapshotSyncMode.FullSevenDayWindow)
                {
                    var selected = ordered
                        .Where(x => x.SnapshotDateUtc >= utcToday.AddDays(-6))
                        .Take(7)
                        .ToList();
                    foreach (var entry in selected.OrderBy(x => x.SortUtc))
                    {
                        var snapshot = ReadJsonOrDefault(provider, entry.Path, new SnapshotEnvelopeV1());
                        result.Snapshots.Add(snapshot);
                    }

                    var newest = ordered.First();
                    result.ProcessedTokensByRemoteDevice[remoteDeviceId] = newest.Token;
                    continue;
                }

                var latest = ordered.First();
                if (usesCheckpoint &&
                    existingCheckpoint.TryGetValue(remoteDeviceId, out var previousToken) &&
                    string.Equals(previousToken, latest.Token, StringComparison.OrdinalIgnoreCase))
                {
                    result.ProcessedTokensByRemoteDevice[remoteDeviceId] = latest.Token;
                    continue;
                }

                result.Snapshots.Add(ReadJsonOrDefault(provider, latest.Path, new SnapshotEnvelopeV1()));
                result.ProcessedTokensByRemoteDevice[remoteDeviceId] = latest.Token;
            }

            return result;
        }

        private sealed class RemoteSnapshotEntry
        {
            public string DeviceId { get; set; }
            public string Path { get; set; }
            public DateTime SortUtc { get; set; }
            public DateTime SnapshotDateUtc { get; set; }
            public string Token { get; set; }
        }

        private List<RemoteSnapshotEntry> CollectRemoteSnapshotEntries(ISyncProvider provider, ManifestV1 manifest, string localDeviceId)
        {
            var entriesByPath = new Dictionary<string, RemoteSnapshotEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var fileEntry in manifest.Files ?? new Dictionary<string, SnapshotManifestEntryV1>())
            {
                if (!TryParseSnapshotPath(fileEntry.Key, out var deviceId, out var snapshotDateText))
                {
                    continue;
                }

                if (string.Equals(deviceId, localDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var snapshotDateUtc = ParseSnapshotDateUtc(snapshotDateText, fallbackUtc: DateTime.MinValue);
                var sortUtc = fileEntry.Value?.UpdatedUtc ?? snapshotDateUtc;
                var token = BuildSnapshotToken(fileEntry.Key, fileEntry.Value);
                entriesByPath[fileEntry.Key] = new RemoteSnapshotEntry
                {
                    DeviceId = deviceId,
                    Path = fileEntry.Key,
                    SortUtc = sortUtc,
                    SnapshotDateUtc = snapshotDateUtc,
                    Token = token
                };
            }

            var snapshotDeviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var deviceEntry in manifest.Devices ?? new Dictionary<string, DeviceManifestEntryV1>())
            {
                snapshotDeviceIds.Add(deviceEntry.Key);
            }

            foreach (var dirDeviceId in GetSnapshotDeviceIdsFromFolder())
            {
                snapshotDeviceIds.Add(dirDeviceId);
            }

            foreach (var deviceId in snapshotDeviceIds)
            {
                if (string.IsNullOrWhiteSpace(deviceId) ||
                    string.Equals(deviceId, localDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                IReadOnlyList<RemoteFileInfo> files;
                try
                {
                    files = provider.ListFiles($"{SyncBase}/snapshots/{deviceId}");
                }
                catch
                {
                    continue;
                }

                foreach (var file in files ?? Array.Empty<RemoteFileInfo>())
                {
                    if (!TryParseSnapshotPath(file.RelativePath, out var parsedDeviceId, out var snapshotDateText))
                    {
                        continue;
                    }

                    if (!string.Equals(parsedDeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(parsedDeviceId, localDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var snapshotDateUtc = ParseSnapshotDateUtc(snapshotDateText, file.LastWriteUtc);
                    manifest.Files.TryGetValue(file.RelativePath, out var fileMeta);
                    var token = BuildSnapshotToken(file.RelativePath, fileMeta);
                    entriesByPath[file.RelativePath] = new RemoteSnapshotEntry
                    {
                        DeviceId = parsedDeviceId,
                        Path = file.RelativePath,
                        SortUtc = file.LastWriteUtc,
                        SnapshotDateUtc = snapshotDateUtc,
                        Token = token
                    };
                }
            }

            return entriesByPath.Values.ToList();
        }

        private static DateTime ParseSnapshotDateUtc(string snapshotDateText, DateTime fallbackUtc)
        {
            if (DateTime.TryParseExact(
                snapshotDateText ?? string.Empty,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
            {
                return parsed;
            }

            return fallbackUtc;
        }

        private IEnumerable<string> GetSnapshotDeviceIdsFromFolder()
        {
            var settings = settingsVm?.Settings;
            if (settings == null || string.IsNullOrWhiteSpace(settings.FolderPath))
            {
                return Enumerable.Empty<string>();
            }

            try
            {
                var snapshotsRoot = Path.Combine(settings.FolderPath, "urd", "v1", "snapshots");
                if (!Directory.Exists(snapshotsRoot))
                {
                    return Enumerable.Empty<string>();
                }

                return Directory.GetDirectories(snapshotsRoot)
                    .Select(Path.GetFileName)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToList();
            }
            catch
            {
                return Enumerable.Empty<string>();
            }
        }

        private Dictionary<string, CoreGameRecordV1> BuildRemoteMergedCoreState(IEnumerable<SnapshotEnvelopeV1> remoteSnapshots)
        {
            var remoteMerged = new Dictionary<string, CoreGameRecordV1>(StringComparer.OrdinalIgnoreCase);
            foreach (var snapshot in remoteSnapshots ?? Enumerable.Empty<SnapshotEnvelopeV1>())
            {
                foreach (var remoteGame in snapshot.CoreGames ?? Enumerable.Empty<CoreGameRecordV1>())
                {
                    if (string.IsNullOrWhiteSpace(remoteGame.CanonicalGameKey))
                    {
                        continue;
                    }

                    if (!remoteMerged.TryGetValue(remoteGame.CanonicalGameKey, out var merged))
                    {
                        var clone = CloneCoreGameRecord(remoteGame);
                        clone.RemoteSourceDeviceId = snapshot.DeviceId;
                        clone.RemoteSourceDeviceName = snapshot.DeviceName;
                        remoteMerged[remoteGame.CanonicalGameKey] = clone;
                    }
                    else
                    {
                        MergeDeterministicInto(merged, remoteGame);
                        if (remoteGame.UpdatedUtc > merged.UpdatedUtc)
                        {
                            MergeLatestScalarFieldsInto(merged, remoteGame);
                            merged.UpdatedUtc = remoteGame.UpdatedUtc;
                            merged.RemoteSourceDeviceId = snapshot.DeviceId;
                            merged.RemoteSourceDeviceName = snapshot.DeviceName;
                        }
                    }
                }
            }

            return remoteMerged;
        }

        private List<ConflictItemV1> MergeRemoteIntoLocalSnapshot(
            SnapshotEnvelopeV1 localSnapshot,
            Dictionary<string, CoreGameRecordV1> remoteByCanonical,
            List<ConflictItemV1> existingConflicts,
            bool conflictQueueEnabled,
            bool includeMediaConflicts)
        {
            var result = existingConflicts ?? new List<ConflictItemV1>();
            var existingConflictKeys = new HashSet<string>(
                result.Select(c => BuildConflictDedupKey(c)),
                StringComparer.OrdinalIgnoreCase);

            var remoteByNormalizedName = BuildUniqueRemoteNameMap(remoteByCanonical.Values);

            foreach (var local in localSnapshot.CoreGames)
            {
                var remote = FindMatchingRemote(local, remoteByCanonical, remoteByNormalizedName, result, existingConflictKeys, conflictQueueEnabled);
                if (remote == null)
                {
                    continue;
                }

                ApplyCoreImportPolicy(local, remote, settingsVm.Settings);
                MergeDeterministicInto(local, remote);
                MergeConflictFields(local, remote, result, existingConflictKeys, conflictQueueEnabled, includeMediaConflicts);
            }

            localSnapshot.UnresolvedConflicts = result.Where(IsPendingConflict).ToList();
            return result;
        }

        private static Dictionary<string, CoreGameRecordV1> BuildUniqueRemoteNameMap(IEnumerable<CoreGameRecordV1> records)
        {
            var grouped = records
                .Where(r => !string.IsNullOrWhiteSpace(r.Name))
                .GroupBy(r => NormalizeName(r.Name), StringComparer.OrdinalIgnoreCase);

            var unique = new Dictionary<string, CoreGameRecordV1>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in grouped)
            {
                var firstTwo = group.Take(2).ToList();
                if (firstTwo.Count == 1)
                {
                    unique[group.Key] = firstTwo[0];
                }
            }
            return unique;
        }

        private CoreGameRecordV1 FindMatchingRemote(
            CoreGameRecordV1 local,
            Dictionary<string, CoreGameRecordV1> remoteByCanonical,
            Dictionary<string, CoreGameRecordV1> remoteByNormalizedName,
            List<ConflictItemV1> conflicts,
            HashSet<string> dedup,
            bool conflictQueueEnabled)
        {
            if (!string.IsNullOrWhiteSpace(local.CanonicalGameKey) &&
                remoteByCanonical.TryGetValue(local.CanonicalGameKey, out var byCanonical))
            {
                return byCanonical;
            }

            var normalizedLocalName = NormalizeName(local.Name);
            if (string.IsNullOrWhiteSpace(normalizedLocalName))
            {
                return null;
            }

            if (remoteByNormalizedName.TryGetValue(normalizedLocalName, out var byName))
            {
                return byName;
            }

            var ambiguous = remoteByCanonical.Values
                .Where(r => string.Equals(NormalizeName(r.Name), normalizedLocalName, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .Count() > 1;

            if (ambiguous && conflictQueueEnabled)
            {
                AddConflict(conflicts, dedup, new ConflictItemV1
                {
                    Domain = "Identity",
                    CanonicalGameKey = local.CanonicalGameKey,
                    FieldName = "Name",
                    LocalValue = local.Name,
                    RemoteValue = "<ambiguous>",
                    LocalTimestampUtc = local.UpdatedUtc,
                    RemoteTimestampUtc = DateTime.UtcNow,
                    Confidence = 0.2,
                    Status = "Pending"
                });
            }

            return null;
        }

        private static void MergeDeterministicInto(CoreGameRecordV1 target, CoreGameRecordV1 source)
        {
            target.Playtime = Math.Max(target.Playtime, source.Playtime);
            target.PlayCount = Math.Max(target.PlayCount, source.PlayCount);

            if (source.LastActivity.HasValue && (!target.LastActivity.HasValue || source.LastActivity.Value > target.LastActivity.Value))
            {
                target.LastActivity = source.LastActivity;
            }

            target.TagIds = UnionStable(target.TagIds, source.TagIds);
            target.CategoryIds = UnionStable(target.CategoryIds, source.CategoryIds);
            target.GenreIds = UnionStable(target.GenreIds, source.GenreIds);
            target.FeatureIds = UnionStable(target.FeatureIds, source.FeatureIds);
            target.SeriesIds = UnionStable(target.SeriesIds, source.SeriesIds);
            target.DeveloperIds = UnionStable(target.DeveloperIds, source.DeveloperIds);
            target.PublisherIds = UnionStable(target.PublisherIds, source.PublisherIds);
            target.RegionIds = UnionStable(target.RegionIds, source.RegionIds);
            target.PlatformIds = UnionStable(target.PlatformIds, source.PlatformIds);

            if (target.CompletionStatusId == Guid.Empty && source.CompletionStatusId != Guid.Empty)
            {
                target.CompletionStatusId = source.CompletionStatusId;
            }

            if (!target.UserScore.HasValue && source.UserScore.HasValue)
            {
                target.UserScore = source.UserScore;
            }

            if (!string.IsNullOrWhiteSpace(source.IconRef))
            {
                target.IconRef = source.IconRef;
            }
            if (!string.IsNullOrWhiteSpace(source.CoverImageRef))
            {
                target.CoverImageRef = source.CoverImageRef;
            }
            if (!string.IsNullOrWhiteSpace(source.BackgroundImageRef))
            {
                target.BackgroundImageRef = source.BackgroundImageRef;
            }
            if (!string.IsNullOrWhiteSpace(source.IconFullPayloadPath))
            {
                target.IconFullPayloadPath = source.IconFullPayloadPath;
            }
            if (!string.IsNullOrWhiteSpace(source.CoverFullPayloadPath))
            {
                target.CoverFullPayloadPath = source.CoverFullPayloadPath;
            }
            if (!string.IsNullOrWhiteSpace(source.BackgroundFullPayloadPath))
            {
                target.BackgroundFullPayloadPath = source.BackgroundFullPayloadPath;
            }
        }

        private static void MergeLatestScalarFieldsInto(CoreGameRecordV1 target, CoreGameRecordV1 source)
        {
            target.Name = source.Name;
            target.SortingName = source.SortingName;
            target.Description = source.Description;
            target.Notes = source.Notes;
            target.Version = source.Version;
            target.IconRef = source.IconRef;
            target.CoverImageRef = source.CoverImageRef;
            target.BackgroundImageRef = source.BackgroundImageRef;
            target.IconFullPayloadPath = source.IconFullPayloadPath;
            target.CoverFullPayloadPath = source.CoverFullPayloadPath;
            target.BackgroundFullPayloadPath = source.BackgroundFullPayloadPath;
            target.CompletionStatusId = source.CompletionStatusId;
            target.UserScore = source.UserScore;
        }

        private static void MergeConflictFields(
            CoreGameRecordV1 local,
            CoreGameRecordV1 remote,
            List<ConflictItemV1> conflicts,
            HashSet<string> dedup,
            bool conflictQueueEnabled,
            bool includeMediaConflicts)
        {
            if (!conflictQueueEnabled)
            {
                return;
            }

            MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "Name", local.Name, remote.Name, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "SortingName", local.SortingName, remote.SortingName, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "Description", local.Description, remote.Description, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "Notes", local.Notes, remote.Notes, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "Version", local.Version, remote.Version, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            if (includeMediaConflicts)
            {
                MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "IconRef", local.IconRef, remote.IconRef, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
                MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "CoverImageRef", local.CoverImageRef, remote.CoverImageRef, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
                MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "BackgroundImageRef", local.BackgroundImageRef, remote.BackgroundImageRef, local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            }

            if (local.CompletionStatusId != Guid.Empty && remote.CompletionStatusId != Guid.Empty && local.CompletionStatusId != remote.CompletionStatusId)
            {
                MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "CompletionStatusId", local.CompletionStatusId.ToString(), remote.CompletionStatusId.ToString(), local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            }

            if (local.UserScore.HasValue && remote.UserScore.HasValue && local.UserScore.Value != remote.UserScore.Value)
            {
                MaybeAddScalarConflict("CoreGame", local.CanonicalGameKey, "UserScore", local.UserScore.Value.ToString(CultureInfo.InvariantCulture), remote.UserScore.Value.ToString(CultureInfo.InvariantCulture), local.UpdatedUtc, remote.UpdatedUtc, remote.RemoteSourceDeviceId, remote.RemoteSourceDeviceName, conflicts, dedup);
            }
        }

        private static void MaybeAddScalarConflict(
            string domain,
            string canonicalGameKey,
            string fieldName,
            string localValue,
            string remoteValue,
            DateTime localTs,
            DateTime remoteTs,
            string remoteDeviceId,
            string remoteDeviceName,
            List<ConflictItemV1> conflicts,
            HashSet<string> dedup)
        {
            if (string.Equals(localValue ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
            {
                return;
            }

            AddConflict(conflicts, dedup, new ConflictItemV1
            {
                Domain = domain,
                CanonicalGameKey = canonicalGameKey,
                FieldName = fieldName,
                LocalValue = localValue,
                RemoteValue = remoteValue,
                LocalTimestampUtc = localTs,
                RemoteTimestampUtc = remoteTs,
                RemoteDeviceId = remoteDeviceId,
                RemoteDeviceName = remoteDeviceName,
                Confidence = 0.6,
                Status = "Pending"
            });
        }

        private int ApplyMergedSnapshotToDatabase(
            SnapshotEnvelopeV1 localSnapshot,
            ISyncProvider provider,
            ManifestV1 manifest,
            string localDeviceId,
            bool allowMediaImport,
            bool forceMediaImport = false)
        {
            var byId = localSnapshot.CoreGames.ToDictionary(g => g.PlayniteId, g => g);
            var toUpdate = new List<Game>();
            var mediaMode = settingsVm.Settings.MediaSyncMode;
            var importedMediaPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var game in api.Database.Games)
            {
                if (!byId.TryGetValue(game.Id, out var merged))
                {
                    continue;
                }

                var changed = false;
                if (game.Playtime != merged.Playtime) { game.Playtime = merged.Playtime; changed = true; }
                if (game.PlayCount != merged.PlayCount) { game.PlayCount = merged.PlayCount; changed = true; }
                if (game.LastActivity != merged.LastActivity) { game.LastActivity = merged.LastActivity; changed = true; }
                if (game.CompletionStatusId != merged.CompletionStatusId) { game.CompletionStatusId = merged.CompletionStatusId; changed = true; }
                if (game.UserScore != merged.UserScore) { game.UserScore = merged.UserScore; changed = true; }

                changed |= AssignListIfDifferent(game.TagIds, merged.TagIds, v => game.TagIds = v);
                changed |= AssignListIfDifferent(game.CategoryIds, merged.CategoryIds, v => game.CategoryIds = v);
                changed |= AssignListIfDifferent(game.GenreIds, merged.GenreIds, v => game.GenreIds = v);
                changed |= AssignListIfDifferent(game.FeatureIds, merged.FeatureIds, v => game.FeatureIds = v);
                changed |= AssignListIfDifferent(game.SeriesIds, merged.SeriesIds, v => game.SeriesIds = v);
                changed |= AssignListIfDifferent(game.DeveloperIds, merged.DeveloperIds, v => game.DeveloperIds = v);
                changed |= AssignListIfDifferent(game.PublisherIds, merged.PublisherIds, v => game.PublisherIds = v);
                changed |= AssignListIfDifferent(game.RegionIds, merged.RegionIds, v => game.RegionIds = v);
                changed |= AssignListIfDifferent(game.PlatformIds, merged.PlatformIds, v => game.PlatformIds = v);

                if (allowMediaImport && mediaMode == MediaSyncMode.References)
                {
                    changed |= AssignStringIfDifferent(game.Icon, merged.IconRef, v => game.Icon = v);
                    changed |= AssignStringIfDifferent(game.CoverImage, merged.CoverImageRef, v => game.CoverImage = v);
                    changed |= AssignStringIfDifferent(game.BackgroundImage, merged.BackgroundImageRef, v => game.BackgroundImage = v);
                }
                else if (allowMediaImport && mediaMode == MediaSyncMode.Full && provider != null)
                {
                    changed |= TryAssignImportedMedia(game.Id, "icon", game.Icon, merged.IconFullPayloadPath, provider, importedMediaPathCache, manifest, localDeviceId, v => game.Icon = v, forceMediaImport);
                    changed |= TryAssignImportedMedia(game.Id, "cover", game.CoverImage, merged.CoverFullPayloadPath, provider, importedMediaPathCache, manifest, localDeviceId, v => game.CoverImage = v, forceMediaImport);
                    changed |= TryAssignImportedMedia(game.Id, "background", game.BackgroundImage, merged.BackgroundFullPayloadPath, provider, importedMediaPathCache, manifest, localDeviceId, v => game.BackgroundImage = v, forceMediaImport);
                }

                if (changed)
                {
                    toUpdate.Add(game);
                }
            }

            if (toUpdate.Count == 0)
            {
                return 0;
            }

            IsApplyingLocalChanges = true;
            try
            {
                foreach (var game in toUpdate)
                {
                    api.Database.Games.Update(game);
                }
            }
            finally
            {
                IsApplyingLocalChanges = false;
            }

            return toUpdate.Count;
        }

        private int ApplyRemoteGameActivity(
            IEnumerable<SnapshotEnvelopeV1> remoteSnapshots,
            SnapshotEnvelopeV1 localSnapshot,
            List<ConflictItemV1> conflicts,
            bool conflictQueueEnabled)
        {
            var writeMode = settingsVm.Settings.GameActivityWriteMode;
            var allowUnsafeFallback =
                writeMode == GameActivityWriteMode.UseDirectFileEdit ||
                settingsVm.Settings.EnableUnsafeGameActivityFileFallback;
            var bridgeDetected = false;
            if (TryApplyRemoteGameActivityViaBridge(remoteSnapshots, localSnapshot, conflicts, conflictQueueEnabled, out var bridgedApplied, out bridgeDetected, out var bridgeFailure))
            {
                return bridgedApplied;
            }

            if (!allowUnsafeFallback)
            {
                var reason = bridgeDetected
                    ? (string.IsNullOrWhiteSpace(bridgeFailure) ? "Bridge invocation failed." : bridgeFailure)
                    : "GameActivity bridge not found (fork expected).";

                if (conflictQueueEnabled)
                {
                    AddGameActivityBridgeConflict(conflicts, reason);
                }

                NotifyGameActivityBridgeModeIssue(reason);
                return 0;
            }

            var targetRoot = ResolveGameActivityDataRoot();
            if (string.IsNullOrWhiteSpace(targetRoot))
            {
                return 0;
            }

            var localByCanonical = localSnapshot.CoreGames
                .Where(g => !string.IsNullOrWhiteSpace(g.CanonicalGameKey))
                .GroupBy(g => g.CanonicalGameKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var configPath = Path.Combine(targetRoot, "Configurations.json");
            var configs = ReadOrInitConfigurations(configPath);
            var configIndexByName = BuildConfigIndexByName(configs);

            var applied = 0;
            var dedup = new HashSet<string>(conflicts.Select(BuildConflictDedupKey), StringComparer.OrdinalIgnoreCase);

            foreach (var snapshot in remoteSnapshots ?? Enumerable.Empty<SnapshotEnvelopeV1>())
            {
                foreach (var remoteRecord in snapshot.GameActivities ?? Enumerable.Empty<GameActivityRecordV1>())
                {
                    if (!localByCanonical.TryGetValue(remoteRecord.CanonicalGameKey ?? string.Empty, out var localGame))
                    {
                        if (conflictQueueEnabled)
                        {
                            AddConflict(conflicts, dedup, new ConflictItemV1
                            {
                                Domain = "GameActivity",
                                CanonicalGameKey = remoteRecord.CanonicalGameKey,
                                FieldName = "Mapping",
                                LocalValue = "<not-found>",
                                RemoteValue = remoteRecord.CanonicalGameKey,
                                LocalTimestampUtc = DateTime.UtcNow,
                                RemoteTimestampUtc = remoteRecord.UpdatedUtc,
                                Confidence = 0.3,
                                Status = "Pending"
                            });
                        }
                        continue;
                    }

                    var configName = !string.IsNullOrWhiteSpace(remoteRecord.ConfigurationName) &&
                                     !string.Equals(remoteRecord.ConfigurationName.Trim(), "Default", StringComparison.OrdinalIgnoreCase)
                        ? remoteRecord.ConfigurationName.Trim()
                        : (!string.IsNullOrWhiteSpace(snapshot.DeviceName) ? snapshot.DeviceName.Trim() : "Default");
                    if (!configIndexByName.TryGetValue(configName, out var configIndex))
                    {
                        var newConfig = configs.Count > 0
                            ? (JObject)configs[0].DeepClone()
                            : new JObject();
                        newConfig["Name"] = configName;
                        configs.Add(newConfig);
                        configIndex = configs.Count - 1;
                        configIndexByName[configName] = configIndex;
                    }

                    var gameFilePath = Path.Combine(targetRoot, "GameActivity", localGame.PlayniteId + ".json");
                    var writeResult = MergeRemoteSessionIntoGameActivityFile(gameFilePath, remoteRecord, localGame, configIndex);
                    if (writeResult == MergeWriteResult.Applied || writeResult == MergeWriteResult.Updated)
                    {
                        ResolveGameActivityConflict(conflicts, remoteRecord.CanonicalGameKey, remoteRecord.DateSession);
                        applied++;
                    }
                    else if (writeResult == MergeWriteResult.Locked && conflictQueueEnabled)
                    {
                        AddConflict(conflicts, dedup, new ConflictItemV1
                        {
                            Domain = "GameActivity",
                            CanonicalGameKey = remoteRecord.CanonicalGameKey,
                            FieldName = "WriteLock",
                            LocalValue = gameFilePath,
                            RemoteValue = remoteRecord.DateSession.ToString("o"),
                            LocalTimestampUtc = DateTime.UtcNow,
                            RemoteTimestampUtc = remoteRecord.UpdatedUtc,
                            Confidence = 0.9,
                            Status = "Pending"
                        });
                    }
                    else if (writeResult == MergeWriteResult.VerificationFailed && conflictQueueEnabled)
                    {
                        AddConflict(conflicts, dedup, new ConflictItemV1
                        {
                            Domain = "GameActivity",
                            CanonicalGameKey = remoteRecord.CanonicalGameKey,
                            FieldName = "WriteVerification",
                            LocalValue = gameFilePath,
                            RemoteValue = remoteRecord.DateSession.ToString("o"),
                            LocalTimestampUtc = DateTime.UtcNow,
                            RemoteTimestampUtc = remoteRecord.UpdatedUtc,
                            Confidence = 1.0,
                            Status = "Pending"
                        });
                    }
                }
            }

            WriteJsonFileAtomic(configPath, new JArray(configs));
            return applied;
        }

        private bool TryApplyRemoteGameActivityViaBridge(
            IEnumerable<SnapshotEnvelopeV1> remoteSnapshots,
            SnapshotEnvelopeV1 localSnapshot,
            List<ConflictItemV1> conflicts,
            bool conflictQueueEnabled,
            out int appliedCount,
            out bool bridgeDetected,
            out string failureMessage)
        {
            appliedCount = 0;
            bridgeDetected = false;
            failureMessage = null;
            try
            {
                var gameActivityAssembly = AppDomain.CurrentDomain
                    .GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "GameActivity", StringComparison.OrdinalIgnoreCase));
                if (gameActivityAssembly == null)
                {
                    return false;
                }

                var bridgeType = gameActivityAssembly.GetType("GameActivity.Services.ExternalSyncBridge");
                var importMethod = bridgeType?.GetMethod("ImportSessionsJson", BindingFlags.Public | BindingFlags.Static);
                if (importMethod == null)
                {
                    return false;
                }
                bridgeDetected = true;

                var localByCanonical = localSnapshot.CoreGames
                    .Where(g => !string.IsNullOrWhiteSpace(g.CanonicalGameKey))
                    .GroupBy(g => g.CanonicalGameKey, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var dtoSessions = new List<object>();
                var dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var snapshot in remoteSnapshots ?? Enumerable.Empty<SnapshotEnvelopeV1>())
                {
                    foreach (var remote in snapshot.GameActivities ?? Enumerable.Empty<GameActivityRecordV1>())
                    {
                        if (!localByCanonical.TryGetValue(remote.CanonicalGameKey ?? string.Empty, out var localGame))
                        {
                            continue;
                        }

                        var configName = !string.IsNullOrWhiteSpace(remote.ConfigurationName) &&
                                         !string.Equals(remote.ConfigurationName.Trim(), "Default", StringComparison.OrdinalIgnoreCase)
                            ? remote.ConfigurationName.Trim()
                            : (!string.IsNullOrWhiteSpace(snapshot.DeviceName) ? snapshot.DeviceName.Trim() : "Default");

                        var actionName = string.IsNullOrWhiteSpace(remote.GameActionName) ? "Default action" : remote.GameActionName;
                        var sourceId = (localGame.SourceId ?? Guid.Empty).ToString();
                        var key = string.Join("|", localGame.PlayniteId, remote.DateSession.ToString("o"), remote.ElapsedSeconds, configName, actionName, sourceId);
                        if (!dedup.Add(key))
                        {
                            continue;
                        }

                        dtoSessions.Add(new
                        {
                            GameId = localGame.PlayniteId.ToString(),
                            SourceId = sourceId,
                            PlatformIds = (localGame.PlatformIds ?? new List<Guid>()).Select(x => x.ToString()).ToList(),
                            IdConfiguration = -1,
                            ConfigurationName = configName,
                            GameActionName = actionName,
                            DateSessionUtc = remote.DateSession.ToUniversalTime(),
                            ElapsedSeconds = (ulong)Math.Max(remote.ElapsedSeconds, 0)
                        });
                    }
                }

                if (dtoSessions.Count == 0)
                {
                    return true;
                }

                var payload = JsonConvert.SerializeObject(dtoSessions, Formatting.None);
                var resultRaw = importMethod.Invoke(null, new object[] { payload })?.ToString();
                var result = string.IsNullOrWhiteSpace(resultRaw)
                    ? new BridgeImportResult()
                    : JsonConvert.DeserializeObject<BridgeImportResult>(resultRaw) ?? new BridgeImportResult();

                appliedCount = Math.Max(0, result.Applied + result.Updated);
                if (result.Errors > 0 && conflictQueueEnabled)
                {
                    AddConflict(conflicts, new HashSet<string>(conflicts.Select(BuildConflictDedupKey), StringComparer.OrdinalIgnoreCase), new ConflictItemV1
                    {
                        Domain = "GameActivity",
                        CanonicalGameKey = "bridge",
                        FieldName = "BridgeError",
                        LocalValue = "ExternalSyncBridge",
                        RemoteValue = result.Error ?? "unknown",
                        LocalTimestampUtc = DateTime.UtcNow,
                        RemoteTimestampUtc = DateTime.UtcNow,
                        Confidence = 1.0,
                        Status = "Pending"
                    });
                }

                return true;
            }
            catch (Exception ex)
            {
                failureMessage = ex.Message;
                return false;
            }
        }

        private static void AddGameActivityBridgeConflict(List<ConflictItemV1> conflicts, string reason)
        {
            var dedup = new HashSet<string>(conflicts.Select(BuildConflictDedupKey), StringComparer.OrdinalIgnoreCase);
            AddConflict(conflicts, dedup, new ConflictItemV1
            {
                Domain = "GameActivity",
                CanonicalGameKey = "bridge",
                FieldName = "BridgeUnavailable",
                LocalValue = "Fork bridge required",
                RemoteValue = reason ?? "Bridge unavailable",
                LocalTimestampUtc = DateTime.UtcNow,
                RemoteTimestampUtc = DateTime.UtcNow,
                Confidence = 1.0,
                Status = "Pending"
            });
        }

        private void NotifyGameActivityBridgeModeIssue(string reason)
        {
            var details = string.IsNullOrWhiteSpace(reason) ? "Bridge unavailable." : reason;
            api.Notifications.Add(
                "urdabrumSyncGameActivityBridgeMissing",
                "urdabrumSync: GameActivity API bridge mode failed (" + details + "). " +
                "Use forked GameActivity with ExternalSyncBridge, or change Settings > GameActivity Write Mode to " +
                "'UseDirectFileEdit'.",
                NotificationType.Error);
        }

        private string ResolveGameActivityDataRoot()
        {
            try
            {
                var root = api.Paths.ExtensionsDataPath;
                if (!Directory.Exists(root))
                {
                    return null;
                }

                var preferred = Path.Combine(root, GameActivityPluginId);
                if (Directory.Exists(Path.Combine(preferred, "GameActivity")) && File.Exists(Path.Combine(preferred, "Configurations.json")))
                {
                    return preferred;
                }

                foreach (var dir in Directory.GetDirectories(root))
                {
                    var gameActivityDir = Path.Combine(dir, "GameActivity");
                    var configs = Path.Combine(dir, "Configurations.json");
                    if (Directory.Exists(gameActivityDir) && File.Exists(configs))
                    {
                        return dir;
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        private static List<JObject> ReadOrInitConfigurations(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return new List<JObject> { new JObject { ["Name"] = "Default" } };
                }

                var token = JToken.Parse(ReadTextFileWithRetry(path));
                if (token is JArray arr)
                {
                    return arr.OfType<JObject>().ToList();
                }
            }
            catch
            {
            }

            return new List<JObject> { new JObject { ["Name"] = "Default" } };
        }

        private static Dictionary<string, int> BuildConfigIndexByName(List<JObject> configs)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < configs.Count; i++)
            {
                var name = configs[i]?["Name"]?.ToString();
                if (!string.IsNullOrWhiteSpace(name) && !map.ContainsKey(name))
                {
                    map[name] = i;
                }
            }

            if (!map.ContainsKey("Default"))
            {
                map["Default"] = 0;
            }

            return map;
        }

        private MergeWriteResult MergeRemoteSessionIntoGameActivityFile(string path, GameActivityRecordV1 remote, CoreGameRecordV1 localGame, int configIndex)
        {
            JObject root;
            try
            {
                if (File.Exists(path))
                {
                    root = JObject.Parse(ReadTextFileWithRetry(path));
                }
                else
                {
                    root = BuildDefaultGameActivityFile(localGame);
                }
            }
            catch
            {
                return MergeWriteResult.Locked;
            }

            var items = root["Items"] as JArray ?? new JArray();
            root["Items"] = items;

            var sourceId = remote.SourceId;
            if (!Guid.TryParse(sourceId, out var parsedSourceId))
            {
                parsedSourceId = localGame.SourceId ?? Guid.Empty;
            }

            var sessionKey = BuildSessionKey(remote.DateSession, parsedSourceId, remote.GameActionName, configIndex.ToString(CultureInfo.InvariantCulture));
            JObject existing = null;
            foreach (var token in items.OfType<JObject>())
            {
                var existingSource = token["SourceID"]?.ToObject<Guid?>() ?? Guid.Empty;
                var existingDate = token["DateSession"]?.ToObject<DateTime?>() ?? DateTime.MinValue;
                var existingAction = token["GameActionName"]?.ToString();
                var existingConfig = token["IdConfiguration"]?.ToObject<int?>() ?? -1;
                var existingKey = BuildSessionKey(existingDate, existingSource, existingAction, existingConfig.ToString(CultureInfo.InvariantCulture));
                if (string.Equals(existingKey, sessionKey, StringComparison.Ordinal))
                {
                    existing = token;
                    break;
                }
            }

            var merged = MergeWriteResult.None;
            if (existing == null)
            {
                var existingActionName = items.OfType<JObject>().Select(x => x["GameActionName"]?.ToString()).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                var actionToWrite = !string.IsNullOrWhiteSpace(existingActionName)
                    ? existingActionName
                    : (!string.IsNullOrWhiteSpace(remote.GameActionName) ? remote.GameActionName : "Default action");

                items.Add(new JObject
                {
                    ["SourceID"] = parsedSourceId,
                    ["PlatformIDs"] = new JArray(),
                    ["IdConfiguration"] = configIndex,
                    ["DateSession"] = remote.DateSession,
                    ["ElapsedSeconds"] = remote.ElapsedSeconds,
                    ["GameActionName"] = actionToWrite
                });
                merged = MergeWriteResult.Applied;
            }
            else
            {
                var existingSeconds = existing["ElapsedSeconds"]?.ToObject<int?>() ?? 0;
                if (remote.ElapsedSeconds > existingSeconds)
                {
                    existing["ElapsedSeconds"] = remote.ElapsedSeconds;
                    merged = MergeWriteResult.Updated;
                }
            }

            var details = root["ItemsDetails"] as JObject ?? new JObject();
            root["ItemsDetails"] = details;
            var detailsItems = details["Items"] as JObject ?? new JObject();
            details["Items"] = detailsItems;
            var dateKey = remote.DateSession.ToString("o");
            if (detailsItems[dateKey] == null)
            {
                detailsItems[dateKey] = new JArray();
            }

            root["SessionPlaytime"] = items.Sum(x => (long)(x["ElapsedSeconds"]?.ToObject<long?>() ?? 0));
            root["DateLastRefresh"] = DateTime.UtcNow;
            if (root["GameExist"] == null) root["GameExist"] = true;
            if (root["Id"] == null) root["Id"] = localGame.PlayniteId;
            if (root["Name"] == null) root["Name"] = localGame.Name;
            if (root["GoToGame"] == null) root["GoToGame"] = new JObject();

            try
            {
                WriteJsonFileAtomic(path, root);
            }
            catch
            {
                return MergeWriteResult.Locked;
            }

            if (!VerifySessionExists(path, remote.DateSession, configIndex, remote.ElapsedSeconds))
            {
                return MergeWriteResult.VerificationFailed;
            }

            return merged;
        }

        private static bool VerifySessionExists(string path, DateTime dateSession, int configIndex, int elapsedSeconds)
        {
            try
            {
                var root = JObject.Parse(ReadTextFileWithRetry(path));
                var items = root["Items"] as JArray;
                if (items == null)
                {
                    return false;
                }

                foreach (var item in items.OfType<JObject>())
                {
                    var cfg = item["IdConfiguration"]?.ToObject<int?>() ?? -1;
                    var secs = item["ElapsedSeconds"]?.ToObject<int?>() ?? 0;
                    var dt = item["DateSession"]?.ToObject<DateTime?>() ?? DateTime.MinValue;
                    if (cfg == configIndex &&
                        secs >= elapsedSeconds &&
                        Math.Abs((dt - dateSession).TotalSeconds) < 2)
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static void ResolveGameActivityConflict(List<ConflictItemV1> conflicts, string canonicalGameKey, DateTime sessionDate)
        {
            if (conflicts == null || conflicts.Count == 0)
            {
                return;
            }

            var sessionToken = sessionDate.ToString("o");
            for (var i = conflicts.Count - 1; i >= 0; i--)
            {
                var c = conflicts[i];
                if (!string.Equals(c.Domain, "GameActivity", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!string.Equals(c.CanonicalGameKey ?? string.Empty, canonicalGameKey ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!string.Equals(c.RemoteValue ?? string.Empty, sessionToken, StringComparison.Ordinal))
                {
                    continue;
                }

                c.Status = "Resolved";
            }
        }

        private static JObject BuildDefaultGameActivityFile(CoreGameRecordV1 localGame)
        {
            return new JObject
            {
                ["Items"] = new JArray(),
                ["ItemsDetails"] = new JObject { ["Items"] = new JObject() },
                ["SessionPlaytime"] = 0,
                ["DateLastRefresh"] = DateTime.UtcNow,
                ["GameExist"] = true,
                ["GoToGame"] = new JObject(),
                ["Id"] = localGame.PlayniteId,
                ["Name"] = localGame.Name
            };
        }

        private static string BuildSessionKey(DateTime? dateSession, Guid sourceId, string actionName, string configToken)
        {
            return $"{dateSession?.ToString("o")}|{sourceId}|{actionName ?? string.Empty}|{configToken ?? string.Empty}";
        }

        private static string ReadTextFileWithRetry(string path, int retries = 6, int delayMs = 200)
        {
            Exception lastError = null;
            for (var i = 0; i < retries; i++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var sr = new StreamReader(fs, new UTF8Encoding(false)))
                    {
                        return sr.ReadToEnd();
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    lastError = ex;
                    Thread.Sleep(delayMs);
                }
            }

            throw new IOException("Failed to read file with retry: " + path, lastError);
        }

        private static void WriteJsonFileAtomic(string path, JToken token)
        {
            var content = token.ToString(Formatting.None);
            var tempPath = path + ".tmp";
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var encoding = new UTF8Encoding(false);
            Exception lastError = null;
            for (var i = 0; i < 6; i++)
            {
                try
                {
                    using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var sw = new StreamWriter(fs, encoding))
                    {
                        sw.Write(content);
                    }

                    if (File.Exists(path))
                    {
                        File.Replace(tempPath, path, null, true);
                    }
                    else
                    {
                        File.Move(tempPath, path);
                    }
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    lastError = ex;
                    Thread.Sleep(250);
                }
            }

            throw new IOException("Failed to write file with retry: " + path, lastError);
        }

        private void PruneSnapshots(ISyncProvider provider, string deviceId, ManifestV1 manifest)
        {
            var cutoff = DateTime.UtcNow.Date.AddDays(-7);
            var path = $"{SyncBase}/snapshots/{deviceId}";
            var files = provider.ListFiles(path);

            foreach (var file in files)
            {
                var fileName = file.RelativePath.Split('/').Last();
                if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var datePart = fileName.Substring(0, fileName.Length - 5);
                if (!DateTime.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                {
                    continue;
                }

                if (date < cutoff)
                {
                    provider.Delete(file.RelativePath);
                    manifest.Files.Remove(file.RelativePath);
                }
            }
        }

        private static bool TryParseSnapshotPath(string relativePath, out string deviceId, out string date)
        {
            deviceId = null;
            date = null;
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }

            var match = Regex.Match(relativePath, @"^urd/v1/snapshots/([^/]+)/(\d{4}-\d{2}-\d{2})\.json$", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return false;
            }

            deviceId = match.Groups[1].Value;
            date = match.Groups[2].Value;
            return true;
        }

        private static string BuildDailySnapshotPath(string deviceId, DateTime utcNow)
        {
            return $"{SyncBase}/snapshots/{deviceId}/{utcNow:yyyy-MM-dd}.json";
        }

        private static string BuildCanonicalKey(Guid? sourceId, object gameId, string name)
        {
            var source = sourceId?.ToString();
            var game = gameId?.ToString();
            if (!string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(game))
            {
                return $"{source}:{game}";
            }

            return "name:" + NormalizeName(name);
        }

        private static string NormalizeName(string value)
        {
            var lower = (value ?? string.Empty).Trim().ToLowerInvariant();
            var chars = lower.Where(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)).ToArray();
            return Regex.Replace(new string(chars), "\\s+", " ").Trim();
        }

        private static List<Guid> UnionStable(List<Guid> local, List<Guid> remote)
        {
            var output = new List<Guid>();
            var seen = new HashSet<Guid>();

            foreach (var id in local ?? new List<Guid>())
            {
                if (seen.Add(id))
                {
                    output.Add(id);
                }
            }

            foreach (var id in remote ?? new List<Guid>())
            {
                if (seen.Add(id))
                {
                    output.Add(id);
                }
            }

            return output;
        }

        private static CoreGameRecordV1 CloneCoreGameRecord(CoreGameRecordV1 source)
        {
            return new CoreGameRecordV1
            {
                CanonicalGameKey = source.CanonicalGameKey,
                PlayniteId = source.PlayniteId,
                SourceId = source.SourceId,
                GameId = source.GameId,
                Name = source.Name,
                SortingName = source.SortingName,
                Description = source.Description,
                Notes = source.Notes,
                Version = source.Version,
                ReleaseDate = source.ReleaseDate,
                IconRef = source.IconRef,
                CoverImageRef = source.CoverImageRef,
                BackgroundImageRef = source.BackgroundImageRef,
                IconFullPayloadPath = source.IconFullPayloadPath,
                CoverFullPayloadPath = source.CoverFullPayloadPath,
                BackgroundFullPayloadPath = source.BackgroundFullPayloadPath,
                Playtime = source.Playtime,
                PlayCount = source.PlayCount,
                LastActivity = source.LastActivity,
                CompletionStatusId = source.CompletionStatusId,
                UserScore = source.UserScore,
                Favorite = source.Favorite,
                Hidden = source.Hidden,
                TagIds = source.TagIds?.ToList() ?? new List<Guid>(),
                CategoryIds = source.CategoryIds?.ToList() ?? new List<Guid>(),
                GenreIds = source.GenreIds?.ToList() ?? new List<Guid>(),
                FeatureIds = source.FeatureIds?.ToList() ?? new List<Guid>(),
                SeriesIds = source.SeriesIds?.ToList() ?? new List<Guid>(),
                DeveloperIds = source.DeveloperIds?.ToList() ?? new List<Guid>(),
                PublisherIds = source.PublisherIds?.ToList() ?? new List<Guid>(),
                RegionIds = source.RegionIds?.ToList() ?? new List<Guid>(),
                PlatformIds = source.PlatformIds?.ToList() ?? new List<Guid>(),
                UpdatedUtc = source.UpdatedUtc,
                RemoteSourceDeviceId = source.RemoteSourceDeviceId,
                RemoteSourceDeviceName = source.RemoteSourceDeviceName
            };
        }

        private static bool AssignListIfDifferent(List<Guid> current, List<Guid> next, Action<List<Guid>> assign)
        {
            var normalizedTarget = current ?? new List<Guid>();
            var normalizedValue = next ?? new List<Guid>();

            if (normalizedTarget.SequenceEqual(normalizedValue))
            {
                return false;
            }

            assign(normalizedValue.ToList());
            return true;
        }

        private static bool AssignStringIfDifferent(string current, string next, Action<string> assign)
        {
            if (string.Equals(current ?? string.Empty, next ?? string.Empty, StringComparison.Ordinal))
            {
                return false;
            }

            assign(next);
            return true;
        }

        private bool TryAssignImportedMedia(
            Guid gameId,
            string mediaKind,
            string currentValue,
            string payloadRelativePath,
            ISyncProvider provider,
            Dictionary<string, string> cache,
            ManifestV1 manifest,
            string localDeviceId,
            Action<string> assign,
            bool forceReimport)
        {
            if (string.IsNullOrWhiteSpace(payloadRelativePath))
            {
                return false;
            }

            if (!cache.TryGetValue(payloadRelativePath, out var importedPath))
            {
                importedPath = TryImportMediaPayloadToLocalDatabase(gameId, provider, payloadRelativePath);
                if (string.IsNullOrWhiteSpace(importedPath))
                {
                    return false;
                }

                cache[payloadRelativePath] = importedPath;
                TryLinkImportedMediaToExportCache(manifest, localDeviceId, gameId, mediaKind, importedPath, payloadRelativePath);
            }

            if (forceReimport)
            {
                assign(importedPath);
                return true;
            }

            return AssignStringIfDifferent(currentValue, importedPath, assign);
        }

        private void TryLinkImportedMediaToExportCache(
            ManifestV1 manifest,
            string localDeviceId,
            Guid gameId,
            string mediaKind,
            string importedMediaReference,
            string payloadRelativePath)
        {
            if (manifest == null ||
                string.IsNullOrWhiteSpace(localDeviceId) ||
                string.IsNullOrWhiteSpace(importedMediaReference) ||
                string.IsNullOrWhiteSpace(payloadRelativePath))
            {
                return;
            }

            try
            {
                var fullPath = api.Database.GetFullFilePath(importedMediaReference);
                if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                {
                    return;
                }

                var fileInfo = new FileInfo(fullPath);
                var cacheKey = BuildMediaCacheKey(gameId, mediaKind);
                var cacheByKey = GetOrCreateMediaCacheByDevice(manifest, localDeviceId);
                cacheByKey[cacheKey] = new MediaExportCacheEntryV1
                {
                    SourceRef = importedMediaReference,
                    SourceSignature = BuildMediaSourceSignature(fileInfo),
                    Sha256 = cacheByKey.TryGetValue(cacheKey, out var existing) ? existing?.Sha256 : null,
                    PayloadPath = payloadRelativePath
                };
            }
            catch
            {
                // Best effort cache link for avoiding media duplication on export.
            }
        }

        private ManifestV1 MergeWithLatestManifestOnDisk(ISyncProvider provider, ManifestV1 inMemory, string localDeviceId)
        {
            var merged = inMemory ?? new ManifestV1();
            ManifestV1 disk = null;
            try
            {
                disk = ReadJsonOrDefault(provider, GetDeviceManifestPath(localDeviceId), new ManifestV1());
            }
            catch
            {
                disk = null;
            }

            if (disk == null)
            {
                return merged;
            }

            foreach (var kv in disk.Devices ?? new Dictionary<string, DeviceManifestEntryV1>())
            {
                if (!merged.Devices.ContainsKey(kv.Key))
                {
                    merged.Devices[kv.Key] = kv.Value;
                }
            }

            foreach (var kv in disk.Files ?? new Dictionary<string, SnapshotManifestEntryV1>())
            {
                if (!merged.Files.ContainsKey(kv.Key))
                {
                    merged.Files[kv.Key] = kv.Value;
                }
            }

            foreach (var kv in disk.LastSuccessfulSyncUtcByDevice ?? new Dictionary<string, DateTime>())
            {
                if (!merged.LastSuccessfulSyncUtcByDevice.ContainsKey(kv.Key))
                {
                    merged.LastSuccessfulSyncUtcByDevice[kv.Key] = kv.Value;
                }
            }

            foreach (var kv in disk.LastCheckedRemoteSnapshotByDevice ?? new Dictionary<string, Dictionary<string, string>>())
            {
                if (!merged.LastCheckedRemoteSnapshotByDevice.ContainsKey(kv.Key))
                {
                    merged.LastCheckedRemoteSnapshotByDevice[kv.Key] = kv.Value;
                }
            }

            foreach (var kv in disk.LastMediaHashByDevice ?? new Dictionary<string, Dictionary<string, MediaExportCacheEntryV1>>())
            {
                if (!merged.LastMediaHashByDevice.ContainsKey(kv.Key))
                {
                    merged.LastMediaHashByDevice[kv.Key] = kv.Value;
                }
            }

            // Ensure all snapshot folders are represented as devices even if manifest was partially reset.
            foreach (var deviceId in GetSnapshotDeviceIdsFromFolder())
            {
                if (string.IsNullOrWhiteSpace(deviceId) || merged.Devices.ContainsKey(deviceId))
                {
                    continue;
                }

                merged.Devices[deviceId] = new DeviceManifestEntryV1
                {
                    DeviceName = deviceId,
                    LastSeenUtc = DateTime.MinValue
                };
            }

            return merged;
        }

        private ManifestV1 ReadCombinedManifest(ISyncProvider provider, string localDeviceId)
        {
            var combined = new ManifestV1();
            MergeManifestInto(combined, ReadJsonOrDefault(provider, ManifestPath, new ManifestV1())); // legacy shared
            MergeManifestInto(combined, ReadJsonOrDefault(provider, GetDeviceManifestPath(localDeviceId), new ManifestV1())); // local first

            try
            {
                var files = provider.ListFiles(ManifestsBasePath) ?? Array.Empty<RemoteFileInfo>();
                foreach (var file in files)
                {
                    if (file == null ||
                        string.IsNullOrWhiteSpace(file.RelativePath) ||
                        !file.RelativePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var fromDevice = ReadJsonOrDefault(provider, file.RelativePath, new ManifestV1());
                    MergeManifestInto(combined, fromDevice);
                }
            }
            catch
            {
                // Ignore manifest folder read errors and proceed with available manifests.
            }

            return combined;
        }

        private static void MergeManifestInto(ManifestV1 target, ManifestV1 source)
        {
            if (target == null || source == null)
            {
                return;
            }

            foreach (var kv in source.Devices ?? new Dictionary<string, DeviceManifestEntryV1>())
            {
                if (!target.Devices.TryGetValue(kv.Key, out var existing) ||
                    (kv.Value?.LastSeenUtc ?? DateTime.MinValue) > (existing?.LastSeenUtc ?? DateTime.MinValue))
                {
                    target.Devices[kv.Key] = kv.Value;
                }
            }

            foreach (var kv in source.Files ?? new Dictionary<string, SnapshotManifestEntryV1>())
            {
                if (!target.Files.TryGetValue(kv.Key, out var existing) ||
                    (kv.Value?.UpdatedUtc ?? DateTime.MinValue) > (existing?.UpdatedUtc ?? DateTime.MinValue))
                {
                    target.Files[kv.Key] = kv.Value;
                }
            }

            foreach (var kv in source.LastSuccessfulSyncUtcByDevice ?? new Dictionary<string, DateTime>())
            {
                if (!target.LastSuccessfulSyncUtcByDevice.TryGetValue(kv.Key, out var existing) || kv.Value > existing)
                {
                    target.LastSuccessfulSyncUtcByDevice[kv.Key] = kv.Value;
                }
            }

            foreach (var localDevice in source.LastCheckedRemoteSnapshotByDevice ?? new Dictionary<string, Dictionary<string, string>>())
            {
                if (!target.LastCheckedRemoteSnapshotByDevice.TryGetValue(localDevice.Key, out var byRemote) || byRemote == null)
                {
                    byRemote = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    target.LastCheckedRemoteSnapshotByDevice[localDevice.Key] = byRemote;
                }

                foreach (var remote in localDevice.Value ?? new Dictionary<string, string>())
                {
                    byRemote[remote.Key] = remote.Value;
                }
            }

            foreach (var byDevice in source.LastMediaHashByDevice ?? new Dictionary<string, Dictionary<string, MediaExportCacheEntryV1>>())
            {
                if (!target.LastMediaHashByDevice.TryGetValue(byDevice.Key, out var byKey) || byKey == null)
                {
                    byKey = new Dictionary<string, MediaExportCacheEntryV1>(StringComparer.OrdinalIgnoreCase);
                    target.LastMediaHashByDevice[byDevice.Key] = byKey;
                }

                foreach (var cacheEntry in byDevice.Value ?? new Dictionary<string, MediaExportCacheEntryV1>())
                {
                    byKey[cacheEntry.Key] = cacheEntry.Value;
                }
            }
        }

        private static string GetDeviceManifestPath(string deviceId)
        {
            var safe = string.IsNullOrWhiteSpace(deviceId) ? "unknown-device" : deviceId.Trim();
            var invalid = Path.GetInvalidFileNameChars();
            var sanitized = new string(safe.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
            if (string.IsNullOrWhiteSpace(sanitized))
            {
                sanitized = "unknown-device";
            }

            return $"{ManifestsBasePath}/{sanitized}.json";
        }

        private string TryImportMediaPayloadToLocalDatabase(Guid gameId, ISyncProvider provider, string payloadRelativePath)
        {
            try
            {
                var base64 = provider.ReadText(payloadRelativePath);
                if (string.IsNullOrWhiteSpace(base64))
                {
                    return null;
                }

                var bytes = Convert.FromBase64String(base64);
                if (bytes.Length == 0)
                {
                    return null;
                }

                var payloadFileName = payloadRelativePath.Split('/').LastOrDefault() ?? string.Empty;
                var payloadNameWithoutExt = Path.GetFileNameWithoutExtension(payloadFileName) ?? "media";
                var extension = Path.GetExtension(payloadNameWithoutExt);
                if (string.IsNullOrWhiteSpace(extension) || extension.Length > 10)
                {
                    extension = ".bin";
                }

                var tempPath = Path.Combine(Path.GetTempPath(), "urd-" + Guid.NewGuid().ToString("N") + extension);
                try
                {
                    File.WriteAllBytes(tempPath, bytes);
                    return api.Database.AddFile(tempPath, gameId);
                }
                finally
                {
                    try { if (File.Exists(tempPath)) { File.Delete(tempPath); } } catch { }
                }
            }
            catch
            {
                return null;
            }
        }

        private string TryExportMediaPayload(ISyncProvider provider, ManifestV1 manifest, string deviceId, Guid gameId, string mediaKind, string mediaReference, bool forceRecompute)
        {
            if (provider == null || string.IsNullOrWhiteSpace(mediaReference))
            {
                return null;
            }

            string fullPath;
            try
            {
                fullPath = api.Database.GetFullFilePath(mediaReference);
            }
            catch
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            {
                return null;
            }

            try
            {
                var fileInfo = new FileInfo(fullPath);
                var sourceSignature = BuildMediaSourceSignature(fileInfo);
                var cacheKey = BuildMediaCacheKey(gameId, mediaKind);
                var cacheByKey = GetOrCreateMediaCacheByDevice(manifest, deviceId);
                if (!forceRecompute &&
                    cacheByKey.TryGetValue(cacheKey, out var cacheEntry) &&
                    cacheEntry != null &&
                    string.Equals(cacheEntry.SourceRef ?? string.Empty, mediaReference ?? string.Empty, StringComparison.Ordinal) &&
                    string.Equals(cacheEntry.SourceSignature ?? string.Empty, sourceSignature ?? string.Empty, StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(cacheEntry.PayloadPath))
                {
                    return cacheEntry.PayloadPath;
                }

                var bytes = File.ReadAllBytes(fullPath);
                if (bytes.Length == 0)
                {
                    return null;
                }
                var contentSha = ComputeSha256(bytes);

                // Cross-device dedupe: if identical payload already exists, reuse that path instead of writing a duplicate.
                if (!forceRecompute)
                {
                    var existingPayloadPath = FindExistingPayloadPathByHash(manifest, mediaKind, contentSha);
                    if (!string.IsNullOrWhiteSpace(existingPayloadPath))
                    {
                        cacheByKey[cacheKey] = new MediaExportCacheEntryV1
                        {
                            SourceRef = mediaReference,
                            SourceSignature = sourceSignature,
                            Sha256 = contentSha,
                            PayloadPath = existingPayloadPath
                        };
                        return existingPayloadPath;
                    }
                }

                var ext = Path.GetExtension(fullPath);
                if (string.IsNullOrWhiteSpace(ext) || ext.Length > 10)
                {
                    ext = ".bin";
                }

                var payloadPath = $"{SyncBase}/media/{deviceId}/{gameId}/{mediaKind}{ext}.b64";
                var base64 = Convert.ToBase64String(bytes);
                provider.WriteTextAtomic(payloadPath, base64);

                cacheByKey[cacheKey] = new MediaExportCacheEntryV1
                {
                    SourceRef = mediaReference,
                    SourceSignature = sourceSignature,
                    Sha256 = contentSha,
                    PayloadPath = payloadPath
                };

                return payloadPath;
            }
            catch
            {
                return null;
            }
        }

        private static string BuildMediaCacheKey(Guid gameId, string mediaKind)
        {
            return gameId.ToString("D") + "|" + (mediaKind ?? string.Empty).Trim().ToLowerInvariant();
        }

        private static string BuildMediaSourceSignature(FileInfo fileInfo)
        {
            if (fileInfo == null)
            {
                return string.Empty;
            }

            return fileInfo.Length.ToString(CultureInfo.InvariantCulture) + "|" + fileInfo.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static string FindExistingPayloadPathByHash(ManifestV1 manifest, string mediaKind, string sha256)
        {
            if (manifest?.LastMediaHashByDevice == null ||
                string.IsNullOrWhiteSpace(mediaKind) ||
                string.IsNullOrWhiteSpace(sha256))
            {
                return null;
            }

            var kindToken = "|" + mediaKind.Trim().ToLowerInvariant();
            foreach (var deviceMap in manifest.LastMediaHashByDevice.Values)
            {
                if (deviceMap == null)
                {
                    continue;
                }

                foreach (var item in deviceMap)
                {
                    if (!item.Key.EndsWith(kindToken, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var entry = item.Value;
                    if (entry == null ||
                        string.IsNullOrWhiteSpace(entry.PayloadPath) ||
                        string.IsNullOrWhiteSpace(entry.Sha256))
                    {
                        continue;
                    }

                    if (string.Equals(entry.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry.PayloadPath;
                    }
                }
            }

            return null;
        }

        private static Dictionary<string, MediaExportCacheEntryV1> GetOrCreateMediaCacheByDevice(ManifestV1 manifest, string deviceId)
        {
            if (manifest == null)
            {
                return new Dictionary<string, MediaExportCacheEntryV1>(StringComparer.OrdinalIgnoreCase);
            }

            if (manifest.LastMediaHashByDevice == null)
            {
                manifest.LastMediaHashByDevice = new Dictionary<string, Dictionary<string, MediaExportCacheEntryV1>>();
            }

            if (!manifest.LastMediaHashByDevice.TryGetValue(deviceId ?? string.Empty, out var byKey) || byKey == null)
            {
                byKey = new Dictionary<string, MediaExportCacheEntryV1>(StringComparer.OrdinalIgnoreCase);
                manifest.LastMediaHashByDevice[deviceId ?? string.Empty] = byKey;
            }

            return byKey;
        }

        public List<ConflictItemV1> GetConflicts(bool includeResolved = false)
        {
            var provider = new FolderSyncProvider(settingsVm.Settings.FolderPath);
            var conflicts = ReadJsonOrDefault(provider, ConflictsPath, new List<ConflictItemV1>());
            if (!includeResolved)
            {
                conflicts = conflicts.Where(IsPendingConflict).ToList();
            }

            return conflicts;
        }

        public int ApplyConflictAction(ConflictItemV1 conflict, ConflictAction action, bool applyToAllSimilar)
        {
            if (conflict == null)
            {
                return 0;
            }

            var provider = new FolderSyncProvider(settingsVm.Settings.FolderPath);
            var conflicts = ReadJsonOrDefault(provider, ConflictsPath, new List<ConflictItemV1>());
            var changed = 0;
            var applyFailures = 0;
            var failedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targetKey = BuildConflictDedupKey(conflict);

            foreach (var item in conflicts)
            {
                var shouldApply = applyToAllSimilar
                    ? string.Equals(item.Domain ?? string.Empty, conflict.Domain ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(item.FieldName ?? string.Empty, conflict.FieldName ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                    : IsSameConflictRow(item, conflict, targetKey, conflicts);

                if (!shouldApply)
                {
                    continue;
                }

                var effectiveAction = action;
                if (action == ConflictAction.UseNewest)
                {
                    effectiveAction = item.RemoteTimestampUtc >= item.LocalTimestampUtc
                        ? ConflictAction.KeepRemote
                        : ConflictAction.KeepLocal;
                }

                if (effectiveAction == ConflictAction.KeepRemote &&
                    !TryApplyRemoteConflictValueToLocalData(item))
                {
                    applyFailures++;
                    failedFields.Add(item.FieldName ?? "<unknown>");
                    continue;
                }

                var previous = item.Status ?? string.Empty;
                item.Status = GetStatusForAction(item, effectiveAction);
                if (!string.Equals(previous, item.Status, StringComparison.OrdinalIgnoreCase))
                {
                    changed++;
                }
            }

            if (changed > 0)
            {
                conflicts = conflicts.Where(IsPendingConflict).ToList();
                provider.WriteTextAtomic(ConflictsPath, Serialize(conflicts));
            }

            PendingConflictCount = conflicts.Count(IsPendingConflict);
            if (applyFailures > 0)
            {
                var failedFieldText = failedFields.Count > 0
                    ? $" Fields: {string.Join(", ", failedFields.OrderBy(x => x))}."
                    : string.Empty;
                api.Notifications.Add(
                    "urdabrumSyncConflictApplyError",
                    $"urdabrumSync: could not apply {applyFailures} remote conflict value(s) locally.{failedFieldText} Rows kept pending.",
                    NotificationType.Error);
            }
            return changed;
        }

        private bool TryApplyRemoteConflictValueToLocalData(ConflictItemV1 conflict)
        {
            if (conflict == null)
            {
                return false;
            }

            if (!string.Equals(conflict.Domain, "CoreGame", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!IsImportCoreFieldEnabled((conflict.FieldName ?? string.Empty).Trim(), settingsVm.Settings))
            {
                return false;
            }

            var game = FindGameByCanonicalKey(conflict.CanonicalGameKey);
            if (game == null)
            {
                return false;
            }

            var changed = false;
            var remoteValue = conflict.RemoteValue;
            var fieldName = (conflict.FieldName ?? string.Empty).Trim();
            switch (fieldName)
            {
                case "Name":
                    if (!string.Equals(game.Name ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.Name = remoteValue;
                        changed = true;
                    }
                    break;
                case "SortingName":
                    if (!string.Equals(game.SortingName ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.SortingName = remoteValue;
                        changed = true;
                    }
                    break;
                case "Description":
                    if (!string.Equals(game.Description ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.Description = remoteValue;
                        changed = true;
                    }
                    break;
                case "Notes":
                    if (!string.Equals(game.Notes ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.Notes = remoteValue;
                        changed = true;
                    }
                    break;
                case "Version":
                    if (!string.Equals(game.Version ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.Version = remoteValue;
                        changed = true;
                    }
                    break;
                case "IconRef":
                    if (settingsVm.Settings.ImportMediaData &&
                        settingsVm.Settings.MediaSyncMode != MediaSyncMode.Off &&
                        !string.Equals(game.Icon ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.Icon = remoteValue;
                        changed = true;
                    }
                    break;
                case "CoverImageRef":
                    if (settingsVm.Settings.ImportMediaData &&
                        settingsVm.Settings.MediaSyncMode != MediaSyncMode.Off &&
                        !string.Equals(game.CoverImage ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.CoverImage = remoteValue;
                        changed = true;
                    }
                    break;
                case "BackgroundImageRef":
                    if (settingsVm.Settings.ImportMediaData &&
                        settingsVm.Settings.MediaSyncMode != MediaSyncMode.Off &&
                        !string.Equals(game.BackgroundImage ?? string.Empty, remoteValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        game.BackgroundImage = remoteValue;
                        changed = true;
                    }
                    break;
                case "ReleaseDate":
                    if (TryParseConflictDateTime(remoteValue, out var releaseDate))
                    {
                        var normalizedReleaseDate = new ReleaseDate(releaseDate.Date);
                        if (game.ReleaseDate == null || game.ReleaseDate.Value.CompareTo(normalizedReleaseDate) != 0)
                        {
                            game.ReleaseDate = normalizedReleaseDate;
                            changed = true;
                        }
                    }
                    else
                    {
                        return false;
                    }
                    break;
                case "CompletionStatusId":
                    if (Guid.TryParse(remoteValue, out var completionId) && game.CompletionStatusId != completionId)
                    {
                        game.CompletionStatusId = completionId;
                        changed = true;
                    }
                    break;
                case "UserScore":
                    if (int.TryParse(remoteValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userScore))
                    {
                        if (game.UserScore != userScore)
                        {
                            game.UserScore = userScore;
                            changed = true;
                        }
                    }
                    break;
                case "Playtime":
                    if (!ulong.TryParse(remoteValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var playtime))
                    {
                        return false;
                    }

                    if (game.Playtime != playtime)
                    {
                        game.Playtime = playtime;
                        changed = true;
                    }
                    break;
                case "PlayCount":
                    if (!ulong.TryParse(remoteValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var playCount))
                    {
                        return false;
                    }

                    if (game.PlayCount != playCount)
                    {
                        game.PlayCount = playCount;
                        changed = true;
                    }
                    break;
                case "LastActivity":
                    if (!TryParseConflictDateTime(remoteValue, out var lastActivity))
                    {
                        return false;
                    }

                    if (!game.LastActivity.HasValue || game.LastActivity.Value != lastActivity)
                    {
                        game.LastActivity = lastActivity;
                        changed = true;
                    }
                    break;
                case "Favorite":
                    if (!TryParseBoolFlexible(remoteValue, out var favorite))
                    {
                        return false;
                    }

                    if (game.Favorite != favorite)
                    {
                        game.Favorite = favorite;
                        changed = true;
                    }
                    break;
                case "Hidden":
                    if (!TryParseBoolFlexible(remoteValue, out var hidden))
                    {
                        return false;
                    }

                    if (game.Hidden != hidden)
                    {
                        game.Hidden = hidden;
                        changed = true;
                    }
                    break;
                case "TagIds":
                    if (!TryParseGuidList(remoteValue, out var tagIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.TagIds, tagIds))
                    {
                        game.TagIds = tagIds;
                        changed = true;
                    }
                    break;
                case "CategoryIds":
                    if (!TryParseGuidList(remoteValue, out var categoryIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.CategoryIds, categoryIds))
                    {
                        game.CategoryIds = categoryIds;
                        changed = true;
                    }
                    break;
                case "GenreIds":
                    if (!TryParseGuidList(remoteValue, out var genreIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.GenreIds, genreIds))
                    {
                        game.GenreIds = genreIds;
                        changed = true;
                    }
                    break;
                case "FeatureIds":
                    if (!TryParseGuidList(remoteValue, out var featureIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.FeatureIds, featureIds))
                    {
                        game.FeatureIds = featureIds;
                        changed = true;
                    }
                    break;
                case "SeriesIds":
                    if (!TryParseGuidList(remoteValue, out var seriesIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.SeriesIds, seriesIds))
                    {
                        game.SeriesIds = seriesIds;
                        changed = true;
                    }
                    break;
                case "DeveloperIds":
                    if (!TryParseGuidList(remoteValue, out var developerIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.DeveloperIds, developerIds))
                    {
                        game.DeveloperIds = developerIds;
                        changed = true;
                    }
                    break;
                case "PublisherIds":
                    if (!TryParseGuidList(remoteValue, out var publisherIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.PublisherIds, publisherIds))
                    {
                        game.PublisherIds = publisherIds;
                        changed = true;
                    }
                    break;
                case "RegionIds":
                    if (!TryParseGuidList(remoteValue, out var regionIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.RegionIds, regionIds))
                    {
                        game.RegionIds = regionIds;
                        changed = true;
                    }
                    break;
                case "PlatformIds":
                    if (!TryParseGuidList(remoteValue, out var platformIds))
                    {
                        return false;
                    }

                    if (!AreGuidListsEqual(game.PlatformIds, platformIds))
                    {
                        game.PlatformIds = platformIds;
                        changed = true;
                    }
                    break;
                default:
                    return false;
            }

            if (!changed)
            {
                return true;
            }

            IsApplyingLocalChanges = true;
            try
            {
                api.Database.Games.Update(game);
            }
            finally
            {
                IsApplyingLocalChanges = false;
            }

            return true;
        }

        private static bool TryParseConflictDateTime(string input, out DateTime parsed)
        {
            parsed = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            return DateTime.TryParseExact(
                       input,
                       "o",
                       CultureInfo.InvariantCulture,
                       DateTimeStyles.RoundtripKind,
                       out parsed)
                   || DateTime.TryParse(
                       input,
                       CultureInfo.InvariantCulture,
                       DateTimeStyles.AssumeLocal,
                       out parsed)
                   || DateTime.TryParse(
                       input,
                       CultureInfo.CurrentCulture,
                       DateTimeStyles.AssumeLocal,
                       out parsed);
        }

        private static bool TryParseBoolFlexible(string input, out bool value)
        {
            value = false;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            if (bool.TryParse(input, out value))
            {
                return true;
            }

            if (string.Equals(input, "1", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }

            if (string.Equals(input, "0", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }

            return false;
        }

        private static bool TryParseGuidList(string input, out List<Guid> values)
        {
            values = new List<Guid>();
            if (string.IsNullOrWhiteSpace(input))
            {
                return true;
            }

            var tokens = input
                .Split(new[] { ',', ';', '|', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();

            foreach (var token in tokens)
            {
                if (!Guid.TryParse(token, out var guid))
                {
                    return false;
                }

                values.Add(guid);
            }

            return true;
        }

        private static bool AreGuidListsEqual(IReadOnlyList<Guid> left, IReadOnlyList<Guid> right)
        {
            var a = left ?? new List<Guid>();
            var b = right ?? new List<Guid>();
            if (a.Count != b.Count)
            {
                return false;
            }

            for (var i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        private int EnsureTaxonomyItemsExist(TaxonomyBinding binding, Dictionary<Guid, string> incoming)
        {
            if (binding == null || incoming == null || incoming.Count == 0)
            {
                return 0;
            }

            var collection = GetDatabaseCollection(binding.CollectionName);
            if (collection == null)
            {
                return 0;
            }

            var modelType = typeof(Game).Assembly.GetType("Playnite.SDK.Models." + binding.ModelTypeName);
            if (modelType == null)
            {
                return 0;
            }

            var addMethod = collection.GetType()
                .GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m =>
                {
                    if (!string.Equals(m.Name, "Add", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    var p = m.GetParameters();
                    return p.Length == 1 && p[0].ParameterType.IsAssignableFrom(modelType);
                });
            if (addMethod == null)
            {
                return 0;
            }

            var idProperty = modelType.GetProperty("Id", BindingFlags.Instance | BindingFlags.Public);
            var nameProperty = modelType.GetProperty("Name", BindingFlags.Instance | BindingFlags.Public);
            if (idProperty == null || nameProperty == null || !idProperty.CanWrite || !nameProperty.CanWrite)
            {
                return 0;
            }

            var existing = GetTaxonomyNameMap(binding.CollectionName);
            var added = 0;
            foreach (var kv in incoming)
            {
                if (existing.ContainsKey(kv.Key))
                {
                    continue;
                }

                var name = kv.Value?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                try
                {
                    var instance = Activator.CreateInstance(modelType);
                    idProperty.SetValue(instance, kv.Key);
                    nameProperty.SetValue(instance, name);
                    addMethod.Invoke(collection, new[] { instance });
                    existing[kv.Key] = name;
                    added++;
                }
                catch
                {
                    // Skip invalid taxonomy rows from remote snapshots.
                }
            }

            return added;
        }

        private object GetDatabaseCollection(string collectionName)
        {
            if (string.IsNullOrWhiteSpace(collectionName))
            {
                return null;
            }

            var database = api?.Database;
            if (database == null)
            {
                return null;
            }

            var property = database.GetType().GetProperty(collectionName, BindingFlags.Instance | BindingFlags.Public);
            return property?.GetValue(database);
        }

        private Dictionary<Guid, string> GetTaxonomyNameMap(string collectionName)
        {
            var map = new Dictionary<Guid, string>();
            var collection = GetDatabaseCollection(collectionName);
            if (collection is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    var itemType = item.GetType();
                    var idProp = itemType.GetProperty("Id", BindingFlags.Instance | BindingFlags.Public);
                    var nameProp = itemType.GetProperty("Name", BindingFlags.Instance | BindingFlags.Public);
                    if (idProp == null || nameProp == null)
                    {
                        continue;
                    }

                    var idObj = idProp.GetValue(item);
                    var nameObj = nameProp.GetValue(item);
                    if (!(idObj is Guid id) || id == Guid.Empty)
                    {
                        continue;
                    }

                    map[id] = nameObj?.ToString() ?? string.Empty;
                }
            }

            return map;
        }

        private static string GetCollectionNameForIdsField(string fieldName)
        {
            switch ((fieldName ?? string.Empty).Trim())
            {
                case "TagIds": return "Tags";
                case "CategoryIds": return "Categories";
                case "GenreIds": return "Genres";
                case "FeatureIds": return "Features";
                case "SeriesIds": return "Series";
                case "DeveloperIds": return "Developers";
                case "PublisherIds": return "Publishers";
                case "RegionIds": return "Regions";
                case "PlatformIds": return "Platforms";
                default: return null;
            }
        }

        private static bool IsImportCoreFieldEnabled(string fieldName, SyncSettings settings)
        {
            if (settings == null || !settings.ImportCoreData)
            {
                return false;
            }

            switch ((fieldName ?? string.Empty).Trim())
            {
                case "Name": return settings.ImportCoreName;
                case "SortingName": return settings.ImportCoreSortingName;
                case "Description": return settings.ImportCoreDescription;
                case "Notes": return settings.ImportCoreNotes;
                case "Version": return settings.ImportCoreVersion;
                case "ReleaseDate": return settings.ImportCoreReleaseDate;
                case "Playtime": return settings.ImportCorePlaytime;
                case "PlayCount": return settings.ImportCorePlayCount;
                case "LastActivity": return settings.ImportCoreLastActivity;
                case "CompletionStatusId": return settings.ImportCoreCompletionStatus;
                case "UserScore": return settings.ImportCoreUserScore;
                case "Favorite": return settings.ImportCoreFavorite;
                case "Hidden": return settings.ImportCoreHidden;
                case "TagIds": return settings.ImportCoreTagIds;
                case "CategoryIds": return settings.ImportCoreCategoryIds;
                case "GenreIds": return settings.ImportCoreGenreIds;
                case "FeatureIds": return settings.ImportCoreFeatureIds;
                case "SeriesIds": return settings.ImportCoreSeriesIds;
                case "DeveloperIds": return settings.ImportCoreDeveloperIds;
                case "PublisherIds": return settings.ImportCorePublisherIds;
                case "RegionIds": return settings.ImportCoreRegionIds;
                case "PlatformIds": return settings.ImportCorePlatformIds;
                case "IconRef":
                case "CoverImageRef":
                case "BackgroundImageRef":
                    return settings.ImportMediaData;
                default:
                    return true;
            }
        }

        public string FormatConflictValueForDisplay(ConflictItemV1 conflict, bool useRemoteValue)
        {
            if (conflict == null)
            {
                return string.Empty;
            }

            var rawValue = useRemoteValue ? conflict.RemoteValue : conflict.LocalValue;
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return string.Empty;
            }

            var fieldName = (conflict.FieldName ?? string.Empty).Trim();
            var collectionName = GetCollectionNameForIdsField(fieldName);
            if (!string.IsNullOrWhiteSpace(collectionName) && TryParseGuidList(rawValue, out var ids))
            {
                var nameMap = GetTaxonomyNameMap(collectionName);
                var labels = ids.Select(id =>
                {
                    if (nameMap.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }

                    return id.ToString("D");
                }).ToList();

                return string.Join(", ", labels);
            }

            if (string.Equals(fieldName, "CompletionStatusId", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(rawValue, out var completionId))
            {
                var statuses = GetTaxonomyNameMap("CompletionStatuses");
                if (statuses.TryGetValue(completionId, out var statusName) && !string.IsNullOrWhiteSpace(statusName))
                {
                    return statusName;
                }
            }

            return rawValue;
        }

        public List<DeviceStatusInfo> GetDeviceStatusInfos()
        {
            var provider = new FolderSyncProvider(settingsVm.Settings.FolderPath);
            var manifest = ReadCombinedManifest(provider, settingsVm.Settings.DeviceId);
            var result = new List<DeviceStatusInfo>();

            foreach (var device in manifest.Devices)
            {
                manifest.LastSuccessfulSyncUtcByDevice.TryGetValue(device.Key, out var lastSyncUtc);
                result.Add(new DeviceStatusInfo
                {
                    DeviceId = device.Key,
                    DeviceName = device.Value?.DeviceName ?? string.Empty,
                    LastSeenUtc = device.Value?.LastSeenUtc ?? DateTime.MinValue,
                    LastSuccessfulSyncUtc = lastSyncUtc
                });
            }

            return result.OrderByDescending(x => x.LastSeenUtc).ToList();
        }

        public ConflictGameDisplayInfo GetConflictGameDisplayInfo(ConflictItemV1 conflict)
        {
            if (conflict == null)
            {
                return new ConflictGameDisplayInfo { GameName = "Unknown game", IconPath = null };
            }

            var game = FindGameByCanonicalKey(conflict.CanonicalGameKey);
            if (game == null &&
                string.Equals(conflict.FieldName, "Name", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(conflict.LocalValue))
            {
                var localName = NormalizeName(conflict.LocalValue);
                game = api.Database.Games.FirstOrDefault(g => string.Equals(NormalizeName(g.Name), localName, StringComparison.OrdinalIgnoreCase));
            }

            string iconPath = null;
            if (game != null && !string.IsNullOrWhiteSpace(game.Icon))
            {
                try
                {
                    iconPath = api.Database.GetFullFilePath(game.Icon);
                }
                catch
                {
                    iconPath = null;
                }
            }

            return new ConflictGameDisplayInfo
            {
                GameName = game?.Name ?? (!string.IsNullOrWhiteSpace(conflict.LocalValue) ? conflict.LocalValue : (conflict.CanonicalGameKey ?? "Unknown game")),
                IconPath = iconPath
            };
        }

        private static string GetStatusForAction(ConflictItemV1 item, ConflictAction action)
        {
            switch (action)
            {
                case ConflictAction.KeepLocal:
                    return "ResolvedKeepLocal";
                case ConflictAction.KeepRemote:
                    return "ResolvedKeepRemote";
                case ConflictAction.UseNewest:
                    return item.RemoteTimestampUtc >= item.LocalTimestampUtc ? "ResolvedKeepRemote" : "ResolvedKeepLocal";
                case ConflictAction.DecideLater:
                    return "Pending";
                default:
                    return item.Status ?? "Pending";
            }
        }

        private static bool IsPendingConflict(ConflictItemV1 conflict)
        {
            if (conflict == null)
            {
                return false;
            }

            return !string.Equals(conflict.Status, "ResolvedKeepLocal", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(conflict.Status, "ResolvedKeepRemote", StringComparison.OrdinalIgnoreCase);
        }

        private static void AddConflict(List<ConflictItemV1> conflicts, HashSet<string> dedup, ConflictItemV1 conflict)
        {
            var key = BuildConflictDedupKey(conflict);
            if (dedup.Contains(key))
            {
                return;
            }

            conflicts.Add(conflict);
            dedup.Add(key);
        }

        private static string BuildConflictDedupKey(ConflictItemV1 conflict)
        {
            return string.Join(
                "|",
                conflict.Domain ?? string.Empty,
                conflict.CanonicalGameKey ?? string.Empty,
                conflict.FieldName ?? string.Empty,
                conflict.LocalValue ?? string.Empty,
                conflict.RemoteValue ?? string.Empty);
        }

        private static bool IsSameConflictRow(
            ConflictItemV1 candidate,
            ConflictItemV1 selected,
            string selectedDedupKey,
            List<ConflictItemV1> allConflicts)
        {
            if (candidate == null || selected == null)
            {
                return false;
            }

            // Keep the original strict match first.
            if (string.Equals(BuildConflictDedupKey(candidate), selectedDedupKey, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Fallback to stable row identity that does not depend on value serialization.
            if (string.Equals(candidate.Domain ?? string.Empty, selected.Domain ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.CanonicalGameKey ?? string.Empty, selected.CanonicalGameKey ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.FieldName ?? string.Empty, selected.FieldName ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                candidate.LocalTimestampUtc == selected.LocalTimestampUtc &&
                candidate.RemoteTimestampUtc == selected.RemoteTimestampUtc)
            {
                return true;
            }

            // Last resort for legacy rows where timestamps may be missing/default.
            var sameGroup = allConflicts.Where(x =>
                string.Equals(x?.Domain ?? string.Empty, selected.Domain ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x?.CanonicalGameKey ?? string.Empty, selected.CanonicalGameKey ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x?.FieldName ?? string.Empty, selected.FieldName ?? string.Empty, StringComparison.OrdinalIgnoreCase)).ToList();

            return sameGroup.Count == 1 && ReferenceEquals(sameGroup[0], candidate);
        }

        private static T ReadJsonOrDefault<T>(ISyncProvider provider, string path, T fallback)
        {
            try
            {
                var text = provider.ReadText(path);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return fallback;
                }
                return JsonConvert.DeserializeObject<T>(text) ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static string Serialize(object value)
        {
            return JsonConvert.SerializeObject(value, Formatting.Indented);
        }

        private Game FindGameByCanonicalKey(string canonicalKey)
        {
            if (string.IsNullOrWhiteSpace(canonicalKey))
            {
                return null;
            }

            // First pass: compare against canonical key recomputed from current DB row.
            var exactCanonicalMatch = api.Database.Games.FirstOrDefault(g =>
                string.Equals(BuildCanonicalKey(g.SourceId, g.GameId, g.Name), canonicalKey, StringComparison.OrdinalIgnoreCase));
            if (exactCanonicalMatch != null)
            {
                return exactCanonicalMatch;
            }

            if (canonicalKey.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            {
                var normalized = canonicalKey.Substring(5);
                return api.Database.Games.FirstOrDefault(g =>
                    string.Equals(NormalizeName(g.Name), normalized, StringComparison.OrdinalIgnoreCase));
            }

            var separator = canonicalKey.IndexOf(':');
            if (separator <= 0 || separator >= canonicalKey.Length - 1)
            {
                return null;
            }

            var sourceToken = canonicalKey.Substring(0, separator);
            var gameToken = canonicalKey.Substring(separator + 1);
            if (!Guid.TryParse(sourceToken, out var parsedSource))
            {
                return null;
            }

            return api.Database.Games.FirstOrDefault(g =>
                g.SourceId == parsedSource &&
                string.Equals(g.GameId?.ToString(), gameToken, StringComparison.OrdinalIgnoreCase));
        }

        private static string ComputeSha256(string input)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input ?? string.Empty));
                return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static string ComputeSha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes ?? Array.Empty<byte>());
                return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
            }
        }
    }
}
