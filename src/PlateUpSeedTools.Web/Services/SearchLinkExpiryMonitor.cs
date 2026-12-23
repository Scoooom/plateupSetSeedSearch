using PlateUpSeedTools.Infrastructure.Cache;
using PlateUpSeedTools.Web.Contracts;

namespace PlateUpSeedTools.Web.Services;

/// <summary>
/// Keeps the link tables small: background-search records (/search/live/{jobId}) go after 7 days, cached short links after 90
/// (is.gd gives the same link again if asked, so dropping one costs a single request).
/// </summary>
// The ICacheStore dependencies are only there to force the tables into existence before the first sweep.
public sealed class SearchLinkExpiryMonitor(
    CacheAdmin cacheAdmin, ICacheStore<FinishedSearchLink> _, ICacheStore<ShortLink> __) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            await cacheAdmin.DeleteExpiredFromTableAsync("cache_FinishedSearchLink", TimeSpan.FromDays(7), stoppingToken);
            await cacheAdmin.DeleteExpiredFromTableAsync("cache_ShortLink", TimeSpan.FromDays(90), stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
