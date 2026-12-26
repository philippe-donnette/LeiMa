using System.Net.Http.Json;
using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>
/// Runs queued jobs end to end: the tests only create them, and the Api's background service claims and runs them against a
/// <see cref="FakeProvider"/>, with PostgreSQL. Needs Docker.
/// </summary>
[Collection(PostgresCollection.Name)]
public class QueuedJobTests(PostgreSqlFixture postgres)
{
    private static readonly (string Key, string Value) RunJobs = ("Runner:RunJobs", "true");

    private readonly FakeProvider _provider = new();

    private List<string> StartedTasks() =>
        _provider.Requests.Where(request => request.Method == HttpMethod.Post).Select(request => request.CorrelationId!).ToList();

    [RequiresDockerFact]
    public async Task CreatedJob_RunsToSucceededWithoutAnyOtherCall()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider, RunJobs);

        var jobId = await api.CreateTwoTaskJobAsync(new { outcome = "succeed", count = "{{tasks.1.output.count}}" });
        var job = await api.WaitForJobAsync(jobId, JobStatus.Succeeded);

        Assert.All(job.Tasks, task => Assert.Equal(JobTaskStatus.Succeeded, task.Status));
        Assert.NotNull(job.StartedAt);
        Assert.NotNull(job.FinishedAt);
        Assert.Equal([$"{jobId}-1-1", $"{jobId}-2-1"], StartedTasks());
        var second = _provider.Requests.Single(request => request.Method == HttpMethod.Post && request.CorrelationId == $"{jobId}-2-1");
        Assert.Equal(2, JsonDocument.Parse(second.Body!).RootElement.GetProperty("count").GetInt32());
    }

    [RequiresDockerFact]
    public async Task FailingTask_FailsTheJobAndLeavesTheLaterTaskPending()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider, RunJobs);
        var tasks = new[]
        {
            new { taskType = "provider.sync", parameters = new { outcome = "fail" } },
            new { taskType = "provider.sync", parameters = new { outcome = "succeed" } },
        };

        using var response = await api.Client.PostAsJsonAsync("/jobs", new { name = "Failing", tasks });
        response.EnsureSuccessStatusCode();
        var jobId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var job = await api.WaitForJobAsync(jobId, JobStatus.Failed);

        Assert.Equal(JobTaskStatus.Failed, job.Tasks[0].Status);
        Assert.Equal("quota", job.Tasks[0].ErrorCode);
        Assert.Equal(JobTaskStatus.Pending, job.Tasks[1].Status);
        Assert.Equal([$"{jobId}-1-1"], StartedTasks());
    }

    [RequiresDockerFact]
    public async Task ConcurrencyLimit_KeepsJobsQueuedAndTakesThemOldestFirst()
    {
        await using var api = await RunnerApiHost.CreateWithProviderAsync(postgres, _provider, RunJobs, ("Runner:MaxConcurrentJobs", "1"));

        // The first job holds the only slot until it times out, which takes 60 seconds on the fake clock.
        var holding = await api.CreateTaskJobAsync("never", timeoutSeconds: 60);
        await api.WaitForJobAsync(holding, JobStatus.Running);
        var older = await api.CreateTaskJobAsync();
        api.Advance(TimeSpan.FromSeconds(1));
        var newer = await api.CreateTaskJobAsync();

        Assert.Equal(JobStatus.Queued, (await api.LoadJobAsync(older))!.Status);
        Assert.Equal(JobStatus.Queued, (await api.LoadJobAsync(newer))!.Status);

        var last = await api.WaitForJobAsync(newer, JobStatus.Succeeded);
        var first = await api.WaitForJobAsync(holding, JobStatus.Failed);
        var middle = await api.WaitForJobAsync(older, JobStatus.Succeeded);
        Assert.Equal(TaskFailureCodes.TimedOut, first.Tasks[0].ErrorCode);
        Assert.True(middle.StartedAt >= first.FinishedAt, "The second job started before the first one released the only slot.");
        Assert.True(last.StartedAt >= middle.FinishedAt, "The third job started before the second one released the only slot.");
        Assert.Equal([$"{holding}-1-1", $"{older}-1-1", $"{newer}-1-1"], StartedTasks());
    }
}
