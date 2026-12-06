namespace LeiMa.Runner.Application.TaskTypes;

/// <summary>How a task type is run: where the provider's action and status endpoints are, how often to poll and how long a task may take (ADR 0004).</summary>
public sealed record TaskTypeDefinition
{
    /// <summary>The text in a status URL template that is replaced by the execution id.</summary>
    public const string ExecutionIdPlaceholder = "{executionId}";

    /// <summary>Initializes a new instance of the <see cref="TaskTypeDefinition"/> class.</summary>
    /// <param name="taskType">The name of the task type, as used in a job's tasks.</param>
    /// <param name="actionUrl">The absolute URL the provider's action endpoint is called on to start a task.</param>
    /// <param name="statusUrlTemplate">The absolute URL of the status endpoint, containing <see cref="ExecutionIdPlaceholder"/> where the execution id goes.</param>
    /// <param name="pollingInterval">The time between two status calls to start with; greater than zero.</param>
    /// <param name="defaultTimeout">The timeout of a task of this type that has none of its own; greater than zero.</param>
    /// <exception cref="ArgumentException">The name is blank, a URL is not an absolute http or https URL, or the template lacks the placeholder.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The polling interval or the default timeout is zero or negative.</exception>
    public TaskTypeDefinition(string taskType, Uri actionUrl, string statusUrlTemplate, TimeSpan pollingInterval, TimeSpan defaultTimeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskType);
        ArgumentNullException.ThrowIfNull(actionUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(statusUrlTemplate);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(pollingInterval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(defaultTimeout, TimeSpan.Zero);
        if (!IsHttpUrl(actionUrl))
        {
            throw new ArgumentException("The action URL must be an absolute http or https URL.", nameof(actionUrl));
        }

        if (!statusUrlTemplate.Contains(ExecutionIdPlaceholder, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The status URL template must contain {ExecutionIdPlaceholder}.", nameof(statusUrlTemplate));
        }

        if (!Uri.TryCreate(statusUrlTemplate.Replace(ExecutionIdPlaceholder, "x", StringComparison.Ordinal), UriKind.Absolute, out var sample) || !IsHttpUrl(sample))
        {
            throw new ArgumentException("The status URL template must be an absolute http or https URL.", nameof(statusUrlTemplate));
        }

        TaskType = taskType;
        ActionUrl = actionUrl;
        StatusUrlTemplate = statusUrlTemplate;
        PollingInterval = pollingInterval;
        DefaultTimeout = defaultTimeout;
    }

    /// <summary>Gets the name of the task type.</summary>
    public string TaskType { get; }

    /// <summary>Gets the URL the provider's action endpoint is called on to start a task.</summary>
    public Uri ActionUrl { get; }

    /// <summary>Gets the URL of the status endpoint, with <see cref="ExecutionIdPlaceholder"/> where the execution id goes.</summary>
    public string StatusUrlTemplate { get; }

    /// <summary>Gets the time between two status calls to start with; polling backs off from it (ADR 0004).</summary>
    public TimeSpan PollingInterval { get; }

    /// <summary>Gets the timeout of a task of this type that has none of its own; it covers the action call and the polling.</summary>
    public TimeSpan DefaultTimeout { get; }

    /// <summary>Builds the URL to ask the provider how an execution is doing.</summary>
    /// <param name="executionId">The execution id the provider returned from the action call; it is escaped, so it cannot change the URL's structure.</param>
    /// <returns>The status URL.</returns>
    /// <exception cref="ArgumentException">The execution id is blank.</exception>
    public Uri StatusUrl(string executionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        return new Uri(StatusUrlTemplate.Replace(ExecutionIdPlaceholder, Uri.EscapeDataString(executionId), StringComparison.Ordinal), UriKind.Absolute);
    }

    /// <summary>Tells whether a URL is absolute and uses http or https.</summary>
    /// <param name="url">The URL to check.</param>
    /// <returns><see langword="true"/> if it is an absolute http or https URL.</returns>
    private static bool IsHttpUrl(Uri url) => url.IsAbsoluteUri && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);
}
