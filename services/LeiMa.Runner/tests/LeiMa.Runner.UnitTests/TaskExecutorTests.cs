using System.Reflection;
using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskExecutor"/>, one step at a time as the executor grows: finding the task, then starting it.</summary>
public class TaskExecutorTests
{
    private readonly FakeJobRepository _repository = new();

    private readonly FakeTaskClient _client = new();

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));

    private readonly FakeLogger<TaskExecutor> _logger = new();

    private FakeTaskProvider _taskProvider = new();

    private TaskExecutor Executor => new(_repository, _taskProvider, _client, _clock, _logger);

    private Job AddJob(int taskCount = 2)
    {
        var definitions = Enumerable.Range(1, taskCount).Select(index => new TaskDefinition($"type.{index}", JsonDocument.Parse($$"""{"n":{{index}}}""").RootElement)).ToList();
        var job = Job.Create("Sync", null, definitions).Value;
        _repository.Add(job);
        return job;
    }

    private static void SetStatus(JobTask task, JobTaskStatus status) =>
        typeof(JobTask).GetProperty(nameof(JobTask.Status))!.SetValue(task, status, BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);

    [Fact]
    public async Task Execute_UnknownJob_IsNotFound()
    {
        var result = await Executor.ExecuteAsync(Guid.NewGuid(), 1, CancellationToken.None);

        Assert.Equal("job.not_found", result.Error.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(-1)]
    public async Task Execute_PositionThatNoTaskHas_IsNotFound(int position)
    {
        var job = AddJob(taskCount: 2);

        var result = await Executor.ExecuteAsync(job.Id, position, CancellationToken.None);

        Assert.Equal(TaskExecutor.TaskNotFoundCode, result.Error.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal($"The job has no task at position {position}.", result.Error.Message);
        Assert.Empty(_client.StartRequests);
    }

    [Fact]
    public async Task Execute_NotFound_IsLoggedWithTheIdsAndTheCodeOnly()
    {
        var job = AddJob();

        await Executor.ExecuteAsync(job.Id, 9, CancellationToken.None);

        var entry = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal($"Task 9 of job {job.Id} was not executed: task.not_found", entry.Message);
    }

    [Fact]
    public async Task Execute_PendingTask_IsStartedOnTheProviderAndKeepsTheExecutionId()
    {
        var job = AddJob();
        var task = job.Tasks[1];

        var result = await Executor.ExecuteAsync(job.Id, 2, CancellationToken.None);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(JobTaskStatus.Running, task.Status);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Equal(_clock.GetUtcNow(), task.StartedAt);
        Assert.Equal(JobTaskStatus.Pending, job.Tasks[0].Status);
    }

    [Fact]
    public async Task Execute_PendingTask_SendsTheParametersTheActionUrlTheIdempotencyKeyAndTheJobAsCorrelationId()
    {
        var job = AddJob();

        await Executor.ExecuteAsync(job.Id, 2, CancellationToken.None);

        var request = Assert.Single(_client.StartRequests);
        Assert.Equal(new Uri("https://provider.example.com/tasks"), request.ActionUrl);
        Assert.Equal("""{"n":2}""", request.Parameters.GetRawText());
        Assert.Equal(IdempotencyKey.For(job.Tasks[1]), request.IdempotencyKey);
        Assert.Equal(job.Id.ToString(), request.CorrelationId);
        Assert.Equal(["type.2"], _taskProvider.Lookups);
    }

    [Fact]
    public async Task Execute_PendingTask_IsSavedAsRunningBeforeTheProviderIsCalledAndAgainWithTheExecutionId()
    {
        var job = AddJob();
        var savesAtTheCall = -1;
        var statusAtTheCall = JobTaskStatus.Pending;
        _client.OnStart = _ =>
        {
            savesAtTheCall = _repository.SaveCount;
            statusAtTheCall = job.Tasks[0].Status;
        };

        await Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal(1, savesAtTheCall);
        Assert.Equal(JobTaskStatus.Running, statusAtTheCall);
        Assert.Equal(2, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_TheCancellationToken_ReachesTheProvider()
    {
        var job = AddJob();
        using var source = new CancellationTokenSource();

        await Executor.ExecuteAsync(job.Id, 1, source.Token);

        Assert.Equal(source.Token, _client.LastStartToken);
        Assert.Equal(source.Token, _repository.LastToken);
    }

    [Fact]
    public async Task Execute_TaskTypeThatIsNotConfigured_FailsTheTaskWithoutCallingTheProvider()
    {
        _taskProvider = new FakeTaskProvider("other");
        var job = AddJob();

        var result = await Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal("task.type_unknown", task.ErrorCode);
        Assert.Equal("No task type 'type.1' is configured.", task.ErrorMessage);
        Assert.Equal(_clock.GetUtcNow(), task.FinishedAt);
        Assert.Empty(_client.StartRequests);
        Assert.Equal(2, _repository.SaveCount);
    }

    [Theory]
    [InlineData(TaskCallFailureKind.Transient, TaskCallFailure.UnavailableCode)]
    [InlineData(TaskCallFailureKind.Permanent, TaskCallFailure.RejectedCode)]
    [InlineData(TaskCallFailureKind.Permanent, TaskCallFailure.InvalidResponseCode)]
    [InlineData(TaskCallFailureKind.NotFound, "provider.not_found")]
    public async Task Execute_StartCallThatFails_FailsTheTaskWithTheCodeAndMessageOfTheFailure(TaskCallFailureKind kind, string code)
    {
        _client.StartResult = TaskCallResult<string>.Fail(new TaskCallFailure(kind, code, "The provider said no."));
        var job = AddJob();

        var result = await Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(code, task.ErrorCode);
        Assert.Equal("The provider said no.", task.ErrorMessage);
        Assert.Null(task.ExecutionId);
        Assert.Equal(2, _repository.SaveCount);
    }

    [Theory]
    [InlineData(JobTaskStatus.Running)]
    [InlineData(JobTaskStatus.Succeeded)]
    [InlineData(JobTaskStatus.Failed)]
    [InlineData(JobTaskStatus.Cancelled)]
    public async Task Execute_TaskThatIsNotPending_IsLeftAloneWithoutCallingTheProvider(JobTaskStatus status)
    {
        var job = AddJob();
        SetStatus(job.Tasks[0], status);

        var result = await Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(status, job.Tasks[0].Status);
        Assert.Empty(_client.StartRequests);
        Assert.Empty(_taskProvider.Lookups);
        Assert.Equal(0, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_SaveThatLosesAgainstAnotherWriter_StopsAndGivesTheConflict()
    {
        _repository.SaveResult = Error.Conflict("job.concurrency_conflict", "Someone else changed the job.");
        var job = AddJob();

        var result = await Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal("job.concurrency_conflict", result.Error.Code);
        Assert.Empty(_client.StartRequests);
    }

    [Fact]
    public async Task Execute_Logs_TheStartAndTheFailureWithIdsAndCodesOnly()
    {
        _client.StartResult = TaskCallResult<string>.Fail(new TaskCallFailure(TaskCallFailureKind.Permanent, "provider.rejected", "secret detail"));
        var job = AddJob();

        await Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);

        var entry = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal($"Task 1 of job {job.Id} failed: provider.rejected", entry.Message);
        Assert.DoesNotContain("secret detail", entry.Message);
    }

    [Fact]
    public async Task Execute_StartedTask_IsLogged()
    {
        var job = AddJob();

        await Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);

        var entry = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal($"Task 1 of job {job.Id} was started on its provider", entry.Message);
    }
}
