using System;
using System.Collections.Generic;

namespace UrdabrumSync.Models.Snapshot
{
    public class ManifestV1
    {
        public int SchemaVersion { get; set; } = 1;
        public Dictionary<string, DeviceManifestEntryV1> Devices { get; set; } = new Dictionary<string, DeviceManifestEntryV1>();
        public Dictionary<string, SnapshotManifestEntryV1> Files { get; set; } = new Dictionary<string, SnapshotManifestEntryV1>();
        public Dictionary<string, DateTime> LastSuccessfulSyncUtcByDevice { get; set; } = new Dictionary<string, DateTime>();
        public Dictionary<string, Dictionary<string, string>> LastCheckedRemoteSnapshotByDevice { get; set; } = new Dictionary<string, Dictionary<string, string>>();
        public Dictionary<string, Dictionary<string, MediaExportCacheEntryV1>> LastMediaHashByDevice { get; set; } = new Dictionary<string, Dictionary<string, MediaExportCacheEntryV1>>();
    }

    public class DeviceManifestEntryV1
    {
        public string DeviceName { get; set; }
        public DateTime LastSeenUtc { get; set; }
    }

    public class SnapshotManifestEntryV1
    {
        public string Sha256 { get; set; }
        public DateTime UpdatedUtc { get; set; }
    }

    public class MediaExportCacheEntryV1
    {
        public string SourceRef { get; set; }
        public string SourceSignature { get; set; }
        public string Sha256 { get; set; }
        public string PayloadPath { get; set; }
    }
}
