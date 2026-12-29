namespace AnimeDesk;

public sealed partial class Store
{
    // A backup can come from a different PC. Re-enable the optional services
    // explicitly here, even when they were enabled by the old profile.
    static partial void ResetRestoredNetwork(Settings settings)
    {
        settings.AutoMetadata = settings.AutoCalendar = settings.AutoDiscovery = false;
        settings.ImportMetadata = false;
        settings.ImportPauseUntil = default;
        settings.BangumiRetryUntil = default;
        settings.NotifyAiring = settings.NotifyFinale = settings.NotifyLocal = false;
        settings.ProxyMode = "系统";
        settings.ProxyEndpoint = "";
    }
}
