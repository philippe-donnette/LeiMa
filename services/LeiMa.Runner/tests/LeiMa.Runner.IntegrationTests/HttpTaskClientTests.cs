using System.Net;
using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;
using Microsoft.Extensions.Logging.Testing;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests the HTTP client of the task API against a stub handler, which needs no database.</summary>
public class HttpTaskClientTests
{
    private readonly FakeLogger<HttpTaskClient> _logger = new();

    private static StartTaskRequest StartRequest() => new(
        new Uri("https://provider.example.com/tasks/sync"),
        JsonDocument.Parse("""{"customerId":"c-1"}""").RootElement,
        "task-1:1",
        "job-1-1-1");

    private HttpTaskClient Client(StubHttpHandler handler, string? token = null) =>
        new(new HttpClient(handler), new FixedTokenProvider(token), _logger);

    [Fact]
    public async Task Start_SendsAPostWithTheParametersAndTheHeaders()
    {
        var handler = StubHttpHandler.Answering(HttpStatusCode.OK, """{"executionId":"e-1"}""");

        await Client(handler).StartAsync(StartRequest(), CancellationToken.None);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://provider.example.com/tasks/sync", sent.Uri.ToString());
        Assert.Equal("application/json", sent.ContentType);
        Assert.Equal("""{"customerId":"c-1"}""", sent.Body);
        Assert.Equal("task-1:1", sent.Headers["Idempotency-Key"]);
        Assert.Equal("job-1-1-1", sent.Headers["X-Correlation-Id"]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Start_WithAToken_SendsItAsABearerToken()
    {
        var handler = StubHttpHandler.Answering(HttpStatusCode.OK, """{"executionId":"e-1"}""");

        await Client(handler, token: "t-123").StartAsync(StartRequest(), CancellationToken.None);

        Assert.Equal("Bearer t-123", handler.Requests.Single().Headers["Authorization"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Accepted)]
    public async Task Start_OkOrAcceptedWithAnExecutionId_GivesTheExecutionId(HttpStatusCode status)
    {
        var result = await Client(StubHttpHandler.Answering(status, """{"executionId":"e-7"}""")).StartAsync(StartRequest(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("e-7", result.Value);
    }

    [Fact]
    public async Task Start_AnswerWithoutAnExecutionId_IsAPermanentInvalidResponse()
    {
        var result = await Client(StubHttpHandler.Answering(HttpStatusCode.OK, "{}")).StartAsync(StartRequest(), CancellationToken.None);

        Assert.Equal(TaskCallFailureKind.Permanent, result.Failure!.Kind);
        Assert.Equal(TaskCallFailure.InvalidResponseCode, result.Failure.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, TaskCallFailureKind.Transient)]
    [InlineData(HttpStatusCode.TooManyRequests, TaskCallFailureKind.Transient)]
    [InlineData(HttpStatusCode.BadRequest, TaskCallFailureKind.Permanent)]
    [InlineData(HttpStatusCode.NotFound, TaskCallFailureKind.Permanent)]
    public async Task Start_ErrorStatus_IsClassifiedByItsStatus(HttpStatusCode status, TaskCallFailureKind kind)
    {
        var result = await Client(StubHttpHandler.Answering(status, """{"executionId":"e-1"}""")).StartAsync(StartRequest(), CancellationToken.None);

        Assert.Equal(kind, result.Failure!.Kind);
    }

    [Fact]
    public async Task Start_NetworkError_IsATransientFailure()
    {
        var handler = new StubHttpHandler((_, _) => throw new HttpRequestException("connect to https://secret.example.com failed"));

        var result = await Client(handler).StartAsync(StartRequest(), CancellationToken.None);

        Assert.Equal(TaskCallFailureKind.Transient, result.Failure!.Kind);
        Assert.Equal(TaskCallFailure.UnavailableCode, result.Failure.Code);
    }

    [Fact]
    public async Task Start_CancelledByTheCaller_Throws()
    {
        var handler = new StubHttpHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });
        using var source = new CancellationTokenSource();

        var starting = Client(handler).StartAsync(StartRequest(), source.Token).AsTask();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting);
    }

    [Fact]
    public async Task Start_UnexpectedException_IsNotHiddenAsAFailure()
    {
        var handler = new StubHttpHandler((_, _) => throw new InvalidOperationException("a bug"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Start_LogsStatusCodesAndExceptionTypesOnly()
    {
        var failing = new StubHttpHandler((_, _) => throw new HttpRequestException("connect to https://secret.example.com failed"));
        var answering = StubHttpHandler.Answering(HttpStatusCode.OK, """{"executionId":"e-secret"}""");

        await Client(failing, token: "secret-token").StartAsync(StartRequest(), CancellationToken.None);
        await Client(answering, token: "secret-token").StartAsync(StartRequest(), CancellationToken.None);

        var messages = _logger.Collector.GetSnapshot().Select(entry => entry.Message).ToList();
        Assert.Contains("Task API start call answered with status 200", messages);
        Assert.Contains("Task API start call failed with HttpRequestException and may be tried again", messages);
        Assert.DoesNotContain(messages, message => message.Contains("secret", StringComparison.Ordinal));
    }

    private static TaskStatusRequest StatusRequest() => new(new Uri("https://provider.example.com/tasks/e-1"), "job-1-1-1");

    [Fact]
    public async Task Status_SendsAGetWithTheHeadersAndNoBody()
    {
        var handler = StubHttpHandler.Answering(HttpStatusCode.OK, """{"status":"Running"}""");

        await Client(handler).GetStatusAsync(StatusRequest(), CancellationToken.None);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, sent.Method);
        Assert.Equal("https://provider.example.com/tasks/e-1", sent.Uri.ToString());
        Assert.Null(sent.Body);
        Assert.Equal("job-1-1-1", sent.Headers["X-Correlation-Id"]);
        Assert.False(sent.Headers.ContainsKey("Idempotency-Key"));
        Assert.False(sent.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Status_WithAToken_SendsItAsABearerToken()
    {
        var handler = StubHttpHandler.Answering(HttpStatusCode.OK, """{"status":"Running"}""");

        await Client(handler, token: "t-123").GetStatusAsync(StatusRequest(), CancellationToken.None);

        Assert.Equal("Bearer t-123", handler.Requests.Single().Headers["Authorization"]);
    }

    [Theory]
    [InlineData("""{"status":"Running"}""", ProviderTaskState.Running)]
    [InlineData("""{"status":"Succeeded","output":{"id":1}}""", ProviderTaskState.Succeeded)]
    [InlineData("""{"status":"Failed","error":{"code":"quota"}}""", ProviderTaskState.Failed)]
    public async Task Status_Ok_GivesTheReportOfTheBody(string body, ProviderTaskState state)
    {
        var result = await Client(StubHttpHandler.Answering(HttpStatusCode.OK, body)).GetStatusAsync(StatusRequest(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(state, result.Value.State);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, TaskCallFailureKind.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable, TaskCallFailureKind.Transient)]
    [InlineData(HttpStatusCode.Forbidden, TaskCallFailureKind.Permanent)]
    public async Task Status_ErrorStatus_IsClassifiedByItsStatus(HttpStatusCode status, TaskCallFailureKind kind)
    {
        var result = await Client(StubHttpHandler.Answering(status)).GetStatusAsync(StatusRequest(), CancellationToken.None);

        Assert.Equal(kind, result.Failure!.Kind);
    }

    [Fact]
    public async Task Status_NetworkError_IsATransientFailure()
    {
        var handler = new StubHttpHandler((_, _) => throw new HttpRequestException("connect to https://secret.example.com failed"));

        var result = await Client(handler).GetStatusAsync(StatusRequest(), CancellationToken.None);

        Assert.Equal(TaskCallFailureKind.Transient, result.Failure!.Kind);
        Assert.Equal(TaskCallFailure.UnavailableCode, result.Failure.Code);
    }

    [Fact]
    public async Task Status_CancelledByTheCaller_Throws()
    {
        var handler = new StubHttpHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });
        using var source = new CancellationTokenSource();

        var asking = Client(handler).GetStatusAsync(StatusRequest(), source.Token).AsTask();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
    }

    [Fact]
    public async Task Status_LogsStatusCodesAndExceptionTypesOnly()
    {
        var failing = new StubHttpHandler((_, _) => throw new HttpRequestException("connect to https://secret.example.com failed"));
        var answering = StubHttpHandler.Answering(HttpStatusCode.OK, """{"status":"Succeeded","output":"secret-output"}""");

        await Client(failing, token: "secret-token").GetStatusAsync(StatusRequest(), CancellationToken.None);
        await Client(answering, token: "secret-token").GetStatusAsync(StatusRequest(), CancellationToken.None);

        var messages = _logger.Collector.GetSnapshot().Select(entry => entry.Message).ToList();
        Assert.Contains("Task API status call answered with status 200", messages);
        Assert.Contains("Task API status call failed with HttpRequestException and may be tried again", messages);
        Assert.DoesNotContain(messages, message => message.Contains("secret", StringComparison.Ordinal));
    }

    /// <summary>A token provider that gives the token the test sets.</summary>
    private sealed class FixedTokenProvider(string? token) : ITokenProvider
    {
        public ValueTask<string?> GetTokenAsync(CancellationToken cancellationToken) => ValueTask.FromResult(token);
    }
}
