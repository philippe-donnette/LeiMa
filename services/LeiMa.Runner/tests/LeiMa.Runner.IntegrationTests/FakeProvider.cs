using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>A request the <see cref="FakeProvider"/> received: its method and address, the idempotency key and correlation id headers, and the body, if sent.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Uri">The address.</param>
/// <param name="IdempotencyKey">The <c>Idempotency-Key</c> header.</param>
/// <param name="CorrelationId">The <c>X-Correlation-Id</c> header.</param>
/// <param name="Body">The body, which only a start call has.</param>
internal sealed record ProviderRequest(HttpMethod Method, Uri Uri, string? IdempotencyKey, string? CorrelationId, string? Body);

/// <summary>
/// A provider that follows the contract: the action endpoint starts an execution (the same one for the same <c>Idempotency-Key</c>) and answers
/// <c>202</c> with its <c>executionId</c>; the status endpoint says <c>Running</c> twice and then the outcome the task asked for in its parameters:
/// <c>succeed</c>, <c>fail</c>, <c>never</c> (it stays <c>Running</c> forever) or <c>reject</c> (the start is answered with <c>400</c>).
/// </summary>
internal sealed class FakeProvider : HttpMessageHandler
{
    private readonly Dictionary<string, string> _executionByKey = [];
    private readonly Dictionary<string, (string Outcome, int Polls)> _executions = [];

    /// <summary>Gets or sets how many requests are answered with <c>503</c> before the provider is back.</summary>
    public int UnavailableFor { get; set; }

    /// <summary>Gets or sets how many status requests (only those) are answered with <c>503</c>, so that a start can work and the polling then fail.</summary>
    public int StatusUnavailableFor { get; set; }

    /// <summary>Gets or sets a value indicating whether the answers are wrong: no <c>executionId</c>, an unknown <c>status</c>.</summary>
    public bool BreaksTheContract { get; set; }

    /// <summary>Gets the number of executions that were started.</summary>
    public int ExecutionCount => _executions.Count;

    /// <summary>Gets every request the provider received, in order, with the headers the contract names.</summary>
    public List<ProviderRequest> Requests { get; } = [];

    /// <summary>Makes the provider already know an execution, as if an earlier start call had reached it before the Runner stopped.</summary>
    /// <param name="idempotencyKey">The key of the earlier start call; a start with the same key gets this execution back.</param>
    /// <param name="outcome">How the execution ends, as in the parameters of a task.</param>
    /// <returns>The id of the execution.</returns>
    public string Seed(string idempotencyKey, string outcome = "succeed")
    {
        var executionId = $"e-{_executions.Count + 1}";
        _executionByKey[idempotencyKey] = executionId;
        _executions[executionId] = (outcome, 0);
        return executionId;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(new ProviderRequest(
            request.Method,
            request.RequestUri!,
            request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null,
            request.Headers.TryGetValues("X-Correlation-Id", out var correlationId) ? correlationId.Single() : null,
            request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));

        if (UnavailableFor > 0)
        {
            UnavailableFor--;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        if (StatusUnavailableFor > 0 && request.Method == HttpMethod.Get)
        {
            StatusUnavailableFor--;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        if (BreaksTheContract)
        {
            return Json(HttpStatusCode.OK, request.Method == HttpMethod.Post ? "{}" : """{"status":"Done"}""");
        }

        return request.Method == HttpMethod.Post
            ? await StartAsync(request, cancellationToken)
            : Poll(request.RequestUri!.Segments[^1]);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private async Task<HttpResponseMessage> StartAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var key = request.Headers.GetValues("Idempotency-Key").Single();
        if (!_executionByKey.TryGetValue(key, out var executionId))
        {
            var parameters = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var outcome = (string)parameters["outcome"]!;
            if (outcome == "reject")
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            executionId = $"e-{_executions.Count + 1}";
            _executionByKey[key] = executionId;
            _executions[executionId] = (outcome, 0);
        }

        return Json(HttpStatusCode.Accepted, $$"""{"executionId":"{{executionId}}"}""");
    }

    private HttpResponseMessage Poll(string executionId)
    {
        if (!_executions.TryGetValue(executionId, out var execution))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        _executions[executionId] = execution with { Polls = execution.Polls + 1 };
        if (execution.Polls < 2 || execution.Outcome == "never")
        {
            return Json(HttpStatusCode.OK, """{"status":"Running"}""");
        }

        return Json(
            HttpStatusCode.OK,
            execution.Outcome == "fail"
                ? """{"status":"Failed","error":{"code":"quota","message":"Out of quota"}}"""
                : """{"status":"Succeeded","output":{"result":"done","count":2}}""");
    }
}
