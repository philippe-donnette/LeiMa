using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Application.TaskTypes;
using LeiMa.Runner.Domain;
using LeiMa.Runner.Domain.Placeholders;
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

    /// <summary>Tells where the provider of a task type is.</summary>
    private readonly ITaskProvider _taskProvider;

    /// <summary>Calls the provider's task API.</summary>
    private readonly ITaskClient _client;

    /// <summary>The clock that gives the times a task starts and finishes.</summary>
    private readonly TimeProvider _clock;

    /// <summary>How the executor runs a task, such as the largest output it stores.</summary>
    private readonly TaskExecutionOptions _options;

    /// <summary>Where the executor writes its log entries.</summary>
    private readonly ILogger<TaskExecutor> _logger;

    /// <summary>Initializes a new instance of the <see cref="TaskExecutor"/> class.</summary>
    /// <param name="jobs">Where the job is loaded and saved.</param>
    /// <param name="taskProvider">Tells where the provider of a task type is.</param>
    /// <param name="client">Calls the provider's task API.</param>
    /// <param name="clock">The clock that gives the times a task starts and finishes, and times the waits between two status calls.</param>
    /// <param name="options">How the executor runs a task.</param>
    /// <param name="logger">Where the executor writes its log entries.</param>
    public TaskExecutor(IJobRepository jobs, ITaskProvider taskProvider, ITaskClient client, TimeProvider clock, TaskExecutionOptions options, ILogger<TaskExecutor> logger)
    {
        _jobs = jobs;
        _taskProvider = taskProvider;
        _client = client;
        _clock = clock;
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Executes one task of a job. A task that is <c>Pending</c> is started on the provider and followed until the provider says it is finished;
    /// a task that is <c>Running</c> is resumed (a restart interrupted it); a task in any other status is left alone. What happened to the task is in its status: a task that fails is not an error of this method.
    /// </summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The 1-based position of the task in the job.</param>
    /// <param name="cancellationToken">
    /// Cancels the execution. Cancelling is not a failure of the task: the method throws <see cref="OperationCanceledException"/> and the task is left as it was last saved
    /// (<c>Running</c>, with its execution id once the provider gave one), so that the next worker resumes it.
    /// </param>
    /// <returns>Success, or the not-found error <c>job.not_found</c> or <c>task.not_found</c> when the job or the task does not exist, or the error of a save that lost against another writer.</returns>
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

        return task.Status switch
        {
            JobTaskStatus.Pending => await StartAsync(job, task, cancellationToken),
            JobTaskStatus.Running => await ResumeAsync(job, task, cancellationToken),
            _ => Result.Success(),
        };
    }

    /// <summary>
    /// Takes over a task that is already <c>Running</c>, because the Runner stopped while it ran: its <c>StartedAt</c> is kept, so the timeout is still counted from the first start.
    /// </summary>
    /// <param name="job">The job of the task.</param>
    /// <param name="task">The running task.</param>
    /// <param name="cancellationToken">Cancels the calls and the saves.</param>
    /// <returns>Success once the task is finished and saved, also when it failed; or the error of a save or of an illegal move.</returns>
    private Task<Result> ResumeAsync(Job job, JobTask task, CancellationToken cancellationToken)
    {
        LogResumed(job.Id, task.Position);
        return ContinueAsync(job, task, cancellationToken);
    }

    /// <summary>
    /// Starts a pending task: it is marked as started and saved first, so that the time is the one the Runner began the task,
    /// then the provider is called with the idempotency key and the correlation id of the task, and the execution id it returns is saved.
    /// A task that cannot run (an unknown type, a failed start call) is failed and saved. An error of the task itself (a move its status does not allow)
    /// or of a save (another writer changed the job) is returned as it is and the task is not failed: the task is then no longer in the state this worker knew, so writing more to it would work against whoever owns it now.
    /// </summary>
    /// <param name="job">The job of the task.</param>
    /// <param name="task">The pending task.</param>
    /// <param name="cancellationToken">Cancels the calls and the saves.</param>
    /// <returns>Success once the task is finished and saved, also when it failed; or the error of a save or of an illegal move.</returns>
    private async Task<Result> StartAsync(Job job, JobTask task, CancellationToken cancellationToken)
    {
        var started = task.Start(_clock.GetUtcNow());
        if (started.IsFailure)
        {
            return started;
        }

        var saved = await _jobs.SaveChangesAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved;
        }

        return await ContinueAsync(job, task, cancellationToken);
    }

    /// <summary>
    /// Carries a <c>Running</c> task on to its end: a task that has an execution id is already on its provider and is only polled;
    /// a task without one is sent to the provider with the same idempotency key, so a start that was lost in a restart does not run twice.
    /// The placeholders in its parameters are resolved for that call; a task whose placeholders cannot be resolved is failed without calling the provider.
    /// </summary>
    /// <param name="job">The job of the task.</param>
    /// <param name="task">The running task.</param>
    /// <param name="cancellationToken">Cancels the calls and the saves.</param>
    /// <returns>Success once the task is finished and saved, also when it failed; or the error of a save or of an illegal move.</returns>
    private async Task<Result> ContinueAsync(Job job, JobTask task, CancellationToken cancellationToken)
    {
        var definition = await _taskProvider.GetAsync(task.TaskType, cancellationToken);
        if (definition.IsFailure)
        {
            return await FailAsync(job, task, definition.Error.Code, definition.Error.Message, cancellationToken);
        }

        if (task.ExecutionId is not null)
        {
            return await PollAsync(job, task, definition.Value, cancellationToken);
        }

        var parameters = ResolveParameters(job, task);
        if (parameters.IsFailure)
        {
            return await FailAsync(job, task, parameters.Error.Code, $"Task {task.Position}: {parameters.Error.Message}", cancellationToken);
        }

        var request = new StartTaskRequest(definition.Value.ActionUrl, parameters.Value, IdempotencyKey.For(task), TaskCorrelationId.For(job.Id, task));
        var call = await _client.StartAsync(request, cancellationToken);
        if (!call.IsSuccess)
        {
            return await FailAsync(job, task, call.Failure!.Code, call.Failure.Message, cancellationToken);
        }

        var stored = task.SetExecutionId(call.Value);
        if (stored.IsFailure)
        {
            return stored;
        }

        LogStarted(job.Id, task.Position);
        var saved = await _jobs.SaveChangesAsync(cancellationToken);
        return saved.IsFailure ? saved : await PollAsync(job, task, definition.Value, cancellationToken);
    }

    /// <summary>
    /// Replaces the placeholders in the parameters of a task with values from the outputs of the earlier tasks of its job that succeeded.
    /// The stored parameters keep the placeholders.
    /// </summary>
    /// <param name="job">The job of the task.</param>
    /// <param name="task">The task whose parameters are resolved.</param>
    /// <returns>The parameters to send, or the failure of the first placeholder that cannot be resolved.</returns>
    private static Result<JsonElement> ResolveParameters(Job job, JobTask task) =>
        PlaceholderResolver.Resolve(
            task.Parameters,
            position => job.Tasks.FirstOrDefault(other => other.Position == position && position < task.Position && other.Status == JobTaskStatus.Succeeded)?.Output);

    /// <summary>
    /// Follows a started task until the provider says it is finished: waits the polling interval of the task type, asks for the status, and stores the output or the error.
    /// A status call that fails with a transient error (provider unavailable) is retried at the next interval; a permanent error fails the task with the code of the call,
    /// and an unknown execution fails it with <c>ExecutionNotFound</c>.
    /// The timeout of the task (its own, or the default of its type) runs from <c>StartedAt</c>, which is saved, so it holds after a restart: once the deadline has passed and the provider
    /// still has not finished (or did not answer), the task fails with <c>TimedOut</c>. A provider that finishes at the deadline still counts, and the timeout is noticed one polling interval late at most.
    /// </summary>
    /// <param name="job">The job of the task.</param>
    /// <param name="task">The running task, with its execution id.</param>
    /// <param name="definition">Where the provider of the task type is and how often to poll it.</param>
    /// <param name="cancellationToken">Cancels the waits, the calls and the saves.</param>
    /// <returns>Success once the task is finished and saved, whether it succeeded or failed; or the error of a save or of an illegal move.</returns>
    private async Task<Result> PollAsync(Job job, JobTask task, TaskTypeDefinition definition, CancellationToken cancellationToken)
    {
        var request = new TaskStatusRequest(definition.StatusUrl(task.ExecutionId!), TaskCorrelationId.For(job.Id, task));
        var deadline = task.StartedAt!.Value + (task.Timeout ?? definition.DefaultTimeout);
        while (true)
        {
            await Task.Delay(definition.PollingInterval, _clock, cancellationToken);
            var call = await _client.GetStatusAsync(request, cancellationToken);
            if (call.Failure is { Kind: not TaskCallFailureKind.Transient } failure)
            {
                var code = failure.Kind == TaskCallFailureKind.NotFound ? TaskFailureCodes.ExecutionNotFound : failure.Code;
                return await FailAsync(job, task, code, failure.Message, cancellationToken);
            }

            if (call.Failure is not null || call.Value.State == ProviderTaskState.Running)
            {
                if (_clock.GetUtcNow() >= deadline)
                {
                    return await FailAsync(job, task, TaskFailureCodes.TimedOut, "The task did not finish within its timeout.", cancellationToken);
                }

                continue;
            }

            var report = call.Value;
            return report.State == ProviderTaskState.Succeeded
                ? await SucceedAsync(job, task, report, cancellationToken)
                : await FailAsync(job, task, report.ErrorCode, report.ErrorMessage, cancellationToken);
        }
    }

    /// <summary>Finishes the task with the output the provider reported and saves it; an output over the limit fails the task instead.</summary>
    /// <param name="job">The job of the task.</param>
    /// <param name="task">The running task.</param>
    /// <param name="report">The report of the provider, in the state <see cref="ProviderTaskState.Succeeded"/>.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success once the task is saved, or the error of the save or of an illegal move.</returns>
    private async Task<Result> SucceedAsync(Job job, JobTask task, TaskStatusReport report, CancellationToken cancellationToken)
    {
        var succeeded = task.Succeed(report.Output, _options.MaxOutputBytes, _clock.GetUtcNow());
        if (succeeded.IsFailure && succeeded.Error.Code != JobTask.OutputTooLargeCode)
        {
            return succeeded;
        }

        if (succeeded.IsFailure)
        {
            LogFailed(job.Id, task.Position, task.ErrorCode!);
        }
        else
        {
            LogSucceeded(job.Id, task.Position);
        }

        return await _jobs.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Fails the task and saves it.</summary>
    /// <param name="job">The job of the task.</param>
    /// <param name="task">The task that failed.</param>
    /// <param name="code">The failure code; a missing one becomes <c>Unknown</c>.</param>
    /// <param name="message">The failure message, without request data.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Success once the failure is saved, or the error of the save or of an illegal move.</returns>
    private async Task<Result> FailAsync(Job job, JobTask task, string? code, string? message, CancellationToken cancellationToken)
    {
        var failed = task.Fail(code, message, _clock.GetUtcNow());
        if (failed.IsFailure)
        {
            return failed;
        }

        LogFailed(job.Id, task.Position, task.ErrorCode!);
        return await _jobs.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Logs that a task could not be executed because it was not found.</summary>
    /// <param name="jobId">The id of the job that was asked for.</param>
    /// <param name="position">The position of the task that was asked for.</param>
    /// <param name="errorCode">The code of the error.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Task {Position} of job {JobId} was not executed: {ErrorCode}")]
    private partial void LogRefused(Guid jobId, int position, string errorCode);

    /// <summary>Logs that a task that was already running is taken over.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The position of the task.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Task {Position} of job {JobId} was already running and is resumed")]
    private partial void LogResumed(Guid jobId, int position);

    /// <summary>Logs that a task was started on its provider.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The position of the task.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Task {Position} of job {JobId} was started on its provider")]
    private partial void LogStarted(Guid jobId, int position);

    /// <summary>Logs that a task finished successfully.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The position of the task.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Task {Position} of job {JobId} succeeded")]
    private partial void LogSucceeded(Guid jobId, int position);

    /// <summary>Logs that a task failed; only its code is logged, never the message, which may come from the provider.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The position of the task.</param>
    /// <param name="errorCode">The failure code stored on the task.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Task {Position} of job {JobId} failed: {ErrorCode}")]
    private partial void LogFailed(Guid jobId, int position, string errorCode);
}
