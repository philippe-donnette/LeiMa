using System.ComponentModel.DataAnnotations;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;
using LeiMa.Runner.Infrastructure.Http;

namespace LeiMa.Runner.Api;

/// <summary>How tasks are executed, read from the <c>Runner:Execution</c> configuration section and checked when the service starts (ADR 0004).</summary>
public sealed class RunnerExecutionOptions
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string SectionName = "Runner:Execution";

    /// <summary>Gets or sets the largest output of a task to store, in bytes of JSON text; the client reads answers of at most <see cref="TaskClientRegistration.MaxResponseBytes"/>, so a larger value is useless.</summary>
    [Range(1, TaskClientRegistration.MaxResponseBytes)]
    public int MaxOutputBytes { get; set; } = JobTask.DefaultMaxOutputBytes;

    /// <summary>Gets or sets how many times a call to a provider is retried after the first attempt.</summary>
    [Range(0, TaskClientOptions.MaxRetriesLimit)]
    public int MaxRetries { get; set; } = 2;

    /// <summary>Gets or sets the delay before the first retry in seconds (at most 10 minutes); each further retry waits twice as long, with jitter.</summary>
    [Range(1, 600)]
    public int RetryDelaySeconds { get; set; } = 1;

    /// <summary>Gets or sets how long one attempt of a call may take, in seconds (at most 10 minutes).</summary>
    [Range(1, 600)]
    public int AttemptTimeoutSeconds { get; set; } = 30;

    /// <summary>Turns the configured values into the options of the task executor.</summary>
    /// <returns>The options.</returns>
    public TaskExecutionOptions ToExecutionOptions() => new(MaxOutputBytes);

    /// <summary>Turns the configured values into the retry options of the task client.</summary>
    /// <returns>The options.</returns>
    public TaskClientOptions ToClientOptions() => new(MaxRetries, TimeSpan.FromSeconds(RetryDelaySeconds), TimeSpan.FromSeconds(AttemptTimeoutSeconds));
}
