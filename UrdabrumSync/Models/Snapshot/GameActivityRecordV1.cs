using System;
using System.Collections.Generic;

namespace UrdabrumSync.Models.Snapshot
{
    public class GameActivityRecordV1
    {
        public string CanonicalGameKey { get; set; }
        public string SourceId { get; set; }
        public string GameActionName { get; set; }
        public string ConfigurationName { get; set; }
        public DateTime DateSession { get; set; }
        public int ElapsedSeconds { get; set; }
        public int SessionPlaytime { get; set; }
        public Dictionary<string, int> ItemsDetails { get; set; } = new Dictionary<string, int>();
        public DateTime UpdatedUtc { get; set; }
    }
}
