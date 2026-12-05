using LeiMa.Common;
using LeiMa.Runner.Application.Repository;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>
/// Soft deletes a job: it is marked with the deletion time and hidden from normal queries, but stays in the database.
/// A <c>Queued</c> or <c>Running</c> job cannot be deleted (ADR 0004). The log has job ids and error codes only.
/// </summary>
public sealed partial class DeleteJob
{
    /// <summary>Where the job is loaded and saved.</summary>
    private readonly IJobRepository _jobs;

    /// <summary>The clock that gives the deletion time.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Where the use case writes its log entries.</summary>
    private readonly ILogger<DeleteJob> _logger;

    /// <summary>Initializes a new instance of the <see cref="DeleteJob"/> class.</summary>
    /// <param name="jobs">Where the job is loaded and saved.</param>
    /// <param name="clock">The clock that gives the deletion time.</param>
    /// <param name="logger">Where the use case writes its log entries.</param>
    public DeleteJob(IJobRepository jobs, TimeProvider clock, ILogger<DeleteJob> logger)
    {
        _jobs = jobs;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Soft deletes the job. Deleting a job that is already deleted succeeds and changes nothing.</summary>
    /// <param name="id">The id of the job.</param>
    /// <param name="cancellationToken">Cancels the load and the save.</param>
    /// <returns>
    /// Success; or <c>job.not_found</c>; or <c>job.not_deletable</c> for a queued or running job;
    /// or <c>job.concurrency_conflict</c> if someone changed the job after it was loaded, such as a worker that claimed it.
    /// </returns>
    public async Task<Result> ExecuteAsync(Guid id, CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAsync(id, cancellationToken);
        if (job is null)
        {
            LogRefused(id, GetJob.NotFoundCode);
            return Error.NotFound(GetJob.NotFoundCode, "No job has that id.");
        }

        var deleted = job.Delete(_clock.GetUtcNow());
        if (deleted.IsFailure)
        {
            LogRefused(id, deleted.Error.Code);
            return deleted;
        }

        var saved = await _jobs.SaveChangesAsync(cancellationToken);
        if (saved.IsFailure)
        {
            LogRefused(id, saved.Error.Code);
            return saved;
        }

        LogDeleted(id);
        return Result.Success();
    }

    /// <summary>Logs that a job was soft deleted, or was already.</summary>
    /// <param name="jobId">The id of the job.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted job {JobId}")]
    private partial void LogDeleted(Guid jobId);

    /// <summary>Logs that a job was not deleted.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="errorCode">The code of the error that stopped the delete.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} was not deleted: {ErrorCode}")]
    private partial void LogRefused(Guid jobId, string errorCode);
}
