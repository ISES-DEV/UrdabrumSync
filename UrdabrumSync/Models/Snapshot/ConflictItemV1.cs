using System;

namespace UrdabrumSync.Models.Snapshot
{
    public class ConflictItemV1
    {
        public string Domain { get; set; }
        public string CanonicalGameKey { get; set; }
        public string FieldName { get; set; }
        public string LocalValue { get; set; }
        public string RemoteValue { get; set; }
        public DateTime LocalTimestampUtc { get; set; }
        public DateTime RemoteTimestampUtc { get; set; }
        public string RemoteDeviceId { get; set; }
        public string RemoteDeviceName { get; set; }
        public double Confidence { get; set; }
        public string Status { get; set; }
    }
}
