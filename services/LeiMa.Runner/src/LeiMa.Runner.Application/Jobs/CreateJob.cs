using LeiMa.Common;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>
/// Creates a queued job from a client's request: the domain validates it, then the job is stored.
/// The log never contains the request itself (names and parameters may hold sensitive data), only ids, counts and error codes.
/// </summary>
public sealed partial class CreateJob
{
    /// <summary>Where the new job is stored.</summary>
    private readonly IJobRepository _jobs;

    /// <summary>The size limits a new job must respect, from the configuration.</summary>
    private readonly JobLimits _limits;

    /// <summary>Where the use case writes its log entries.</summary>
    private readonly ILogger<CreateJob> _logger;

    /// <summary>Initializes a new instance of the <see cref="CreateJob"/> class.</summary>
    /// <param name="jobs">Where the new job is stored.</param>
    /// <param name="limits">The size limits a new job must respect.</param>
    /// <param name="logger">Where the use case writes its log entries.</param>
    public CreateJob(IJobRepository jobs, JobLimits limits, ILogger<CreateJob> logger)
    {
        _jobs = jobs;
        _limits = limits;
        _logger = logger;
    }

    /// <summary>Validates the request, then stores the job so it is queued. Nothing is stored when the request is refused.</summary>
    /// <param name="command">What the client sent.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>The created job, or the validation error of the first rule that failed, or the error of the save.</returns>
    public async Task<Result<JobDetails>> ExecuteAsync(CreateJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var definitions = ToDefinitions(command.Tasks);
        if (definitions.IsFailure)
        {
            LogRefused(definitions.Error.Code);
            return definitions.Error;
        }

        var created = Job.Create(command.Name, command.Description, definitions.Value, _limits);
        if (created.IsFailure)
        {
            LogRefused(created.Error.Code);
            return created.Error;
        }

        var job = created.Value;
        _jobs.Add(job);
        var saved = await _jobs.SaveChangesAsync(cancellationToken);
        if (saved.IsFailure)
        {
            LogNotSaved(job.Id, saved.Error.Code);
            return saved.Error;
        }

        LogCreated(job.Id, job.Tasks.Count);
        return JobDetails.From(job);
    }

    /// <summary>Logs that a job was created and queued.</summary>
    /// <param name="jobId">The id of the new job.</param>
    /// <param name="taskCount">The number of tasks in the job.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Created job {JobId} with {TaskCount} tasks")]
    private partial void LogCreated(Guid jobId, int taskCount);

    /// <summary>Logs that a request was refused as invalid; only the error code is logged, never the request.</summary>
    /// <param name="errorCode">The code of the validation error.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Refused a new job: {ErrorCode}")]
    private partial void LogRefused(string errorCode);

    /// <summary>Logs that a valid job could not be stored.</summary>
    /// <param name="jobId">The id the job would have had.</param>
    /// <param name="errorCode">The code of the error returned by the repository.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId} could not be saved: {ErrorCode}")]
    private partial void LogNotSaved(Guid jobId, string errorCode);

    /// <summary>Turns what the client sent into the domain's task definitions.</summary>
    /// <param name="tasks">The tasks of the request; <see langword="null"/> and empty lists are left for the domain to refuse.</param>
    /// <returns>The definitions, or an error for a task that is missing from the list (<c>null</c>).</returns>
    private static Result<IReadOnlyList<TaskDefinition>?> ToDefinitions(IReadOnlyList<CreateTaskCommand?>? tasks)
    {
        if (tasks is null)
        {
            return Result.Success<IReadOnlyList<TaskDefinition>?>(null);
        }

        var definitions = new List<TaskDefinition>(tasks.Count);
        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            if (task is null)
            {
                return Error.Validation("task.required", $"Task {index + 1}: the task is missing (null).");
            }

            TimeSpan? timeout = task.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
            definitions.Add(new TaskDefinition(task.TaskType ?? string.Empty, task.Parameters, timeout));
        }

        return Result.Success<IReadOnlyList<TaskDefinition>?>(definitions);
    }
}
