using System.Net.Http.Headers;
using System.Net.Http.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.TaskExecution;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Infrastructure.Http;

/// <summary>
/// The <see cref="ITaskClient"/> that talks to a provider over HTTP, following the task API contract of ADR 0004.
/// A failure of the provider is returned as a <see cref="TaskCallFailure"/>; only the caller's cancellation and unexpected exceptions are thrown.
/// The log has the kind of call, the status code and the type of an exception, never URLs, headers, bodies or the text of an exception.
/// </summary>
public sealed partial class HttpTaskClient : ITaskClient
{
    /// <summary>The header that carries the idempotency key of the task, so that a repeated start is recognised by the provider.</summary>
    private const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>Sends the requests; the retries of single calls are part of its pipeline.</summary>
    private readonly HttpClient _http;

    /// <summary>Gives the bearer token for the calls.</summary>
    private readonly ITokenProvider _tokens;

    /// <summary>Where the client writes its log entries.</summary>
    private readonly ILogger<HttpTaskClient> _logger;

    /// <summary>Initializes a new instance of the <see cref="HttpTaskClient"/> class.</summary>
    /// <param name="http">Sends the requests.</param>
    /// <param name="tokens">Gives the bearer token for the calls.</param>
    /// <param name="logger">Where the client writes its log entries.</param>
    public HttpTaskClient(HttpClient http, ITokenProvider tokens, ILogger<HttpTaskClient> logger)
    {
        _http = http;
        _tokens = tokens;
        _logger = logger;
    }

    /// <summary>
    /// Starts a task: <c>POST</c> to the action URL with the parameters as the JSON body and the headers <c>Idempotency-Key</c>, <c>X-Correlation-Id</c>
    /// and, when there is a token, <c>Authorization: Bearer</c>. <c>200</c> and <c>202</c> with an <c>executionId</c> are a success.
    /// </summary>
    /// <param name="request">The action URL, the parameters and the values of the headers.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The <c>executionId</c> of the provider, or the failure.</returns>
    public async ValueTask<TaskCallResult<string>> StartAsync(StartTaskRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = await CreateAsync(HttpMethod.Post, request.ActionUrl, request.CorrelationId, cancellationToken);
            message.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, request.IdempotencyKey);
            message.Content = JsonContent.Create(request.Parameters);
            using var response = await _http.SendAsync(message, cancellationToken);
            LogAnswered("start", (int)response.StatusCode);
            return await TaskApiResponseReader.ReadStartAsync(response, cancellationToken);
        }
        catch (Exception exception) when (TaskApiFailures.TryGetTransientFailure(exception, out var failure))
        {
            LogTransient("start", exception.GetType().Name);
            return TaskCallResult<string>.Fail(failure);
        }
    }

    /// <summary>
    /// Asks how an execution is going: <c>GET</c> to the status URL with the headers <c>X-Correlation-Id</c> and, when there is a token, <c>Authorization: Bearer</c>.
    /// <c>200</c> with a <c>status</c> is a success and <c>404</c> means the provider does not know the execution.
    /// </summary>
    /// <param name="request">The status URL of the execution and the correlation id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The report of the execution, or the failure.</returns>
    public async ValueTask<TaskCallResult<TaskStatusReport>> GetStatusAsync(TaskStatusRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = await CreateAsync(HttpMethod.Get, request.StatusUrl, request.CorrelationId, cancellationToken);
            using var response = await _http.SendAsync(message, cancellationToken);
            LogAnswered("status", (int)response.StatusCode);
            return await TaskApiResponseReader.ReadStatusAsync(response, cancellationToken);
        }
        catch (Exception exception) when (TaskApiFailures.TryGetTransientFailure(exception, out var failure))
        {
            LogTransient("status", exception.GetType().Name);
            return TaskCallResult<TaskStatusReport>.Fail(failure);
        }
    }

    /// <summary>Creates a request with the headers every call has: the correlation id and, when there is a token, the bearer token.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="url">The URL to call.</param>
    /// <param name="correlationId">The value of <c>X-Correlation-Id</c>.</param>
    /// <param name="cancellationToken">Cancels the request for the token.</param>
    /// <returns>The request, which the caller disposes.</returns>
    private async ValueTask<HttpRequestMessage> CreateAsync(HttpMethod method, Uri url, string correlationId, CancellationToken cancellationToken)
    {
        var message = new HttpRequestMessage(method, url);
        message.Headers.TryAddWithoutValidation(CorrelationConstants.HeaderName, correlationId);
        var token = await _tokens.GetTokenAsync(cancellationToken);
        if (!string.IsNullOrEmpty(token))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return message;
    }

    /// <summary>Logs that the provider answered a call.</summary>
    /// <param name="call">The kind of call, <c>start</c> or <c>status</c>.</param>
    /// <param name="statusCode">The HTTP status code of the answer.</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Task API {Call} call answered with status {StatusCode}")]
    private partial void LogAnswered(string call, int statusCode);

    /// <summary>Logs that a call failed in a way that is worth trying again.</summary>
    /// <param name="call">The kind of call, <c>start</c> or <c>status</c>.</param>
    /// <param name="exceptionType">The type of the exception, not its text, which can name hosts.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Task API {Call} call failed with {ExceptionType} and may be tried again")]
    private partial void LogTransient(string call, string exceptionType);
}
