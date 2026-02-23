using System;

namespace UrdabrumSync.Models.Settings
{
    public class SyncSettings
    {
        public string DeviceName { get; set; } = Environment.MachineName;
        public string DeviceId { get; set; } = Guid.NewGuid().ToString("D");
        public SyncProviderType ProviderType { get; set; } = SyncProviderType.Folder;
        public string FolderPath { get; set; } = string.Empty;
        public bool Manual { get; set; } = true;
        public bool OnStartup { get; set; } = true;
        public bool OnGameStopped { get; set; } = true;
        public bool OnLibraryUpdatedDebounced { get; set; } = true;
        public bool ImportCoreData { get; set; } = true;
        public bool ImportGameActivityData { get; set; } = true;
        public bool ImportTaxonomyData { get; set; } = true;
        public bool ImportMediaData { get; set; } = true;
        public bool ExportCoreData { get; set; } = true;
        public bool ExportGameActivityData { get; set; } = true;
        public bool ExportTaxonomyData { get; set; } = true;
        public bool ExportMediaData { get; set; } = true;
        public bool ImportCoreName { get; set; } = true;
        public bool ImportCoreSortingName { get; set; } = true;
        public bool ImportCoreDescription { get; set; } = true;
        public bool ImportCoreNotes { get; set; } = true;
        public bool ImportCoreVersion { get; set; } = true;
        public bool ImportCoreReleaseDate { get; set; } = true;
        public bool ImportCorePlaytime { get; set; } = true;
        public bool ImportCorePlayCount { get; set; } = true;
        public bool ImportCoreLastActivity { get; set; } = true;
        public bool ImportCoreCompletionStatus { get; set; } = true;
        public bool ImportCoreUserScore { get; set; } = true;
        public bool ImportCoreFavorite { get; set; } = true;
        public bool ImportCoreHidden { get; set; } = true;
        public bool ImportCoreTagIds { get; set; } = true;
        public bool ImportCoreCategoryIds { get; set; } = true;
        public bool ImportCoreGenreIds { get; set; } = true;
        public bool ImportCoreFeatureIds { get; set; } = true;
        public bool ImportCoreSeriesIds { get; set; } = true;
        public bool ImportCoreDeveloperIds { get; set; } = true;
        public bool ImportCorePublisherIds { get; set; } = true;
        public bool ImportCoreRegionIds { get; set; } = true;
        public bool ImportCorePlatformIds { get; set; } = true;
        public bool ExportCoreName { get; set; } = true;
        public bool ExportCoreSortingName { get; set; } = true;
        public bool ExportCoreDescription { get; set; } = true;
        public bool ExportCoreNotes { get; set; } = true;
        public bool ExportCoreVersion { get; set; } = true;
        public bool ExportCoreReleaseDate { get; set; } = true;
        public bool ExportCorePlaytime { get; set; } = true;
        public bool ExportCorePlayCount { get; set; } = true;
        public bool ExportCoreLastActivity { get; set; } = true;
        public bool ExportCoreCompletionStatus { get; set; } = true;
        public bool ExportCoreUserScore { get; set; } = true;
        public bool ExportCoreFavorite { get; set; } = true;
        public bool ExportCoreHidden { get; set; } = true;
        public bool ExportCoreTagIds { get; set; } = true;
        public bool ExportCoreCategoryIds { get; set; } = true;
        public bool ExportCoreGenreIds { get; set; } = true;
        public bool ExportCoreFeatureIds { get; set; } = true;
        public bool ExportCoreSeriesIds { get; set; } = true;
        public bool ExportCoreDeveloperIds { get; set; } = true;
        public bool ExportCorePublisherIds { get; set; } = true;
        public bool ExportCoreRegionIds { get; set; } = true;
        public bool ExportCorePlatformIds { get; set; } = true;
        public bool EnableRemoteSnapshotCheckpoint { get; set; } = false;
        public RemoteSnapshotSyncMode RemoteSnapshotSyncMode { get; set; } = RemoteSnapshotSyncMode.LatestPerDeviceWithCheckpoint;
        public MediaSyncMode MediaSyncMode { get; set; } = MediaSyncMode.Off;
        public GameActivityWriteMode GameActivityWriteMode { get; set; } = GameActivityWriteMode.UseApiBridge;
        public bool ConflictQueueEnabled { get; set; } = true;
        public bool EnableUnsafeGameActivityFileFallback { get; set; } = false;
        public bool EnableSyncDevicesTab { get; set; } = true;

        public SyncSettings Clone()
        {
            return new SyncSettings
            {
                DeviceName = DeviceName,
                DeviceId = DeviceId,
                ProviderType = ProviderType,
                FolderPath = FolderPath,
                Manual = Manual,
                OnStartup = OnStartup,
                OnGameStopped = OnGameStopped,
                OnLibraryUpdatedDebounced = OnLibraryUpdatedDebounced,
                ImportCoreData = ImportCoreData,
                ImportGameActivityData = ImportGameActivityData,
                ImportTaxonomyData = ImportTaxonomyData,
                ImportMediaData = ImportMediaData,
                ExportCoreData = ExportCoreData,
                ExportGameActivityData = ExportGameActivityData,
                ExportTaxonomyData = ExportTaxonomyData,
                ExportMediaData = ExportMediaData,
                ImportCoreName = ImportCoreName,
                ImportCoreSortingName = ImportCoreSortingName,
                ImportCoreDescription = ImportCoreDescription,
                ImportCoreNotes = ImportCoreNotes,
                ImportCoreVersion = ImportCoreVersion,
                ImportCoreReleaseDate = ImportCoreReleaseDate,
                ImportCorePlaytime = ImportCorePlaytime,
                ImportCorePlayCount = ImportCorePlayCount,
                ImportCoreLastActivity = ImportCoreLastActivity,
                ImportCoreCompletionStatus = ImportCoreCompletionStatus,
                ImportCoreUserScore = ImportCoreUserScore,
                ImportCoreFavorite = ImportCoreFavorite,
                ImportCoreHidden = ImportCoreHidden,
                ImportCoreTagIds = ImportCoreTagIds,
                ImportCoreCategoryIds = ImportCoreCategoryIds,
                ImportCoreGenreIds = ImportCoreGenreIds,
                ImportCoreFeatureIds = ImportCoreFeatureIds,
                ImportCoreSeriesIds = ImportCoreSeriesIds,
                ImportCoreDeveloperIds = ImportCoreDeveloperIds,
                ImportCorePublisherIds = ImportCorePublisherIds,
                ImportCoreRegionIds = ImportCoreRegionIds,
                ImportCorePlatformIds = ImportCorePlatformIds,
                ExportCoreName = ExportCoreName,
                ExportCoreSortingName = ExportCoreSortingName,
                ExportCoreDescription = ExportCoreDescription,
                ExportCoreNotes = ExportCoreNotes,
                ExportCoreVersion = ExportCoreVersion,
                ExportCoreReleaseDate = ExportCoreReleaseDate,
                ExportCorePlaytime = ExportCorePlaytime,
                ExportCorePlayCount = ExportCorePlayCount,
                ExportCoreLastActivity = ExportCoreLastActivity,
                ExportCoreCompletionStatus = ExportCoreCompletionStatus,
                ExportCoreUserScore = ExportCoreUserScore,
                ExportCoreFavorite = ExportCoreFavorite,
                ExportCoreHidden = ExportCoreHidden,
                ExportCoreTagIds = ExportCoreTagIds,
                ExportCoreCategoryIds = ExportCoreCategoryIds,
                ExportCoreGenreIds = ExportCoreGenreIds,
                ExportCoreFeatureIds = ExportCoreFeatureIds,
                ExportCoreSeriesIds = ExportCoreSeriesIds,
                ExportCoreDeveloperIds = ExportCoreDeveloperIds,
                ExportCorePublisherIds = ExportCorePublisherIds,
                ExportCoreRegionIds = ExportCoreRegionIds,
                ExportCorePlatformIds = ExportCorePlatformIds,
                EnableRemoteSnapshotCheckpoint = EnableRemoteSnapshotCheckpoint,
                RemoteSnapshotSyncMode = RemoteSnapshotSyncMode,
                MediaSyncMode = MediaSyncMode,
                GameActivityWriteMode = GameActivityWriteMode,
                ConflictQueueEnabled = ConflictQueueEnabled,
                EnableUnsafeGameActivityFileFallback = EnableUnsafeGameActivityFileFallback,
                EnableSyncDevicesTab = EnableSyncDevicesTab
            };
        }
    }
}
