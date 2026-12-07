namespace LeiMa.Runner.Application.TaskTypes;

/// <summary>One configured task type as written in the configuration, before it is checked; <see cref="TaskTypeCatalog"/> turns the entries into definitions.</summary>
/// <param name="Type">The name of the task type, as used in a job's tasks.</param>
/// <param name="ActionUrl">The URL the provider's action endpoint is called on.</param>
/// <param name="StatusUrl">The URL of the status endpoint, with <c>{executionId}</c> where the execution id goes.</param>
/// <param name="PollingIntervalSeconds">The seconds between two status calls to start with; <see cref="TaskTypeCatalog.DefaultPollingIntervalSeconds"/> if missing.</param>
/// <param name="DefaultTimeoutSeconds">The timeout in seconds of a task that has none of its own; <see cref="TaskTypeCatalog.DefaultTimeoutSeconds"/> if missing.</param>
public sealed record TaskTypeEntry(
    string? Type = null,
    string? ActionUrl = null,
    string? StatusUrl = null,
    int? PollingIntervalSeconds = null,
    int? DefaultTimeoutSeconds = null);
