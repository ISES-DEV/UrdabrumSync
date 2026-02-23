using System.Windows;
using System.Windows.Controls;
using UrdabrumSync.Services;

namespace UrdabrumSync.Views
{
    public partial class SyncInfoPanel : UserControl
    {
        private readonly SyncCoordinator coordinator;
        private readonly System.Action openConflictsAction;

        public SyncInfoPanel(SyncCoordinator coordinator, System.Action openConflictsAction = null)
        {
            this.coordinator = coordinator;
            this.openConflictsAction = openConflictsAction;
            InitializeComponent();
            Reload();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            Reload();
        }

        private void OpenConflictPopup_Click(object sender, RoutedEventArgs e)
        {
            if (openConflictsAction != null)
            {
                openConflictsAction.Invoke();
            }
            else
            {
                var popupWindow = new Window
                {
                    Title = "UrdabrumSync Conflicts",
                    Width = 1200,
                    Height = 760,
                    MinWidth = 900,
                    MinHeight = 520,
                    Owner = Application.Current?.MainWindow,
                    Content = new ConflictPopupWindow(coordinator),
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };
                popupWindow.ShowDialog();
            }
            Reload();
        }

        private void Reload()
        {
            LastResultText.Text = "Last result: " + coordinator.LastResultText;
            PendingCountText.Text = "Pending conflicts: " + coordinator.PendingConflictCount;
            DevicesGrid.ItemsSource = coordinator.GetDeviceStatusInfos();
        }
    }
}
