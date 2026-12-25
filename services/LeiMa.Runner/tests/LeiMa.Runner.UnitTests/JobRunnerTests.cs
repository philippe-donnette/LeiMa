using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.JobExecution;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="JobRunner"/> with the real <see cref="TaskExecutor"/> on fakes.</summary>
public class JobRunnerTests
{
    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(5);
    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement;

    private readonly FakeJobRepository _repository = new();
    private readonly FakeTaskClient _client = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeLogger<JobRunner> _logger = new();

    private Job AddJob(bool running = true)
    {
        var definitions = Enumerable.Range(1, 3).Select(index => new TaskDefinition($"type.{index}", Empty)).ToList();
        var job = Job.Create("Sync", null, definitions).Value;
        if (running)
        {
            job.Start(_clock.GetUtcNow());
        }

        _repository.Add(job);
        return job;
    }

    /// <summary>Runs the job and moves the fake clock forward until it is done, so the polling waits take no real time.</summary>
    private async Task<Result> RunAsync(Guid jobId)
    {
        var executor = new TaskExecutor(_repository, new FakeTaskProvider(), _client, _clock, TaskExecutionOptions.Default, new FakeLogger<TaskExecutor>());
        var running = new JobRunner(_repository, executor, _clock, _logger).RunAsync(jobId, CancellationToken.None);
        // Bounded by time, not by a number of steps: how many yields a run needs depends on how busy the machine is.
        var giveUp = Task.Delay(TimeSpan.FromSeconds(10));
        while (!running.IsCompleted && !giveUp.IsCompleted)
        {
            _clock.Advance(PollingInterval);
            await Task.Yield();
        }

        return await running.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static TaskCallResult<TaskStatusReport> Report(TaskStatusReport report) => TaskCallResult<TaskStatusReport>.Success(report);

    private List<string> StartedPositions() => _client.StartRequests.Select(request => request.CorrelationId.Split('-')[^2]).ToList();

    [Fact]
    public async Task Run_AllTasksSucceed_RunsThemInOrderAndSucceedsTheJob()
    {
        var job = AddJob();

        var result = await RunAsync(job.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(["1", "2", "3"], StartedPositions());
        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.True(job.FinishedAt > job.StartedAt);
        Assert.Equal($"Job {job.Id} finished as Succeeded", Assert.Single(_logger.Collector.GetSnapshot()).Message);
    }

    [Fact]
    public async Task Run_TaskFails_FailsTheJobAndLeavesLaterTasksPending()
    {
        var job = AddJob();
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Succeeded(Empty)));
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Failed("quota", "Out of quota")));

        var result = await RunAsync(job.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal(["1", "2"], StartedPositions());
        Assert.Equal(JobTaskStatus.Pending, job.Tasks[2].Status);
    }

    [Fact]
    public async Task Run_PartlyRunJob_DoesNotRunFinishedTasksAgain()
    {
        var job = AddJob();
        job.Tasks[0].Start(_clock.GetUtcNow());
        job.Tasks[0].Succeed(Empty, JobTask.DefaultMaxOutputBytes, _clock.GetUtcNow());

        var result = await RunAsync(job.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(["2", "3"], StartedPositions());
        Assert.Equal(JobStatus.Succeeded, job.Status);
    }

    [Fact]
    public async Task Run_JobThatIsNotRunning_IsRefusedWithoutRunningAnything()
    {
        var job = AddJob(running: false);

        var result = await RunAsync(job.Id);

        Assert.Equal(Job.InvalidStateCode, result.Error.Code);
        Assert.Empty(_client.StartRequests);
        Assert.Equal(JobStatus.Queued, job.Status);
    }

    [Fact]
    public async Task Run_UnknownJob_IsNotFound()
    {
        var result = await RunAsync(Guid.NewGuid());

        Assert.Equal("job.not_found", result.Error.Code);
    }

    [Fact]
    public async Task Run_SaveLostInATask_LeavesTheJobRunningAndLogsTheCodeOnly()
    {
        var job = AddJob();
        _repository.SaveResult = Error.Conflict(IJobRepository.ConcurrencyConflictCode, "Changed by someone else.");

        var result = await RunAsync(job.Id);

        Assert.Equal(IJobRepository.ConcurrencyConflictCode, result.Error.Code);
        Assert.Equal(JobStatus.Running, job.Status);
        Assert.Empty(_client.StartRequests);
        Assert.Equal($"Job {job.Id} was not run to its end: job.concurrency_conflict", Assert.Single(_logger.Collector.GetSnapshot()).Message);
    }
}
