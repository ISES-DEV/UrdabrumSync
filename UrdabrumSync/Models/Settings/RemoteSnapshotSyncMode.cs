namespace UrdabrumSync.Models.Settings
{
    public enum RemoteSnapshotSyncMode
    {
        FullSevenDayWindow = 0,
        LatestPerDeviceNoCheckpoint = 1,
        LatestPerDeviceWithCheckpoint = 2
    }
}

