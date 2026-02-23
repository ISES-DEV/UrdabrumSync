using System.Collections.ObjectModel;
using UrdabrumSync.Models.Snapshot;

namespace UrdabrumSync.ViewModels
{
    public class ConflictQueueViewModel
    {
        public ObservableCollection<ConflictItemV1> Items { get; } = new ObservableCollection<ConflictItemV1>();

        public int PendingCount => Items.Count;
    }
}
