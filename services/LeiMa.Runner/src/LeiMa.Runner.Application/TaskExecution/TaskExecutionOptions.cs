using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>How the executor runs a task (ADR 0004). The Api reads the values from configuration (#150). Polling uses the fixed interval of the task type; backing it off is a later refinement.</summary>
public sealed record TaskExecutionOptions
{
    /// <summary>Initializes a new instance of the <see cref="TaskExecutionOptions"/> class.</summary>
    /// <param name="maxOutputBytes">The largest output to store, in bytes of JSON text; at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is out of range.</exception>
    public TaskExecutionOptions(int maxOutputBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOutputBytes, 1);
        MaxOutputBytes = maxOutputBytes;
    }

    /// <summary>Gets the options to use when nothing is configured: a 1 MB output.</summary>
    public static TaskExecutionOptions Default { get; } = new(JobTask.DefaultMaxOutputBytes);

    /// <summary>Gets the largest output to store, in bytes of JSON text.</summary>
    public int MaxOutputBytes { get; }
}
