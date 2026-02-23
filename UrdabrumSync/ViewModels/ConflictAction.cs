namespace UrdabrumSync.ViewModels
{
    public enum ConflictAction
    {
        KeepLocal = 0,
        KeepRemote = 1,
        UseNewest = 2,
        DecideLater = 3,
        ApplyToAllSimilar = 4
    }
}
