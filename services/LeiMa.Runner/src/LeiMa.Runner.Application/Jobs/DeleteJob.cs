using LeiMa.Common;
using LeiMa.Runner.Application.Repository;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>
/// Deletes a job. A soft delete marks it with the deletion time and hides it from normal queries, but it stays in the database;
/// a hard delete removes the job and its tasks for good, and is only allowed once the job has been soft deleted.
/// A <c>Queued</c> or <c>Running</c> job cannot be deleted (ADR 0004). The log has job ids and error codes only.
/// </summary>
public sealed partial class DeleteJob
{
    /// <summary>The error code for a <c>hard</c> value that is not <c>true</c> or <c>false</c>.</summary>
    public const string HardInvalidCode = "query.hard_invalid";

    /// <summary>The error code for a hard delete of a job that was not soft deleted first.</summary>
    public const string NotSoftDeletedCode = "job.not_soft_deleted";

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

    /// <summary>Deletes the job like <see cref="ExecuteAsync(Guid, bool, CancellationToken)"/>, reading <c>hard</c> from the query string as the client sent it.</summary>
    /// <param name="id">The id of the job.</param>
    /// <param name="hard"><c>true</c> or <c>false</c>, ignoring case and surrounding spaces; missing or blank means <c>false</c>.</param>
    /// <param name="cancellationToken">Cancels the load and the save.</param>
    /// <returns>The result of the delete, or <c>query.hard_invalid</c> if <paramref name="hard"/> is anything else.</returns>
    public Task<Result> ExecuteAsync(Guid id, string? hard, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(hard))
        {
            return ExecuteAsync(id, false, cancellationToken);
        }

        if (!bool.TryParse(hard.Trim(), out var value))
        {
            LogRefused(id, HardInvalidCode);
            return Task.FromResult<Result>(Error.Validation(HardInvalidCode, "hard must be true or false."));
        }

        return ExecuteAsync(id, value, cancellationToken);
    }

    /// <summary>
    /// Deletes the job. A soft delete of a job that is already soft deleted succeeds and changes nothing.
    /// A hard delete removes the job and its tasks, and only works on a job that was soft deleted before.
    /// </summary>
    /// <param name="id">The id of the job.</param>
    /// <param name="hard"><see langword="true"/> to remove the job for good, <see langword="false"/> to soft delete it.</param>
    /// <param name="cancellationToken">Cancels the load and the save.</param>
    /// <returns>
    /// Success; or <c>job.not_found</c>; or <c>job.not_deletable</c> for a queued or running job;
    /// or <c>job.not_soft_deleted</c> for a hard delete of a job that is not soft deleted;
    /// or <c>job.concurrency_conflict</c> if someone changed the job after it was loaded, such as a worker that claimed it.
    /// </returns>
    public async Task<Result> ExecuteAsync(Guid id, bool hard, CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAsync(id, cancellationToken);
        if (job is null)
        {
            LogRefused(id, GetJob.NotFoundCode);
            return Error.NotFound(GetJob.NotFoundCode, "No job has that id.");
        }

        if (hard)
        {
            if (job.DeletedAt is null)
            {
                LogRefused(id, NotSoftDeletedCode);
                return Error.Conflict(NotSoftDeletedCode, "A job is only removed for good after it was deleted. Delete it first, then delete it again with hard=true.");
            }

            _jobs.Remove(job);
        }
        else
        {
            var deleted = job.Delete(_clock.GetUtcNow());
            if (deleted.IsFailure)
            {
                LogRefused(id, deleted.Error.Code);
                return deleted;
            }
        }

        var saved = await _jobs.SaveChangesAsync(cancellationToken);
        if (saved.IsFailure)
        {
            LogRefused(id, saved.Error.Code);
            return saved;
        }

        if (hard)
        {
            LogRemoved(id);
        }
        else
        {
            LogDeleted(id);
        }

        return Result.Success();
    }

    /// <summary>Logs that a job was soft deleted, or was already.</summary>
    /// <param name="jobId">The id of the job.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted job {JobId}")]
    private partial void LogDeleted(Guid jobId);

    /// <summary>Logs that a job and its tasks were removed for good.</summary>
    /// <param name="jobId">The id of the job.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Removed job {JobId} for good")]
    private partial void LogRemoved(Guid jobId);

    /// <summary>Logs that a job was not deleted.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="errorCode">The code of the error that stopped the delete.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} was not deleted: {ErrorCode}")]
    private partial void LogRefused(Guid jobId, string errorCode);
}
