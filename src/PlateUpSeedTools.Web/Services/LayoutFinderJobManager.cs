using System.Collections.Concurrent;
using System.Diagnostics;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.LayoutMatching;

namespace PlateUpSeedTools.Web.Services;

/// <summary>One running/finished layout-finder search (DEV feature - see LayoutFinderEndpoints).</summary>
public sealed class LayoutFinderJob
{
    private readonly ConcurrentDictionary<int, string?> _typeableSeeds = new();
    private long _lastPolledTicks = DateTime.UtcNow.Ticks;

    public required Guid Id { get; init; }

    public required LayoutMatchRequest Request { get; init; }

    public LayoutMatchState State { get; } = new();

    public CancellationTokenSource Cancellation { get; } = new();

    public Stopwatch Elapsed { get; } = Stopwatch.StartNew();

    /// <summary>running, finished, cancelled, timed-out, abandoned, failed.</summary>
    public string Status { get; set; } = "running";

    public string? Error { get; set; }

    public string? StopReason { get; set; }

    public DateTime LastPolled => new(Interlocked.Read(ref _lastPolledTicks), DateTimeKind.Utc);

    public void Touch() => Interlocked.Exchange(ref _lastPolledTicks, DateTime.UtcNow.Ticks);

    /// <summary>A seed string a player can type for this hash - computed once per result, then cached.</summary>
    public string? TypeableSeed(int intValue) => _typeableSeeds.GetOrAdd(intValue, LayoutMatchSearcher.TypeableSeedFor);
}

/// <summary>
/// Runs layout-finder searches in the background. Like the card search, the page's status poll is
/// the heartbeat: a job nobody has polled for a while is cancelled (tab closed). Each job also has
/// a hard time limit, and only a couple may run at once - each one uses every CPU core.
/// </summary>
public sealed class LayoutFinderJobManager(GameDataRepository repo, ILogger<LayoutFinderJobManager> logger)
{
    public const int MaxConcurrentJobs = 2;
    public const int MaxMinutes = 30;

    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan KeepFinishedFor = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<Guid, LayoutFinderJob> _jobs = new();

    public LayoutFinderJob? Get(Guid id) => _jobs.TryGetValue(id, out var job) ? job : null;

    /// <summary>Starts a search, or returns an error message (too many running, bad request).</summary>
    public (LayoutFinderJob? Job, string? Error) Start(LayoutMatchRequest request, int maxMinutes)
    {
        if (_jobs.Values.Count(j => j.Status == "running") >= MaxConcurrentJobs)
        {
            return (null, "Too many layout searches are already running - try again in a few minutes.");
        }

        var job = new LayoutFinderJob { Id = Guid.NewGuid(), Request = request };
        job.Cancellation.CancelAfter(TimeSpan.FromMinutes(Math.Clamp(maxMinutes, 1, MaxMinutes)));
        _jobs[job.Id] = job;

        _ = Task.Run(() =>
        {
            try
            {
                LayoutMatchSearcher.Search(repo, request, job.State, job.Cancellation.Token);
                if (job.Status == "running")
                {
                    if (!job.Cancellation.IsCancellationRequested)
                    {
                        job.Status = "finished";
                    }
                    else
                    {
                        job.Status = job.StopReason ?? "timed-out";
                    }
                }
            }
            catch (ArgumentException e)
            {
                job.Status = "failed";
                job.Error = e.Message;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Layout finder job {JobId} failed", job.Id);
                job.Status = "failed";
                job.Error = "The search failed unexpectedly.";
            }
            finally
            {
                job.Elapsed.Stop();
            }
        });

        return (job, null);
    }

    public void Cancel(LayoutFinderJob job, string reason)
    {
        job.StopReason = reason;
        job.Cancellation.Cancel();
    }

    /// <summary>Cancels jobs nobody is watching any more and forgets old finished ones.</summary>
    public void Sweep()
    {
        var now = DateTime.UtcNow;
        foreach (var job in _jobs.Values)
        {
            if (job.Status == "running" && now - job.LastPolled > HeartbeatTimeout)
            {
                Cancel(job, "abandoned");
            }
            else if (job.Status != "running" && now - job.LastPolled > KeepFinishedFor)
            {
                _jobs.TryRemove(job.Id, out _);
                job.Cancellation.Dispose();
            }
        }
    }
}

public sealed class LayoutFinderSweeper(LayoutFinderJobManager jobs) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            jobs.Sweep();
        }
    }
}
