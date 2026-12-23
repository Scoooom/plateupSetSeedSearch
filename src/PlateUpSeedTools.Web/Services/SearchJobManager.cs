using System.Collections.Concurrent;
using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Infrastructure.Cache;
using PlateUpSeedTools.Web.Contracts;

namespace PlateUpSeedTools.Web.Services;

public enum SearchJobStatus
{
    Queued,
    Running,
    Completed,
    Cancelled,
    Error,
}

public sealed class SearchJob
{
    public required string Id { get; init; }
    public volatile SearchJobStatus Status = SearchJobStatus.Queued;
    private long _checkedCount;
    public long CheckedCount => Interlocked.Read(ref _checkedCount);
    public void SetCheckedCount(long value) => Interlocked.Exchange(ref _checkedCount, value);
    public required long TotalToCheck { get; init; }
    public readonly ConcurrentQueue<SearchMatchDto> Matches = new();
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Error { get; set; }
    public volatile bool MatchCapReached;
    public required CancellationTokenSource Cts { get; init; }

    // The job's own original web-layer request, kept so a background job can build its own results link.
    public required SearchStartRequest OriginalRequest { get; init; }

    // Where the visitor reached this site (the browser's Origin header), for shortening a full URL.
    public string? SiteOrigin { get; init; }

    // Filled once a background job finishes.
    public FinishedSearchLink? FinishedLink { get; set; }

    public bool PushSent { get; set; }

    // Null unless this job opted into notify-mode's heartbeat immunity + hard deadline - see
    // StartSearch/SweepAbandonedJobs/RunAsync.
    public DateTimeOffset? DeadlineUtc { get; init; }

    // True when this Completed job actually stopped because it hit DeadlineUtc rather than
    // exhausting its search space or being explicitly cancelled - see RunAsync's two
    // OperationCanceledException handlers. Surfaced as Completed (not a new status), same
    // "stopped early, still a success" convention as MatchCapReached.
    public volatile bool TimedOut;

    public required bool NotifyOnCompletion { get; init; }

    // Set post-construction once the client's separate POST /api/search/{jobId}/push-subscription
    // call lands - necessarily after StartSearch already returned a jobId, since subscribing
    // requires a service-worker-ready + Notification-permission round-trip the browser can't do
    // synchronously within the original POST /api/search request.
    public PushSubscriptionDto? PushSubscription { get; set; }

    // Populated once the search finishes: representative match seed -> the other seed strings that
    // hash to the same value (identical game). Empty during the run - GetStatus/ShareSearchResult
    // fold this into the SearchMatchDto list at read time. See SeedSearchResult.EquivalentSeeds.
    public IReadOnlyDictionary<string, SeedEquivalents> Equivalents { get; set; } =
        new Dictionary<string, SeedEquivalents>();

    // Updated on every client status poll (SearchEndpoints.GetStatus) - this doubles as the
    // "browser is still watching this job" heartbeat SearchJobHeartbeatMonitor relies on to reap
    // jobs whose tab went away (closed/crashed/lost network) without ever telling the server.
    // Notify-enabled jobs are immune to this - see SweepAbandonedJobs - so for them this is purely
    // informational.
    private long _lastHeartbeatTicks;
    public DateTimeOffset LastHeartbeatUtc => new(Interlocked.Read(ref _lastHeartbeatTicks), TimeSpan.Zero);
    public void Touch() => Interlocked.Exchange(ref _lastHeartbeatTicks, DateTimeOffset.UtcNow.Ticks);
}

/// <summary>
/// Runs seed-search jobs (see PlateUpSeedTools.Engine.Cards.SeedSearcher) as cancellable background
/// work the browser polls for progress, instead of blocking an HTTP request for the (potentially
/// very long) duration of a search.
///
/// This is NOT a single-global-job lock. The tool's target is a publicly accessible,
/// multi-visitor site (currently in single-user development, but that's a development-stage fact,
/// not the design target) - a handful of visitors (~5-7 at a realistic peak) could plausibly start
/// searches around the same time, and a single global job would either reject everyone but the
/// first visitor or force them to share one job. Instead this runs a bounded worker pool: up to
/// <see cref="MaxConcurrentSearchJobs"/> jobs actually execute their Parallel.For at once (gated by
/// <see cref="_slots"/>), with each running job's own degree of parallelism capped so that the
/// *combined* CPU use of every simultaneously-running job stays roughly bounded to one core's
/// worth of headroom below the machine's total core count - keeping the rest of the site (layout
/// previews, health checks) responsive under load rather than every job independently trying to
/// claim every core. Extra requests beyond the pool size queue (Status = Queued) rather than being
/// rejected.
/// </summary>
public sealed class SearchJobManager
{
    private static readonly TimeSpan JobRetention = TimeSpan.FromMinutes(30);

    private readonly GameDataRepository _repo;
    private readonly ICacheStore<FinishedSearchLink> _links;
    private readonly UrlShortener _shortener;
    private readonly PushNotificationSender _pushSender;
    private readonly ILogger<SearchJobManager> _logger;
    private readonly int _maxDegreeOfParallelismPerJob;
    private readonly SemaphoreSlim _slots;
    private readonly ConcurrentDictionary<string, SearchJob> _jobs = new();

    public int MaxConcurrentSearchJobs { get; }

    // Hard wall-clock cap for a notify-enabled job (see StartSearch/RunAsync) - the user's own
    // framing: decoupling heartbeat-abandonment cancellation is only safe in exchange for an
    // absolute ceiling on how long a headless (nobody polling) job can run. Regular jobs are
    // unaffected - they keep today's no-cap-but-heartbeat-gated behavior.
    public TimeSpan MaxJobDuration { get; }

    public SearchJobManager(
        GameDataRepository repo,
        IConfiguration configuration,
        ICacheStore<FinishedSearchLink> links,
        UrlShortener shortener,
        PushNotificationSender pushSender,
        ILogger<SearchJobManager> logger)
    {
        _repo = repo;
        _links = links;
        _shortener = shortener;
        _pushSender = pushSender;
        _logger = logger;
        MaxConcurrentSearchJobs = configuration.GetValue<int?>("Search:MaxConcurrentJobs")
            ?? Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        _maxDegreeOfParallelismPerJob = Math.Max(1, Environment.ProcessorCount / MaxConcurrentSearchJobs);
        _slots = new SemaphoreSlim(MaxConcurrentSearchJobs, MaxConcurrentSearchJobs);
        MaxJobDuration = TimeSpan.FromSeconds(configuration.GetValue<int?>("Search:MaxJobDurationSeconds") ?? 7200);
    }

    public SearchJob StartSearch(SeedSearchRequest request, long matchCap, SearchStartRequest originalRequest, string? siteOrigin)
    {
        EvictOldJobs();

        // Only takes effect if the client actually attached a push subscription afterward AND the
        // server has WebPush:* configured - defense in depth against a stale/bypassed client
        // silently getting heartbeat immunity with no way to ever be notified (see
        // PushNotificationSender.IsConfigured). Checked here (not just client-side) because this
        // is also what gates DeadlineUtc and the results link.
        var notifyEnabled = originalRequest.NotifyOnCompletion == true && _pushSender.IsConfigured;

        var job = new SearchJob
        {
            Id = Guid.NewGuid().ToString("N"),
            TotalToCheck = request.TotalToCheck,
            StartedAt = DateTimeOffset.UtcNow,
            Cts = new CancellationTokenSource(),
            OriginalRequest = originalRequest,
            NotifyOnCompletion = notifyEnabled,
            SiteOrigin = siteOrigin,
            DeadlineUtc = notifyEnabled ? DateTimeOffset.UtcNow + MaxJobDuration : null,
        };
        // Baseline the heartbeat at creation, not just on first poll - otherwise a sweep tick that
        // lands before the browser's first GET /api/search/{jobId} would see a "stale" heartbeat
        // (default DateTimeOffset) and immediately cancel a job nobody has abandoned yet.
        job.Touch();
        _jobs[job.Id] = job;
        if (notifyEnabled)
        {
            job.Cts.CancelAfter(MaxJobDuration);
        }

        // Task.Run is required here, not just calling RunAsync directly: when a semaphore slot is
        // immediately available, SemaphoreSlim.WaitAsync completes synchronously, so everything
        // after it - including the CPU-bound SeedSearcher.Search call - would otherwise run inline
        // on the calling (ASP.NET request) thread with no async boundary in between, blocking the
        // HTTP response for the entire search instead of returning the job immediately. Confirmed
        // by hand: without Task.Run here, POST /api/search itself hangs until a large search
        // finishes rather than returning right away.
        _ = Task.Run(() => RunAsync(job, request, matchCap));
        return job;
    }

    public bool TryGetJob(string id, out SearchJob job) => _jobs.TryGetValue(id, out job!);

    public bool TryCancel(string id)
    {
        if (!_jobs.TryGetValue(id, out var job))
        {
            return false;
        }

        job.Cts.Cancel();
        return true;
    }

    /// <summary>
    /// Called periodically by <see cref="SearchJobHeartbeatMonitor"/>. Cancels any still-running/
    /// queued job whose owning browser tab has stopped polling <c>GET /api/search/{jobId}</c> (tab
    /// closed, crashed, or lost network - see SearchJob.Touch's doc comment) for longer than
    /// <paramref name="heartbeatTimeout"/>, then runs the existing finished-job eviction so it's no
    /// longer dependent on someone else starting a new search to ever run.
    /// </summary>
    public void SweepAbandonedJobs(TimeSpan heartbeatTimeout)
    {
        var cutoff = DateTimeOffset.UtcNow - heartbeatTimeout;
        foreach (var job in _jobs.Values)
        {
            // A notify-enabled job is immune to heartbeat-abandonment cancellation by design - that's
            // the whole point of the feature (keep running if the tab closes). It's bounded instead
            // by its own DeadlineUtc, enforced via job.Cts.CancelAfter at creation time (see
            // StartSearch), not by this sweep.
            if (job.Status is SearchJobStatus.Queued or SearchJobStatus.Running
                && !job.NotifyOnCompletion
                && job.LastHeartbeatUtc < cutoff)
            {
                job.Cts.Cancel();
            }
        }

        EvictOldJobs();
    }

    private async Task RunAsync(SearchJob job, SeedSearchRequest request, long matchCap)
    {
        try
        {
            // Waiting here (rather than before the job is created/returned) is what lets the
            // browser see Status == Queued and a "waiting for a free slot" message instead of the
            // request itself blocking or failing while other visitors' searches occupy the pool.
            await _slots.WaitAsync(job.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            MarkCancelledOrTimedOut(job);
            job.FinishedAt = DateTimeOffset.UtcNow;
            await FinalizeTerminalJobAsync(job);
            return;
        }

        try
        {
            job.Status = SearchJobStatus.Running;
            var result = SeedSearcher.Search(
                _repo,
                request,
                _maxDegreeOfParallelismPerJob,
                matchCap,
                onMatch: (seed, otFriendly) =>
                {
                    // Computed for every match regardless of whether the search was size-filtered,
                    // same "always tag" convention as otFriendly above - see SearchMatchDto.MapSize.
                    var mapSize = !string.IsNullOrEmpty(request.SettingSlug) &&
                                  SeedSearcher.TryResolveMapSize(_repo, new Seed(seed), request.SettingSlug, out var size)
                        ? size.ToString()
                        : null;
                    job.Matches.Enqueue(new SearchMatchDto(seed, otFriendly, MapSize: mapSize));
                },
                onProgress: job.SetCheckedCount,
                cancellationToken: job.Cts.Token);

            job.MatchCapReached = result.MatchCapReached;
            job.Equivalents = result.EquivalentSeeds;
            job.Status = SearchJobStatus.Completed;
        }
        catch (OperationCanceledException)
        {
            MarkCancelledOrTimedOut(job);
        }
        catch (Exception ex)
        {
            job.Status = SearchJobStatus.Error;
            job.Error = ex.Message;
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.UtcNow;
            _slots.Release();
        }

        await FinalizeTerminalJobAsync(job);
    }

    // Both OperationCanceledException sites above throw via the same job.Cts.Token, so "hit the
    // notify-mode hard deadline" (job.Cts.CancelAfter, set in StartSearch) is told apart from an
    // explicit user Cancel (SearchJobManager.TryCancel) purely by whether the deadline has actually
    // passed - heartbeat-timeout cancel can't reach a notify job at all (see SweepAbandonedJobs'
    // NotifyOnCompletion guard), so there's no third cause to distinguish here. Surfaced as
    // Completed + TimedOut (not a new status), same "stopped early, still a success" convention as
    // MatchCapReached - see SearchJob.TimedOut's doc comment.
    private static void MarkCancelledOrTimedOut(SearchJob job)
    {
        if (job.DeadlineUtc is { } deadline && DateTimeOffset.UtcNow >= deadline)
        {
            job.TimedOut = true;
            job.Status = SearchJobStatus.Completed;
        }
        else
        {
            job.Status = SearchJobStatus.Cancelled;
        }
    }

    /// <summary>
    /// A notify-enabled job's terminal side effects: build the link carrying its results, shorten it, leave a temporary record
    /// for the /search/live/ link, and send the completion push. A no-op for a regular job. Best-effort: a failure is logged
    /// and never affects the job's status.
    /// </summary>
    private async Task FinalizeTerminalJobAsync(SearchJob job)
    {
        // An error run has nothing to link to; it expires with the job itself.
        if (!job.NotifyOnCompletion || job.Status is not (SearchJobStatus.Completed or SearchJobStatus.Cancelled))
        {
            return;
        }

        try
        {
            var path = LinkCodec.SearchPath(
                job.OriginalRequest, SearchResultProjection.WithEquivalents(job), job.TotalToCheck, job.CheckedCount,
                job.MatchCapReached, job.TimedOut);
            var shortUrl = job.SiteOrigin is { } origin ? await _shortener.ShortenAsync(origin + path) : null;
            job.FinishedLink = new FinishedSearchLink(shortUrl ?? path);
            await _links.SetAsync(job.Id, job.FinishedLink);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to make the link for search job {JobId}.", job.Id);
        }

        // Not for Cancelled: the user stopped it themselves and is presumably still there.
        if (job.Status == SearchJobStatus.Completed && job.PushSubscription is { } subscription)
        {
            job.PushSent = true;
            await SendCompletionPushAsync(job, subscription);
        }
    }

    private async Task SendCompletionPushAsync(SearchJob job, PushSubscriptionDto subscription)
    {
        var body = job.TimedOut
            ? $"Stopped after the 2-hour time limit - {job.Matches.Count} match(es) found."
            : $"Done - {job.Matches.Count} match(es) found.";

        try
        {
            await _pushSender.SendCompletionPushAsync(
                job.Id, subscription, "Seed search finished", body, job.FinishedLink?.Url ?? $"/search/live/{job.Id}", CancellationToken.None);
        }
        catch (Exception ex)
        {
            // PushNotificationSender already swallows WebPushException internally - this is a
            // defensive backstop against anything else going wrong, same rationale as the
            // cache-persist try/catch above.
            _logger.LogWarning(ex, "Failed to send completion push for search job {JobId}.", job.Id);
        }
    }

    /// <summary>
    /// Backs POST /api/search/{jobId}/push-subscription. Returns false if the job doesn't exist or
    /// never opted into notify-mode (a client can't retroactively attach a subscription to a
    /// regular job). If the job has ALREADY reached Completed by the time this lands (e.g. a
    /// near-instant match beating the service-worker/permission round-trip), sends the completion
    /// push immediately rather than relying on RunAsync's own FinalizeTerminalJobAsync call, which
    /// already ran with PushSubscription still null.
    /// </summary>
    public bool TryRegisterPushSubscription(string jobId, PushSubscriptionDto subscription)
    {
        if (!_jobs.TryGetValue(jobId, out var job) || !job.NotifyOnCompletion)
        {
            return false;
        }

        job.PushSubscription = subscription;

        // FinishedLink means the finalizer is past (or about to pass) its own send; don't send twice.
        if (job.Status == SearchJobStatus.Completed && job.FinishedLink is not null && !job.PushSent)
        {
            job.PushSent = true;
            _ = Task.Run(() => SendCompletionPushAsync(job, subscription));
        }

        return true;
    }

    private void EvictOldJobs()
    {
        var cutoff = DateTimeOffset.UtcNow - JobRetention;
        foreach (var (id, job) in _jobs)
        {
            if (job.FinishedAt is { } finishedAt && finishedAt < cutoff)
            {
                _jobs.TryRemove(id, out _);
            }
        }
    }
}
