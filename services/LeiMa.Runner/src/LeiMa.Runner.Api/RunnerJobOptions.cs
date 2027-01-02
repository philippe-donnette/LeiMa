using System.ComponentModel.DataAnnotations;
using LeiMa.Runner.Infrastructure.Queue;

namespace LeiMa.Runner.Api;

/// <summary>How queued jobs are run, read from the <c>Runner</c> configuration section and checked when the service starts (ADR 0004).</summary>
public sealed class RunnerJobOptions
{
    /// <summary>The configuration section the options are read from; its subsections belong to other options.</summary>
    public const string SectionName = "Runner";

    /// <summary>Gets or sets a value indicating whether this instance runs queued jobs. Without it the Api only stores and shows jobs.</summary>
    public bool RunJobs { get; set; } = true;

    /// <summary>Gets or sets how many jobs this instance runs at once.</summary>
    [Range(1, 100)]
    public int MaxConcurrentJobs { get; set; } = 4;

    /// <summary>Gets or sets how long to wait before looking again at an empty queue, in seconds.</summary>
    [Range(1, 60)]
    public int QueuePollSeconds { get; set; } = 5;

    /// <summary>Gets or sets how long a claim on a job holds without being renewed, in seconds (ADR 0007).</summary>
    [Range(5, 3600)]
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>Turns the configured values into the options of the queue.</summary>
    /// <returns>The options.</returns>
    public JobQueueOptions ToQueueOptions() => new(RunJobs, MaxConcurrentJobs, TimeSpan.FromSeconds(QueuePollSeconds), TimeSpan.FromSeconds(LeaseSeconds));
}
