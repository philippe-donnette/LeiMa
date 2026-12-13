using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;
using LeiMa.Runner.Infrastructure.Tokens;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>
/// Tests the retries of the registered task client: the real pipeline runs on a fake clock, so the waits take no time, and a stub handler plays the provider.
/// </summary>
public class TaskClientRetryTests
{
    private readonly FakeTimeProvider _time = new();

    private static StartTaskRequest StartRequest() => new(
        new Uri("https://provider.example.com/tasks/sync"),
        JsonDocument.Parse("""{"customerId":"c-1"}""").RootElement,
        "task-1:1",
        "job-1-1-1");

    private static TaskStatusRequest StatusRequest() => new(new Uri("https://provider.example.com/tasks/e-1"), "job-1-1-1");

    private static HttpResponseMessage Answer(HttpStatusCode status, string body = "{}") =>
        new(status) { Content = new StringContent(body) };

    /// <summary>Answers the attempts in order with the given functions, and the last one for every attempt after that.</summary>
    private static StubHttpHandler Answers(params Func<HttpResponseMessage>[] answers)
    {
        var attempt = 0;
        return new StubHttpHandler((_, _) => Task.FromResult(answers[Math.Min(Interlocked.Increment(ref attempt) - 1, answers.Length - 1)]()));
    }

    private ITaskClient Client(StubHttpHandler handler, TaskClientOptions? options = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ITokenProvider, NoTokenProvider>();
        if (options is not null)
        {
            services.AddSingleton(options);
        }

        services.AddLogging();
        services.AddTaskClient();
        services.AddHttpClient<ITaskClient, HttpTaskClient>().ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider().GetRequiredService<ITaskClient>();
    }

    /// <summary>Lets the fake clock run, one second at a time, until the call is over.</summary>
    private async Task<T> RunAsync<T>(Task<T> call)
    {
        while (!call.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        return await call;
    }

    [Fact]
    public async Task Start_TransientFailuresThatEnd_AreRetriedWithTheSameIdempotencyKey()
    {
        var handler = Answers(
            () => Answer(HttpStatusCode.ServiceUnavailable),
            () => Answer(HttpStatusCode.ServiceUnavailable),
            () => Answer(HttpStatusCode.OK, """{"executionId":"e-1"}"""));

        var result = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal("e-1", result.Value);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, sent => Assert.Equal("task-1:1", sent.Headers["Idempotency-Key"]));
        Assert.All(handler.Requests, sent => Assert.Equal("""{"customerId":"c-1"}""", sent.Body));
    }

    [Fact]
    public async Task Status_TransientFailuresThatEnd_AreRetriedToo()
    {
        var handler = Answers(() => Answer(HttpStatusCode.TooManyRequests), () => Answer(HttpStatusCode.OK, """{"status":"Running"}"""));

        var result = await RunAsync(Client(handler).GetStatusAsync(StatusRequest(), CancellationToken.None).AsTask());

        Assert.Equal(ProviderTaskState.Running, result.Value.State);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Start_ProviderThatKeepsFailing_IsTriedThreeTimesAndThenIsTransient()
    {
        var handler = Answers(() => Answer(HttpStatusCode.ServiceUnavailable));

        var result = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(TaskCallFailureKind.Transient, result.Failure!.Kind);
    }

    [Fact]
    public async Task Start_NetworkErrors_AreRetriedAndThenAreTransient()
    {
        var handler = new StubHttpHandler((_, _) => throw new HttpRequestException("down"));

        var result = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(TaskCallFailureKind.Transient, result.Failure!.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Start_PermanentFailure_IsNotRetried(HttpStatusCode status)
    {
        var handler = Answers(() => Answer(status));

        var result = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Single(handler.Requests);
        Assert.Equal(TaskCallFailureKind.Permanent, result.Failure!.Kind);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(599)]
    public async Task Start_TransientStatus_IsRetried(int status)
    {
        var handler = Answers(() => Answer((HttpStatusCode)status), () => Answer(HttpStatusCode.OK, """{"executionId":"e-1"}"""));

        var result = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal("e-1", result.Value);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(409)]
    [InlineData(418)]
    [InlineData(600)]
    public async Task Start_OtherStatusesThatAreNotASuccess_AreNotRetried(int status)
    {
        var handler = Answers(() => Answer((HttpStatusCode)status));

        var result = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Single(handler.Requests);
        Assert.Equal(TaskCallFailureKind.Permanent, result.Failure!.Kind);
    }

    [Fact]
    public async Task Start_UnexpectedException_IsNotRetried()
    {
        var handler = new StubHttpHandler((_, _) => throw new InvalidOperationException("a bug"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask()));

        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(4, 5)]
    public async Task Start_ConfiguredRetries_SetTheNumberOfAttempts(int retries, int attempts)
    {
        var handler = Answers(() => Answer(HttpStatusCode.ServiceUnavailable));
        var options = new TaskClientOptions(retries, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));

        var result = await RunAsync(Client(handler, options).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal(attempts, handler.Requests.Count);
        Assert.Equal(TaskCallFailureKind.Transient, result.Failure!.Kind);
    }

    [Fact]
    public async Task Start_ConfiguredAttemptTimeout_CutsAnAttemptThatTakesLonger()
    {
        var handler = new StubHttpHandler(async (_, token) =>
        {
            // Answers after 10 seconds of the fake clock, which is too late for the 5 seconds below but in time for the default 30.
            await Task.Delay(TimeSpan.FromSeconds(10), _time, token);
            return Answer(HttpStatusCode.OK, """{"executionId":"e-1"}""");
        });
        var options = new TaskClientOptions(0, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));

        var cut = await RunAsync(Client(handler, options).StartAsync(StartRequest(), CancellationToken.None).AsTask());
        var inTime = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal(TaskCallFailureKind.Transient, cut.Failure!.Kind);
        Assert.Equal("e-1", inTime.Value);
    }

    [Fact]
    public async Task Start_RetryAfterHeader_IsWaitedFor()
    {
        var handler = Answers(
            () =>
            {
                var response = Answer(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20));
                return response;
            },
            () => Answer(HttpStatusCode.OK, """{"executionId":"e-1"}"""));
        var call = Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask();
        while (handler.Requests.Count == 0)
        {
            await Task.Delay(1);
        }

        _time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        Assert.False(call.IsCompleted);
        Assert.Single(handler.Requests);

        var result = await RunAsync(call);
        Assert.Equal("e-1", result.Value);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Start_AttemptThatNeverAnswers_TimesOutIsRetriedAndThenIsTransient()
    {
        var handler = new StubHttpHandler(async (_, token) =>
        {
            // Waits forever on purpose: the attempt timeout of the pipeline cancels this token.
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });

        var result = await RunAsync(Client(handler).StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(TaskCallFailureKind.Transient, result.Failure!.Kind);
    }

    [Fact]
    public async Task Start_CancelledByTheCaller_StopsWithoutRetrying()
    {
        var handler = new StubHttpHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });
        using var source = new CancellationTokenSource();

        var call = Client(handler).StartAsync(StartRequest(), source.Token).AsTask();
        while (handler.Requests.Count == 0)
        {
            await Task.Delay(1);
        }

        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Single(handler.Requests);
    }
}
