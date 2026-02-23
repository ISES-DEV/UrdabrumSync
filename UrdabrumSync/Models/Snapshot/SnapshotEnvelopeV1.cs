using System;
using System.Collections.Generic;

namespace UrdabrumSync.Models.Snapshot
{
    public class SnapshotEnvelopeV1
    {
        public int SchemaVersion { get; set; } = 1;
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public DateTime CreatedUtc { get; set; }
        public List<CoreGameRecordV1> CoreGames { get; set; } = new List<CoreGameRecordV1>();
        public List<GameActivityRecordV1> GameActivities { get; set; } = new List<GameActivityRecordV1>();
        public ConfigurationsRecordV1 Configurations { get; set; } = new ConfigurationsRecordV1();
        public TaxonomySnapshotV1 Taxonomy { get; set; } = new TaxonomySnapshotV1();
        public List<ConflictItemV1> UnresolvedConflicts { get; set; } = new List<ConflictItemV1>();
    }
}
