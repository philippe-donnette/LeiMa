namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>
/// Calls a provider's task API as ADR 0004 defines it: an action call that starts a task and a status call that tells how it is going.
/// The implementation adds the headers (<c>Authorization</c>, <c>Idempotency-Key</c>, <c>X-Correlation-Id</c>) and retries transient failures of a single call itself,
/// so a failure it reports has already been retried; it never throws for a failed call, it returns the failure.
/// </summary>
public interface ITaskClient
{
    /// <summary>Starts a task on the provider.</summary>
    /// <param name="request">The action URL, the parameters and the headers' values.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The <c>executionId</c> the provider returned (also when it is a repeated start with the same idempotency key), or the failure.</returns>
    ValueTask<TaskCallResult<string>> StartAsync(StartTaskRequest request, CancellationToken cancellationToken);

    /// <summary>Asks the provider how an execution is going.</summary>
    /// <param name="request">The status URL of the execution and the correlation id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The report, or the failure; an execution the provider does not know is a failure of the kind <see cref="TaskCallFailureKind.NotFound"/>.</returns>
    ValueTask<TaskCallResult<TaskStatusReport>> GetStatusAsync(TaskStatusRequest request, CancellationToken cancellationToken);
}
