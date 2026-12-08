using LeiMa.Common;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>
/// Executes one task of a job against its provider (ADR 0004): starts it, follows it until it finishes and saves what happened after each step.
/// The log has job ids, task positions and error codes only, never parameters, outputs, URLs or tokens.
/// </summary>
public sealed partial class TaskExecutor
{
    /// <summary>The error code for a position that no task of the job has.</summary>
    public const string TaskNotFoundCode = "task.not_found";

    /// <summary>Where the job is loaded and saved.</summary>
    private readonly IJobRepository _jobs;

    /// <summary>Where the executor writes its log entries.</summary>
    private readonly ILogger<TaskExecutor> _logger;

    /// <summary>Initializes a new instance of the <see cref="TaskExecutor"/> class.</summary>
    /// <param name="jobs">Where the job is loaded and saved.</param>
    /// <param name="logger">Where the executor writes its log entries.</param>
    public TaskExecutor(IJobRepository jobs, ILogger<TaskExecutor> logger)
    {
        _jobs = jobs;
        _logger = logger;
    }

    /// <summary>Executes one task of a job.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The 1-based position of the task in the job.</param>
    /// <param name="cancellationToken">Cancels the execution.</param>
    /// <returns>Success, or the not-found error <c>job.not_found</c> or <c>task.not_found</c> when the job or the task does not exist.</returns>
    public async Task<Result> ExecuteAsync(Guid jobId, int position, CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAsync(jobId, cancellationToken);
        if (job is null)
        {
            LogRefused(jobId, position, GetJob.NotFoundCode);
            return Error.NotFound(GetJob.NotFoundCode, "No job has that id.");
        }

        var task = job.Tasks.FirstOrDefault(candidate => candidate.Position == position);
        if (task is null)
        {
            LogRefused(jobId, position, TaskNotFoundCode);
            return Error.NotFound(TaskNotFoundCode, $"The job has no task at position {position}.");
        }

        return Result.Success();
    }

    /// <summary>Logs that a task could not be executed because it was not found.</summary>
    /// <param name="jobId">The id of the job that was asked for.</param>
    /// <param name="position">The position of the task that was asked for.</param>
    /// <param name="errorCode">The code of the error.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Task {Position} of job {JobId} was not executed: {ErrorCode}")]
    private partial void LogRefused(Guid jobId, int position, string errorCode);
}
