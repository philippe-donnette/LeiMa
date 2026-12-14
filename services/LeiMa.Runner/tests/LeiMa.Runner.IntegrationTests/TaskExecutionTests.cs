using LeiMa.Common.Testing;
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
    }
}
