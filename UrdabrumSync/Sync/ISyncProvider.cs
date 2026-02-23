using System.Collections.Generic;

namespace UrdabrumSync.Sync
{
    public interface ISyncProvider
    {
        string ProviderId { get; }
        SyncProviderHealth CheckHealth();
        IReadOnlyList<RemoteFileInfo> ListFiles(string relativePath);
        string ReadText(string relativePath);
        void WriteTextAtomic(string relativePath, string content);
        void Delete(string relativePath);
    }
}
