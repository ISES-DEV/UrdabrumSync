using System.Windows.Controls;
using UrdabrumSync.Services;

namespace UrdabrumSync.Views
{
    public partial class ConflictQueuePanel : UserControl
    {
        public ConflictQueuePanel(SyncCoordinator coordinator)
        {
            InitializeComponent();
            LastResultText.Text = "Last result: " + coordinator.LastResultText;
            PendingCountText.Text = "Pending conflicts: " + coordinator.PendingConflictCount;
        }
    }
}
