using System.Collections.Generic;
using Playnite.SDK;
using Playnite.SDK.Plugins;
using UrdabrumSync.Models.Settings;

namespace UrdabrumSync
{
    public class UrdabrumSyncSettingsViewModel : ObservableObject, ISettings
    {
        private readonly UrdabrumSyncPlugin plugin;
        private SyncSettings editingClone;

        public SyncSettings Settings { get; private set; }

        public UrdabrumSyncSettingsViewModel(UrdabrumSyncPlugin plugin)
        {
            this.plugin = plugin;
            Settings = plugin.LoadPluginSettings<SyncSettings>() ?? new SyncSettings();
            if (Settings.RemoteSnapshotSyncMode != RemoteSnapshotSyncMode.FullSevenDayWindow &&
                Settings.RemoteSnapshotSyncMode != RemoteSnapshotSyncMode.LatestPerDeviceNoCheckpoint &&
                Settings.RemoteSnapshotSyncMode != RemoteSnapshotSyncMode.LatestPerDeviceWithCheckpoint)
            {
                Settings.RemoteSnapshotSyncMode = Settings.EnableRemoteSnapshotCheckpoint
                    ? RemoteSnapshotSyncMode.LatestPerDeviceWithCheckpoint
                    : RemoteSnapshotSyncMode.LatestPerDeviceNoCheckpoint;
            }
        }

        public void BeginEdit()
        {
            editingClone = Settings.Clone();
        }

        public void CancelEdit()
        {
            if (editingClone != null)
            {
                Settings = editingClone.Clone();
                OnPropertyChanged(nameof(Settings));
            }
        }

        public void EndEdit()
        {
            var restartRequired = editingClone != null &&
                                  editingClone.EnableSyncDevicesTab != Settings.EnableSyncDevicesTab;
            plugin.SavePluginSettings(Settings);
            if (restartRequired)
            {
                plugin.ShowRestartRequiredMessage();
            }
        }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();

            if (string.IsNullOrWhiteSpace(Settings.DeviceName))
            {
                errors.Add("Device name cannot be empty.");
            }

            if (string.IsNullOrWhiteSpace(Settings.DeviceId))
            {
                errors.Add("Device ID cannot be empty.");
            }

            if (Settings.ProviderType == SyncProviderType.Folder && string.IsNullOrWhiteSpace(Settings.FolderPath))
            {
                errors.Add("Folder path is required when provider type is Folder.");
            }

            return errors.Count == 0;
        }
    }
}

