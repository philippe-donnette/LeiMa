using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;
using LeiMa.Runner.Infrastructure.Tokens;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>
/// Tests the registered task client against a small fake provider that follows the task API contract of ADR 0004, through the whole path:
/// request, retries, status classification and parsing. It needs no database.
/// </summary>
public class TaskApiContractTests
{
    private static readonly Uri ActionUrl = new("https://provider.example.com/tasks/sync");

    private readonly FakeTimeProvider _time = new();
    private readonly FakeProvider _provider = new();

    private ITaskClient Client()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ITokenProvider, NoTokenProvider>();
        services.AddLogging();
        services.AddTaskClient();
        services.AddHttpClient<ITaskClient, HttpTaskClient>().ConfigurePrimaryHttpMessageHandler(() => _provider);
        return services.BuildServiceProvider().GetRequiredService<ITaskClient>();
    }

    private static StartTaskRequest Start(string outcome = "succeed", string key = "task-1:1") => new(
        ActionUrl,
        JsonDocument.Parse($$"""{"outcome":"{{outcome}}"}""").RootElement,
        key,
        "job-1-1-1");

    private static TaskStatusRequest Status(string executionId) => new(new Uri($"https://provider.example.com/tasks/{executionId}"), "job-1-1-1");

    /// <summary>Lets the fake clock run, one second at a time, until the call is over, so that the waits of the retries take no time.</summary>
    private async Task<T> RunAsync<T>(ValueTask<T> call)
    {
        var task = call.AsTask();
        while (!task.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        return await task;
    }

    [Fact]
    public async Task Execution_StartedAndPolled_RunsUntilItSucceedsWithItsOutput()
    {
        var client = Client();

        var started = await RunAsync(client.StartAsync(Start(), CancellationToken.None));
        var states = new List<ProviderTaskState>();
        TaskStatusReport? last = null;
        while (last is null || last.State == ProviderTaskState.Running)
        {
            last = (await RunAsync(client.GetStatusAsync(Status(started.Value), CancellationToken.None))).Value;
            states.Add(last.State);
        }

        Assert.Equal([ProviderTaskState.Running, ProviderTaskState.Running, ProviderTaskState.Succeeded], states);
        Assert.Equal("done", last.Output.GetProperty("result").GetString());
    }

    [Fact]
    public async Task Start_RepeatedWithTheSameIdempotencyKey_GivesTheSameExecutionAndStartsNoSecondOne()
    {
        var client = Client();

        var first = await RunAsync(client.StartAsync(Start(), CancellationToken.None));
        var again = await RunAsync(client.StartAsync(Start(), CancellationToken.None));
        var other = await RunAsync(client.StartAsync(Start(key: "task-2:1"), CancellationToken.None));

        Assert.Equal(first.Value, again.Value);
        Assert.NotEqual(first.Value, other.Value);
        Assert.Equal(2, _provider.ExecutionCount);
    }

    [Fact]
    public async Task Execution_ThatFails_GivesTheErrorOfTheProvider()
    {
        var client = Client();
        var started = await RunAsync(client.StartAsync(Start(outcome: "fail"), CancellationToken.None));

        var report = await PollUntilDoneAsync(client, started.Value);

        Assert.Equal(ProviderTaskState.Failed, report.State);
        Assert.Equal("quota", report.ErrorCode);
        Assert.Equal("Out of quota", report.ErrorMessage);
    }

    [Fact]
    public async Task Status_OfAnUnknownExecution_IsNotFound()
    {
        var result = await RunAsync(Client().GetStatusAsync(Status("e-unknown"), CancellationToken.None));

        Assert.Equal(TaskCallFailureKind.NotFound, result.Failure!.Kind);
        Assert.Equal(TaskCallFailure.NotFoundCode, result.Failure.Code);
    }

    [Fact]
    public async Task Calls_WhenTheProviderIsUnavailableForAWhile_SucceedOnceItIsBack()
    {
        var client = Client();
        _provider.UnavailableFor = 2;

        var started = await RunAsync(client.StartAsync(Start(), CancellationToken.None));

        Assert.True(started.IsSuccess);
        Assert.Equal(1, _provider.ExecutionCount);
    }

    [Fact]
    public async Task Calls_WhenTheProviderIsUnavailableForGood_AreTransientFailures()
    {
        var client = Client();
        _provider.UnavailableFor = int.MaxValue;

        var started = await RunAsync(client.StartAsync(Start(), CancellationToken.None));

        Assert.Equal(TaskCallFailureKind.Transient, started.Failure!.Kind);
        Assert.Equal(0, _provider.ExecutionCount);
    }

    [Fact]
    public async Task Answers_ThatBreakTheContract_ArePermanentInvalidResponses()
    {
        var client = Client();
        _provider.BreaksTheContract = true;

        var started = await RunAsync(client.StartAsync(Start(), CancellationToken.None));
        var status = await RunAsync(client.GetStatusAsync(Status("e-1"), CancellationToken.None));

        Assert.Equal(TaskCallFailure.InvalidResponseCode, started.Failure!.Code);
        Assert.Equal(TaskCallFailure.InvalidResponseCode, status.Failure!.Code);
        Assert.Equal(TaskCallFailureKind.Permanent, status.Failure.Kind);
    }

    private async Task<TaskStatusReport> PollUntilDoneAsync(ITaskClient client, string executionId)
    {
        TaskStatusReport? report = null;
        while (report is null || report.State == ProviderTaskState.Running)
        {
            report = (await RunAsync(client.GetStatusAsync(Status(executionId), CancellationToken.None))).Value;
        }

        return report;
    }

    /// <summary>
    /// A provider that follows the contract: the action endpoint starts an execution (the same one for the same <c>Idempotency-Key</c>) and answers
    /// <c>202</c> with its <c>executionId</c>; the status endpoint says <c>Running</c> twice and then the outcome the task asked for in its parameters.
    /// </summary>
    private sealed class FakeProvider : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _executionByKey = [];
        private readonly Dictionary<string, (string Outcome, int Polls)> _executions = [];

        /// <summary>Gets or sets how many requests are answered with <c>503</c> before the provider is back.</summary>
        public int UnavailableFor { get; set; }

        /// <summary>Gets or sets a value indicating whether the answers are wrong: no <c>executionId</c>, an unknown <c>status</c>.</summary>
        public bool BreaksTheContract { get; set; }

        /// <summary>Gets the number of executions that were started.</summary>
        public int ExecutionCount => _executions.Count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (UnavailableFor > 0)
            {
                UnavailableFor--;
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
                executionId = $"e-{_executions.Count + 1}";
                _executionByKey[key] = executionId;
                _executions[executionId] = ((string)parameters["outcome"]!, 0);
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
            if (execution.Polls < 2)
            {
                return Json(HttpStatusCode.OK, """{"status":"Running"}""");
            }

            return Json(
                HttpStatusCode.OK,
                execution.Outcome == "fail"
                    ? """{"status":"Failed","error":{"code":"quota","message":"Out of quota"}}"""
                    : """{"status":"Succeeded","output":{"result":"done"}}""");
        }
    }
}
