using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>
/// Runs two tasks end to end where the second uses the output of the first through placeholders: the Api, PostgreSQL, the task executor and the
/// registered HTTP client, against a <see cref="FakeProvider"/> whose tasks answer <c>{"result":"done","count":2}</c>. Needs Docker.
/// </summary>
public class TaskPlaceholderTests(PostgreSqlFixture postgres) : IClassFixture<PostgreSqlFixture>
{
    private static readonly object Placeholders = new
    {
        outcome = "succeed",
        count = "{{tasks.1.output.count}}",
        note = "run {{tasks.1.output.result}}",
    };

    private readonly FakeProvider _provider = new();

    private static void AssertResolved(ProviderRequest start)
    {
        var body = JsonDocument.Parse(start.Body!).RootElement;
        Assert.Equal(JsonValueKind.Number, body.GetProperty("count").ValueKind);
        Assert.Equal(2, body.GetProperty("count").GetInt32());
        Assert.Equal("run done", body.GetProperty("note").GetString());
    }

    private ProviderRequest SecondStart(Guid jobId) =>
        Assert.Single(_provider.Requests, request => request.Method == HttpMethod.Post && request.CorrelationId == $"{jobId}-2-1");

    [RequiresDockerFact]
    public async Task SecondTask_SendsTheValuesOfTheFirstOutputAndKeepsItsStoredPlaceholders()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTwoTaskJobAsync(Placeholders);

        await api.ExecuteTaskAsync(jobId, 1);
        await api.ExecuteTaskAsync(jobId, 2);

        AssertResolved(SecondStart(jobId));
        Assert.Equal(2, _provider.Requests.Count(request => request.Method == HttpMethod.Post));
        Assert.Equal(2, _provider.ExecutionCount);
        var second =(await api.LoadJobAsync(jobId))!.Tasks[1];
        Assert.Equal(JobTaskStatus.Succeeded, second.Status);
        Assert.Equal("{{tasks.1.output.count}}", second.Parameters.GetProperty("count").GetString());
        Assert.Equal("run {{tasks.1.output.result}}", second.Parameters.GetProperty("note").GetString());
    }

    [RequiresDockerFact]
    public async Task SecondTask_WithAPathThatTheOutputDoesNotHave_FailsWithoutCallingTheProvider()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTwoTaskJobAsync(new { outcome = "succeed", id = "{{tasks.1.output.missing}}" });

        await api.ExecuteTaskAsync(jobId, 1);
        await api.ExecuteTaskAsync(jobId, 2);

        var second = (await api.LoadJobAsync(jobId))!.Tasks[1];
        Assert.Equal(JobTaskStatus.Failed, second.Status);
        Assert.Equal(TaskFailureCodes.ParameterResolutionFailed, second.ErrorCode);
        Assert.DoesNotContain(_provider.Requests, request => request.CorrelationId == $"{jobId}-2-1");
        Assert.Equal(1, _provider.ExecutionCount);
    }

    [RequiresDockerFact]
    public async Task RunningSecondTask_WithoutAnExecutionId_ResolvesAgainFromTheStoredOutput()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider);
        var jobId = await api.CreateTwoTaskJobAsync(Placeholders);
        await api.ExecuteTaskAsync(jobId, 1);
        await api.MarkTaskRunningAsync(jobId, 2);

        await api.ExecuteTaskAsync(jobId, 2);

        AssertResolved(SecondStart(jobId));
        Assert.Equal(2, _provider.Requests.Count(request => request.Method == HttpMethod.Post));
        Assert.Equal(2, _provider.ExecutionCount);
        Assert.Equal(JobTaskStatus.Succeeded, (await api.LoadJobAsync(jobId))!.Tasks[1].Status);
    }
}
