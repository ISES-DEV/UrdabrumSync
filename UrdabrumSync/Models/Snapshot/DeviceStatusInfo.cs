using System;

namespace UrdabrumSync.Models.Snapshot
{
    public class DeviceStatusInfo
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public DateTime LastSuccessfulSyncUtc { get; set; }
    }
}
