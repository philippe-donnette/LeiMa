using System.ComponentModel.DataAnnotations;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Api;

/// <summary>The size limits for new jobs, read from the <c>Runner:Limits</c> configuration section and checked when the service starts.</summary>
public sealed class RunnerLimitsOptions
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string SectionName = "Runner:Limits";

    /// <summary>Gets or sets the largest number of tasks in one job.</summary>
    [Range(1, 1000)]
    public int MaxTasksPerJob { get; set; } = 100;

    /// <summary>Gets or sets the longest timeout a task may ask for, in seconds (at most one week).</summary>
    [Range(1, 604_800)]
    public int MaxTaskTimeoutSeconds { get; set; } = 86_400;

    /// <summary>Gets or sets the largest request body accepted when creating a job, in bytes (1 KB to 100 MB; 1 MB by default).</summary>
    [Range(1_024, 104_857_600)]
    public int MaxRequestBodyBytes { get; set; } = 1_048_576;

    /// <summary>Gets or sets the largest page size a client may ask for when listing jobs.</summary>
    [Range(1, 1000)]
    public int MaxPageSize { get; set; } = 100;

    /// <summary>Turns the configured values into the limits the domain applies.</summary>
    /// <returns>The limits.</returns>
    public JobLimits ToLimits() => new(MaxTasksPerJob, TimeSpan.FromSeconds(MaxTaskTimeoutSeconds));

    /// <summary>Turns the configured values into the paging limits for listing jobs.</summary>
    /// <returns>The limits.</returns>
    public JobListLimits ToJobListLimits() => new(MaxPageSize);
}
