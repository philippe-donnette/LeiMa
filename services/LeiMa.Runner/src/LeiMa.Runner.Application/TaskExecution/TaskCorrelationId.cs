namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>
/// The <c>X-Correlation-Id</c> the Runner sends with a call to a provider: <c>&lt;jobId&gt;-&lt;position&gt;</c>.
/// It is the same for every call of one task (start, each status call, a retry, a resume), so a provider's logs and the Runner's logs can be matched for that task,
/// and different for every task of a job, so two tasks of one job are not confused. The job id alone is in every log entry of the executor, so all tasks of a job are still easy to find.
/// The value follows the rules of the shared correlation middleware: at most 64 characters, made of letters, digits and <c>-</c>.
/// </summary>
public static class TaskCorrelationId
{
    /// <summary>Builds the correlation id of a task.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The 1-based position of the task in the job.</param>
    /// <returns>The correlation id, for example <c>0198a2f0-4b1c-7d3e-9a10-5c2f6e8b1a44-2</c>.</returns>
    public static string For(Guid jobId, int position) => $"{jobId}-{position}";
}
