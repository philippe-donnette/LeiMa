using LeiMa.Common.Testing;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>
/// Runs one task end to end: the Api, the task executor, the registered HTTP client with its retries and PostgreSQL, against a
/// <see cref="FakeProvider"/> that follows the task API contract of ADR 0004. Needs Docker.
/// </summary>
public class TaskExecutionTests(PostgreSqlFixture postgres) : IClassFixture<PostgreSqlFixture>
{
    private readonly FakeProvider _provider = new();

    [RequiresDockerFact]
    public async Task Task_ThatSucceeds_IsStoredWithItsOutputAndExecutionId()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync();

        var result = await api.ExecuteTaskAsync(jobId);

        Assert.True(result.IsSuccess);
        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal("done", task.Output!.Value.GetProperty("result").GetString());
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Null(task.ErrorCode);
        Assert.NotNull(task.StartedAt);
        Assert.NotNull(task.FinishedAt);
        Assert.Equal(1, _provider.ExecutionCount);
        Assert.Equal(3, _provider.Requests.Count(request => request.Method == HttpMethod.Get));
    }

    [RequiresDockerFact]
    public async Task RunningTask_WithAnExecutionId_IsOnlyPolledAndNeverStartedAgain()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync();
        var executionId = _provider.Seed("an-earlier-key");
        await api.MarkTaskRunningAsync(jobId, executionId: executionId);

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal(executionId, task.ExecutionId);
        Assert.DoesNotContain(_provider.Requests, request => request.Method == HttpMethod.Post);
        Assert.All(_provider.Requests, request => Assert.EndsWith($"/{executionId}", request.Uri.AbsolutePath));
        Assert.Equal(1, _provider.ExecutionCount);
    }

    [RequiresDockerFact]
    public async Task RunningTask_WithoutAnExecutionId_StartsAgainWithTheSameKeyAndGetsTheExecutionItAlreadyHas()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync();
        var taskId = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks).Id;
        var executionId = _provider.Seed($"{taskId}:1");
        await api.MarkTaskRunningAsync(jobId);

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal(executionId, task.ExecutionId);
        var start = Assert.Single(_provider.Requests, request => request.Method == HttpMethod.Post);
        Assert.Equal($"{taskId}:1", start.IdempotencyKey);
        Assert.Equal(1, _provider.ExecutionCount);
    }

    [RequiresDockerFact]
    public async Task RunningTask_WithoutAnExecutionId_ThatTheProviderNeverGot_StartsOneNormally()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync();
        await api.MarkTaskRunningAsync(jobId);

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Single(_provider.Requests, request => request.Method == HttpMethod.Post);
        Assert.Equal(1, _provider.ExecutionCount);
    }

    [RequiresDockerFact]
    public async Task Task_WhoseStartFailsTransiently_SucceedsOnceTheRetriesGetThrough()
    {
        _provider.UnavailableFor = 2;
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync();

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal(1, _provider.ExecutionCount);
        Assert.Equal(3, _provider.Requests.Count(request => request.Method == HttpMethod.Post));
    }

    [RequiresDockerFact]
    public async Task Task_WhoseFirstPollFailsTransiently_IsPolledAgainAndSucceeds()
    {
        _provider.StatusUnavailableFor = 3;
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync();

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal(1, _provider.ExecutionCount);
        Assert.Equal(1, _provider.Requests.Count(request => request.Method == HttpMethod.Post));

        // The failed poll used its 3 attempts, then the polls said Running, Running and Succeeded.
        Assert.Equal(6, _provider.Requests.Count(request => request.Method == HttpMethod.Get));
    }

    [RequiresDockerFact]
    public async Task Retries_SendTheSameIdempotencyKeyAndCorrelationIdEveryTime()
    {
        _provider.UnavailableFor = 2;
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync();

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        var starts = _provider.Requests.Where(request => request.Method == HttpMethod.Post).ToList();
        Assert.Equal(3, starts.Count);
        Assert.All(starts, start => Assert.Equal($"{task.Id}:1", start.IdempotencyKey));
        Assert.All(_provider.Requests, request => Assert.Equal($"{jobId}-1-1", request.CorrelationId));
    }

    [RequiresDockerFact]
    public async Task Task_WhoseExecutionFails_IsStoredFailedWithTheProvidersCodeAndMessage()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync("fail");

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal("quota", task.ErrorCode);
        Assert.Equal("Out of quota", task.ErrorMessage);
        Assert.Null(task.Output);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.NotNull(task.FinishedAt);
    }

    [RequiresDockerFact]
    public async Task Task_WhoseStartIsRejected_FailsAtOnceWithoutRetryingOrExecuting()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync("reject");

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(TaskCallFailure.RejectedCode, task.ErrorCode);
        Assert.Null(task.ExecutionId);
        Assert.Single(_provider.Requests);
        Assert.Equal(0, _provider.ExecutionCount);
    }

    [RequiresDockerFact]
    public async Task Task_ThatNeverFinishes_FailsWithTimedOutOnceItsTimeoutHasPassed()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTaskJobAsync("never", timeoutSeconds: 30);

        await api.ExecuteTaskAsync(jobId);

        var task = Assert.Single((await api.LoadJobAsync(jobId))!.Tasks);
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(TaskFailureCodes.TimedOut, task.ErrorCode);
        Assert.True(task.FinishedAt - task.StartedAt >= TimeSpan.FromSeconds(30));
        Assert.Equal("e-1", task.ExecutionId);
    }
}
