using System.Windows.Controls;
using UrdabrumSync.Models.Settings;

namespace UrdabrumSync.Views
{
    public partial class SyncSettingsView : UserControl
    {
        public SyncSettingsView()
        {
            InitializeComponent();
            ProviderTypeCombo.ItemsSource = new[]
            {
                SyncProviderType.Folder
            };
            MediaSyncModeCombo.ItemsSource = new[]
            {
                MediaSyncMode.Off,
                MediaSyncMode.References,
                MediaSyncMode.Full
            };
            GameActivityWriteModeCombo.ItemsSource = new[]
            {
                new { Value = GameActivityWriteMode.UseApiBridge, Label = "Use API Bridge (needs forked version)" },
                new { Value = GameActivityWriteMode.UseDirectFileEdit, Label = "Use Direct File Edit (may have write issues)" }
            };
            RemoteSnapshotSyncModeCombo.ItemsSource = new[]
            {
                new { Value = RemoteSnapshotSyncMode.FullSevenDayWindow, Label = "Full Seven Day Window" },
                new { Value = RemoteSnapshotSyncMode.LatestPerDeviceNoCheckpoint, Label = "Latest Per Device (No Checkpoint)" },
                new { Value = RemoteSnapshotSyncMode.LatestPerDeviceWithCheckpoint, Label = "Latest Per Device (With Checkpoint)" }
            };
        }
    }
}
