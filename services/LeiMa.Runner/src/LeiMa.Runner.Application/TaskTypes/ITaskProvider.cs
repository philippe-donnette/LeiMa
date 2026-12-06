using LeiMa.Common;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.TaskTypes;

/// <summary>
/// Resolves a task type to the provider API that runs it (ADR 0003, ADR 0004). The first implementation reads the configuration;
/// the lookup is asynchronous so that a later implementation, such as one that asks a service, does not change the interface.
/// </summary>
public interface ITaskProvider
{
    /// <summary>The code of the <see cref="ErrorType.NotFound"/> error for a task type that is not configured.</summary>
    public const string UnknownTypeCode = "task.type_unknown";

    /// <summary>Builds the error for a task type that is not configured, so that every implementation and caller words it the same way.</summary>
    /// <param name="taskType">The task type that was asked for; only its first <see cref="Job.TaskTypeMaxLength"/> characters go into the message.</param>
    /// <returns>A not-found error with the code <see cref="UnknownTypeCode"/>.</returns>
    public static Error Unknown(string taskType)
    {
        var shown = taskType.Length <= Job.TaskTypeMaxLength ? taskType : taskType[..Job.TaskTypeMaxLength] + "...";
        return Error.NotFound(UnknownTypeCode, $"No task type '{shown}' is configured.");
    }

    /// <summary>Looks a task type up by its name, exactly and case-sensitively.</summary>
    /// <param name="taskType">The name of the task type, as used in a job's tasks.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The definition of the task type, or the error <see cref="UnknownTypeCode"/> if it is not configured.</returns>
    ValueTask<Result<TaskTypeDefinition>> GetAsync(string taskType, CancellationToken cancellationToken);
}
