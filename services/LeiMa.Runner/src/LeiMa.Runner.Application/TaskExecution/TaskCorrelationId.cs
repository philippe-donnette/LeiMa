using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>
/// The <c>X-Correlation-Id</c> the Runner sends with a call to a provider: <c>&lt;jobId&gt;-&lt;position&gt;-&lt;run&gt;</c>.
/// It is the same for every call of one run of a task (start, each status call, a retry, a resume), so a provider's logs and the Runner's logs can be matched for that run,
/// and different for every task of a job and for every run of a task (a restart is new work, like in the <see cref="IdempotencyKey"/>), so two tasks or two attempts are not confused.
/// The job id is in every log entry of the executor, so all tasks of a job are still easy to find.
/// The value follows the rules of the shared correlation middleware: at most 64 characters, made of letters, digits and <c>-</c>.
/// </summary>
public static class TaskCorrelationId
{
    /// <summary>Builds the correlation id of a task for its current run.</summary>
    /// <param name="jobId">The id of the job of the task.</param>
    /// <param name="task">The task that is called.</param>
    /// <returns>The correlation id, for example <c>0198a2f0-4b1c-7d3e-9a10-5c2f6e8b1a44-2-1</c>.</returns>
    public static string For(Guid jobId, JobTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return $"{jobId}-{task.Position}-{task.Run}";
    }
}
