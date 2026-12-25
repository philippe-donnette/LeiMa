using LeiMa.Runner.Application.Queue;
using LeiMa.Runner.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Infrastructure.Persistence;

/// <summary>
/// The PostgreSQL implementation of <see cref="IJobQueue"/>: the queued rows of the <c>jobs</c> table. A claim locks the oldest one with
/// <c>FOR UPDATE SKIP LOCKED</c>, so that a second claimer passes over it and takes the next one instead of waiting.
/// </summary>
internal sealed partial class JobQueue : IJobQueue
{
    /// <summary>The model and change tracker of the current scope; a claim clears the tracker, so it needs a scope of its own.</summary>
    private readonly RunnerDbContext _db;

    /// <summary>The source of the time the job starts.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Where the queue writes its log entries.</summary>
    private readonly ILogger<JobQueue> _logger;

    /// <summary>Initializes a new instance of the <see cref="JobQueue"/> class.</summary>
    /// <param name="db">The database context of the current scope.</param>
    /// <param name="clock">The source of the time the job starts.</param>
    /// <param name="logger">Where the queue writes its log entries.</param>
    public JobQueue(RunnerDbContext db, TimeProvider clock, ILogger<JobQueue> logger)
    {
        _db = db;
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Guid?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        // The retry strategy only allows a transaction that it can run again as a whole.
        var claimed = await _db.Database.CreateExecutionStrategy().ExecuteAsync(ClaimAsync, cancellationToken);
        if (claimed is { } id)
        {
            LogClaimed(id);
        }

        return claimed;
    }

    /// <summary>One attempt of a claim, in its own transaction.</summary>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <returns>The id of the claimed job, or <c>null</c> if no job is waiting.</returns>
    private async Task<Guid?> ClaimAsync(CancellationToken cancellationToken)
    {
        // A failed attempt must not leave its job behind for this one.
        _db.ChangeTracker.Clear();
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        // xmin is a system column, so * does not include it. The query is not composed further, which keeps the lock on the outer statement.
        var jobs = await _db.Jobs
            .FromSql($"""
                SELECT *, xmin FROM jobs
                WHERE "Status" = {nameof(JobStatus.Queued)} AND "DeletedAt" IS NULL
                ORDER BY "CreatedAt", "Id"
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        if (jobs is not [var job])
        {
            return null;
        }

        var started = job.Start(_clock.GetUtcNow());
        if (started.IsFailure)
        {
            throw new InvalidOperationException($"A queued job could not be started: {started.Error.Code}.");
        }

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return job.Id;
    }

    /// <summary>Logs that a job was taken from the queue.</summary>
    /// <param name="jobId">The id of the job.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Claimed job {JobId}")]
    private partial void LogClaimed(Guid jobId);
}
