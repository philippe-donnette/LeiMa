namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>What the client sends to a provider's status endpoint to ask how an execution is going.</summary>
public sealed record TaskStatusRequest
{
    /// <summary>Initializes a new instance of the <see cref="TaskStatusRequest"/> class.</summary>
    /// <param name="statusUrl">The status URL of the execution, with the execution id already in it (see <c>TaskTypeDefinition.StatusUrl</c>).</param>
    /// <param name="correlationId">The <c>X-Correlation-Id</c> header, to follow the call across services.</param>
    /// <exception cref="ArgumentException">The URL is not an absolute http or https URL, or the correlation id is blank.</exception>
    public TaskStatusRequest(Uri statusUrl, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(statusUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (!statusUrl.IsAbsoluteUri || (statusUrl.Scheme != Uri.UriSchemeHttp && statusUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The status URL must be an absolute http or https URL.", nameof(statusUrl));
        }

        StatusUrl = statusUrl;
        CorrelationId = correlationId;
    }

    /// <summary>Gets the status URL of the execution.</summary>
    public Uri StatusUrl { get; }

    /// <summary>Gets the correlation id of the call.</summary>
    public string CorrelationId { get; }
}
