using System;

namespace UrdabrumSync.Sync
{
    public class RemoteFileInfo
    {
        public string RelativePath { get; set; }
        public long SizeBytes { get; set; }
        public DateTime LastWriteUtc { get; set; }
    }
}
