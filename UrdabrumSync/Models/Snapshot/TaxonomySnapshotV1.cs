using System.Collections.Generic;

namespace UrdabrumSync.Models.Snapshot
{
    public class TaxonomySnapshotV1
    {
        public Dictionary<string, string> Tags { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Categories { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Genres { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Features { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Series { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Developers { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Publishers { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Regions { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Platforms { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> CompletionStatuses { get; set; } = new Dictionary<string, string>();
    }
}
