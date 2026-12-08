using System.Text.Json;

namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>What the client sends to a provider's action endpoint to start a task (ADR 0004).</summary>
public sealed record StartTaskRequest
{
    /// <summary>Initializes a new instance of the <see cref="StartTaskRequest"/> class.</summary>
    /// <param name="actionUrl">The action endpoint of the task type.</param>
    /// <param name="parameters">The resolved parameters, sent as the JSON body.</param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c> header: <c>&lt;taskId&gt;:&lt;run&gt;</c>, the same for every retry and resume of the same piece of work.</param>
    /// <param name="correlationId">The <c>X-Correlation-Id</c> header, to follow the call across services.</param>
    /// <exception cref="ArgumentException">The URL is not an absolute http or https URL, the parameters are not a JSON value, or a key or id is blank.</exception>
    public StartTaskRequest(Uri actionUrl, JsonElement parameters, string idempotencyKey, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(actionUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (!actionUrl.IsAbsoluteUri || (actionUrl.Scheme != Uri.UriSchemeHttp && actionUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The action URL must be an absolute http or https URL.", nameof(actionUrl));
        }

        if (parameters.ValueKind == JsonValueKind.Undefined)
        {
            throw new ArgumentException("The parameters must be a JSON value.", nameof(parameters));
        }

        ActionUrl = actionUrl;
        Parameters = parameters;
        IdempotencyKey = idempotencyKey;
        CorrelationId = correlationId;
    }

    /// <summary>Gets the action endpoint of the task type.</summary>
    public Uri ActionUrl { get; }

    /// <summary>Gets the resolved parameters, sent as the JSON body.</summary>
    public JsonElement Parameters { get; }

    /// <summary>Gets the idempotency key of the start call.</summary>
    public string IdempotencyKey { get; }

    /// <summary>Gets the correlation id of the call.</summary>
    public string CorrelationId { get; }
}
