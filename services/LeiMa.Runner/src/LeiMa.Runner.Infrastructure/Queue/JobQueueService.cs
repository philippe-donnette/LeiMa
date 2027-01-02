using LeiMa.Runner.Application.JobExecution;
using LeiMa.Runner.Application.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Infrastructure.Queue;

/// <summary>
/// Runs queued jobs in the background (ADR 0004): claims one while there is a free slot, runs it in a scope of its own, and waits when the queue is empty.
/// Nothing that goes wrong with one claim or one job stops it. The log has job ids and exception types only, never the text of an exception.
/// </summary>
internal sealed partial class JobQueueService : BackgroundService
{
    /// <summary>Makes a scope for each claim and each job.</summary>
    private readonly IServiceScopeFactory _scopes;

    /// <summary>How many jobs to run at once and how long to wait for new ones.</summary>
    private readonly JobQueueOptions _options;

    /// <summary>The clock that times the waits.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Where the service writes its log entries.</summary>
    private readonly ILogger<JobQueueService> _logger;

    /// <summary>Initializes a new instance of the <see cref="JobQueueService"/> class.</summary>
    /// <param name="scopes">Makes a scope for each claim and each job.</param>
    /// <param name="options">How many jobs to run at once and how long to wait for new ones.</param>
    /// <param name="clock">The clock that times the waits.</param>
    /// <param name="logger">Where the service writes its log entries.</param>
    public JobQueueService(IServiceScopeFactory scopes, JobQueueOptions options, TimeProvider clock, ILogger<JobQueueService> logger)
    {
        _scopes = scopes;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Claims and runs jobs until the host stops; then claims nothing more and waits for the running jobs to stop.</summary>
    /// <param name="stoppingToken">Cancelled when the host stops; it also cancels the running jobs.</param>
    /// <returns>A task that completes when every job this instance runs has stopped.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.RunJobs)
        {
            LogDisabled();
            return;
        }

        LogStarted(_options.MaxConcurrentJobs);
        var running = new List<Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                running.RemoveAll(job => job.IsCompleted);
                if (running.Count >= _options.MaxConcurrentJobs)
                {
                    await Task.WhenAny(running).WaitAsync(stoppingToken);
                }
                else if (await ClaimAsync(stoppingToken) is { } jobId)
                {
                    running.Add(Task.Run(() => RunAsync(jobId, stoppingToken), CancellationToken.None));
                }
                else
                {
                    await Task.Delay(_options.PollInterval, _clock, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping: nothing more is claimed.
        }

        await Task.WhenAll(running);
    }

    /// <summary>Claims the next job; a claim that fails (the database is down, say) counts as an empty queue, so it is tried again later.</summary>
    /// <param name="cancellationToken">Cancels the claim.</param>
    /// <returns>The id of the claimed job, or <c>null</c>.</returns>
    private async Task<Guid?> ClaimAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IJobQueue>().ClaimNextAsync(_options.LeaseDuration, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogClaimFailed(exception.GetType().Name);
            return null;
        }
    }

    /// <summary>Runs one claimed job. It never throws, so one job cannot stop the others; a job that did not finish stays <c>Running</c>.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="cancellationToken">Cancels the job when the host stops.</param>
    /// <returns>A task that completes when the job has stopped.</returns>
    private async Task RunAsync(Guid jobId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<JobRunner>().RunAsync(jobId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogInterrupted(jobId);
        }
        catch (Exception exception)
        {
            LogJobFailed(jobId, exception.GetType().Name);
        }
    }

    /// <summary>Logs that the instance runs jobs.</summary>
    /// <param name="maxConcurrentJobs">How many at once.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Running queued jobs, at most {MaxConcurrentJobs} at once")]
    private partial void LogStarted(int maxConcurrentJobs);

    /// <summary>Logs that the instance does not run jobs.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Running jobs is turned off")]
    private partial void LogDisabled();

    /// <summary>Logs a claim that failed.</summary>
    /// <param name="exceptionType">The type of the exception.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Claiming a job failed with {ExceptionType}")]
    private partial void LogClaimFailed(string exceptionType);

    /// <summary>Logs a job that an exception stopped.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="exceptionType">The type of the exception.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId} stopped with {ExceptionType} and stays Running")]
    private partial void LogJobFailed(Guid jobId, string exceptionType);

    /// <summary>Logs a job that the shutdown of the host interrupted.</summary>
    /// <param name="jobId">The id of the job.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} was interrupted by the shutdown and stays Running")]
    private partial void LogInterrupted(Guid jobId);
}
