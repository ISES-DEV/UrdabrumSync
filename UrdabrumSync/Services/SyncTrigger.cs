namespace UrdabrumSync.Services
{
    public enum SyncTrigger
    {
        Manual = 0,
        OnStartup = 1,
        OnGameStopped = 2,
        OnLibraryUpdatedDebounced = 3
    }
}
