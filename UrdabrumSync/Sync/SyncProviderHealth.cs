namespace UrdabrumSync.Sync
{
    public class SyncProviderHealth
    {
        public bool IsHealthy { get; set; }
        public string Message { get; set; }

        public static SyncProviderHealth Ok(string message = "OK")
        {
            return new SyncProviderHealth
            {
                IsHealthy = true,
                Message = message
            };
        }

        public static SyncProviderHealth Failed(string message)
        {
            return new SyncProviderHealth
            {
                IsHealthy = false,
                Message = message
            };
        }
    }
}
