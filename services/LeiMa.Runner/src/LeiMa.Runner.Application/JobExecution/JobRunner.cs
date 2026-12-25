using LeiMa.Common;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Application.JobExecution;

/// <summary>
/// Runs a claimed job (ADR 0004): its tasks one after another in position order, then saves the result of the job.
/// The log has job ids, statuses and error codes only.
/// </summary>
public sealed partial class JobRunner
{
    /// <summary>Where the job is loaded and saved.</summary>
    private readonly IJobRepository _jobs;

    /// <summary>Runs one task of the job.</summary>
    private readonly TaskExecutor _tasks;

    /// <summary>The clock that gives the time the job finishes.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Where the runner writes its log entries.</summary>
    private readonly ILogger<JobRunner> _logger;

    /// <summary>Initializes a new instance of the <see cref="JobRunner"/> class.</summary>
    /// <param name="jobs">Where the job is loaded and saved; the same instance the executor uses, so that both see one copy of the job.</param>
    /// <param name="tasks">Runs one task of the job.</param>
    /// <param name="clock">The clock that gives the time the job finishes.</param>
    /// <param name="logger">Where the runner writes its log entries.</param>
    public JobRunner(IJobRepository jobs, TaskExecutor tasks, TimeProvider clock, ILogger<JobRunner> logger)
    {
        _jobs = jobs;
        _tasks = tasks;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Runs a <c>Running</c> job to its end. Tasks that are already finished are not run again, so a job that was partly run continues where it was.
    /// The job fails at its first failed task, and the tasks after it stay <c>Pending</c>; it succeeds when every task succeeded.
    /// </summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="cancellationToken">Cancels the run; the method then throws <see cref="OperationCanceledException"/> and the job stays <c>Running</c>.</param>
    /// <returns>
    /// Success once the job is saved as <c>Succeeded</c> or <c>Failed</c> (a failed job is not an error of this method). Otherwise the error that stopped the run,
    /// with the job left <c>Running</c>: <c>job.not_found</c>, <c>job.invalid_state</c>, or the error of the executor or of the save.
    /// </returns>
    public async Task<Result> RunAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAsync(jobId, cancellationToken);
        if (job is null)
        {
            return Stopped(jobId, Error.NotFound(GetJob.NotFoundCode, "No job has that id."));
        }

        if (job.Status != JobStatus.Running)
        {
            return Stopped(jobId, Error.Conflict(Job.InvalidStateCode, $"The job is {job.Status} and cannot be run."));
        }

        foreach (var task in job.Tasks.OrderBy(task => task.Position))
        {
            var executed = await _tasks.ExecuteAsync(jobId, task.Position, cancellationToken);
            if (executed.IsFailure)
            {
                return Stopped(jobId, executed.Error);
            }

            if (task.Status != JobTaskStatus.Succeeded)
            {
                break;
            }
        }

        var now = _clock.GetUtcNow();
        var finished = job.Tasks.Any(task => task.Status == JobTaskStatus.Failed) ? job.Fail(now) : job.Succeed(now);
        if (finished.IsFailure)
        {
            return Stopped(jobId, finished.Error);
        }

        var saved = await _jobs.SaveChangesAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return Stopped(jobId, saved.Error);
        }

        LogFinished(jobId, job.Status);
        return Result.Success();
    }

    /// <summary>Logs why the run stopped before the job was finished.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="error">The error; only its code is logged.</param>
    /// <returns>The error as a result.</returns>
    private Result Stopped(Guid jobId, Error error)
    {
        LogStopped(jobId, error.Code);
        return error;
    }

    /// <summary>Logs the result of a job.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="status">The status the job ended with.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} finished as {Status}")]
    private partial void LogFinished(Guid jobId, JobStatus status);

    /// <summary>Logs that a job was not run to its end.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="code">The error code.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId} was not run to its end: {Code}")]
    private partial void LogStopped(Guid jobId, string code);
}
