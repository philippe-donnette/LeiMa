using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>
/// The <c>Idempotency-Key</c> the Runner sends with a start call (ADR 0004). It is the same for every retry, resume and takeover of the same piece of work,
/// so a provider that already started the task answers with the same execution instead of starting it again, and it changes when a restart resets the task.
/// </summary>
public static class IdempotencyKey
{
    /// <summary>Builds the key of a task for its current run: <c>&lt;taskId&gt;:&lt;run&gt;</c>.</summary>
    /// <param name="task">The task that is started.</param>
    /// <returns>The key, for example <c>0198a2f0-...:1</c>.</returns>
    public static string For(JobTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return $"{task.Id}:{task.Run}";
    }
}
