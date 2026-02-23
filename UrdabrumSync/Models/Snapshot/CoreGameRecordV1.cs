using System;
using System.Collections.Generic;

namespace UrdabrumSync.Models.Snapshot
{
    public class CoreGameRecordV1
    {
        public string CanonicalGameKey { get; set; }
        public Guid PlayniteId { get; set; }
        public Guid? SourceId { get; set; }
        public string GameId { get; set; }
        public string Name { get; set; }
        public string SortingName { get; set; }
        public string Description { get; set; }
        public string Notes { get; set; }
        public string Version { get; set; }
        public string ReleaseDate { get; set; }
        public string IconRef { get; set; }
        public string CoverImageRef { get; set; }
        public string BackgroundImageRef { get; set; }
        public string IconFullPayloadPath { get; set; }
        public string CoverFullPayloadPath { get; set; }
        public string BackgroundFullPayloadPath { get; set; }
        public ulong Playtime { get; set; }
        public ulong PlayCount { get; set; }
        public DateTime? LastActivity { get; set; }
        public Guid CompletionStatusId { get; set; }
        public int? UserScore { get; set; }
        public bool Favorite { get; set; }
        public bool Hidden { get; set; }
        public List<Guid> TagIds { get; set; } = new List<Guid>();
        public List<Guid> CategoryIds { get; set; } = new List<Guid>();
        public List<Guid> GenreIds { get; set; } = new List<Guid>();
        public List<Guid> FeatureIds { get; set; } = new List<Guid>();
        public List<Guid> SeriesIds { get; set; } = new List<Guid>();
        public List<Guid> DeveloperIds { get; set; } = new List<Guid>();
        public List<Guid> PublisherIds { get; set; } = new List<Guid>();
        public List<Guid> RegionIds { get; set; } = new List<Guid>();
        public List<Guid> PlatformIds { get; set; } = new List<Guid>();
        public DateTime UpdatedUtc { get; set; }
        public string RemoteSourceDeviceId { get; set; }
        public string RemoteSourceDeviceName { get; set; }
    }
}
