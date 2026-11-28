namespace LeiMa.Runner.Domain;

/// <summary>
/// The size limits a new job must respect. The values come from configuration (<c>Runner:Limits</c> in the Api), so an
/// operator can change them without a new build; the domain only applies them.
/// </summary>
public sealed record JobLimits
{
    /// <summary>Initializes a new instance of the <see cref="JobLimits"/> class.</summary>
    /// <param name="maxTasksPerJob">The largest number of tasks in one job; at least 1.</param>
    /// <param name="maxTaskTimeout">The longest timeout a task may ask for; greater than zero.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit is zero or negative.</exception>
    public JobLimits(int maxTasksPerJob, TimeSpan maxTaskTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTasksPerJob, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxTaskTimeout, TimeSpan.Zero);

        MaxTasksPerJob = maxTasksPerJob;
        MaxTaskTimeout = maxTaskTimeout;
    }

    /// <summary>Gets the limits used when none are configured: 100 tasks per job and 24 hours per task.</summary>
    public static JobLimits Default { get; } = new(100, TimeSpan.FromHours(24));

    /// <summary>Gets the largest number of tasks in one job.</summary>
    public int MaxTasksPerJob { get; }

    /// <summary>Gets the longest timeout a task may ask for.</summary>
    public TimeSpan MaxTaskTimeout { get; }
}
