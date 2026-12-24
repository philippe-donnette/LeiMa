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

    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(5);

    private FakeTaskProvider _taskProvider = new();

    private TaskExecutionOptions _options = TaskExecutionOptions.Default;

    private TaskExecutor Executor => new(_repository, _taskProvider, _client, _clock, _options, _logger);

    private Job AddJob(int taskCount = 2, TimeSpan? timeout = null)
    {
        var definitions = Enumerable.Range(1, taskCount).Select(index => new TaskDefinition($"type.{index}", JsonDocument.Parse($$"""{"n":{{index}}}""").RootElement, timeout)).ToList();
        var job = Job.Create("Sync", null, definitions).Value;
        _repository.Add(job);
        return job;
    }

    private static void SetStatus(JobTask task, JobTaskStatus status) =>
        typeof(JobTask).GetProperty(nameof(JobTask.Status))!.SetValue(task, status, BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);

    /// <summary>Executes the task and moves the fake clock forward by the polling interval until the executor is done, so the waits take no real time.</summary>
    private async Task<Result> RunAsync(Guid jobId, int position, CancellationToken cancellationToken = default)
    {
        var running = Executor.ExecuteAsync(jobId, position, cancellationToken);
        for (var step = 0; step < 100 && !running.IsCompleted; step++)
        {
            _clock.Advance(PollingInterval);
            await Task.Yield();
        }

        return await running.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static TaskCallResult<TaskStatusReport> Report(TaskStatusReport report) => TaskCallResult<TaskStatusReport>.Success(report);

    [Fact]
    public async Task Execute_UnknownJob_IsNotFound()
    {
        var result = await RunAsync(Guid.NewGuid(), 1, CancellationToken.None);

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

        var result = await RunAsync(job.Id, position, CancellationToken.None);

        Assert.Equal(TaskExecutor.TaskNotFoundCode, result.Error.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal($"The job has no task at position {position}.", result.Error.Message);
        Assert.Empty(_client.StartRequests);
    }

    [Fact]
    public async Task Execute_NotFound_IsLoggedWithTheIdsAndTheCodeOnly()
    {
        var job = AddJob();

        await RunAsync(job.Id, 9, CancellationToken.None);

        var entry = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal($"Task 9 of job {job.Id} was not executed: task.not_found", entry.Message);
    }

    [Fact]
    public async Task Execute_PendingTask_IsStartedOnTheProviderAndKeepsTheExecutionIdOnceItIsFinished()
    {
        var job = AddJob();
        var task = job.Tasks[1];
        var startedAt = _clock.GetUtcNow();

        var result = await RunAsync(job.Id, 2, CancellationToken.None);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Equal(startedAt, task.StartedAt);
        Assert.Equal(JobTaskStatus.Pending, job.Tasks[0].Status);
    }

    [Fact]
    public async Task Execute_PendingTask_SendsTheParametersTheActionUrlTheIdempotencyKeyAndTheTaskCorrelationId()
    {
        var job = AddJob();

        await RunAsync(job.Id, 2, CancellationToken.None);

        var request = Assert.Single(_client.StartRequests);
        Assert.Equal(new Uri("https://provider.example.com/tasks"), request.ActionUrl);
        Assert.Equal("""{"n":2}""", request.Parameters.GetRawText());
        Assert.Equal(IdempotencyKey.For(job.Tasks[1]), request.IdempotencyKey);
        Assert.Equal($"{job.Id}-2-1", request.CorrelationId);
        Assert.Equal(["type.2"], _taskProvider.Lookups);
    }

    /// <summary>A job whose second task has the given parameters; the first task has succeeded with an id in its output, unless told otherwise.</summary>
    private Job AddJobWithPlaceholders(string parameters, bool firstSucceeded = true)
    {
        var job = Job.Create("Sync", null, [
            new TaskDefinition("type.1", JsonDocument.Parse("{}").RootElement, null),
            new TaskDefinition("type.2", JsonDocument.Parse(parameters).RootElement, null),
        ]).Value;
        _repository.Add(job);
        if (firstSucceeded)
        {
            Assert.True(job.Tasks[0].Start(_clock.GetUtcNow()).IsSuccess);
            Assert.True(job.Tasks[0].Succeed(JsonDocument.Parse("""{"id":7}""").RootElement, 1000, _clock.GetUtcNow()).IsSuccess);
        }

        return job;
    }

    private const string Placeholders = """{"id":"{{tasks.1.output.id}}","note":"id {{tasks.1.output.id}}"}""";

    [Fact]
    public async Task Execute_ParametersWithPlaceholders_SendsTheValuesAndKeepsTheStoredParameters()
    {
        var job = AddJobWithPlaceholders(Placeholders);

        await RunAsync(job.Id, 2);

        Assert.Equal("""{"id":7,"note":"id 7"}""", Assert.Single(_client.StartRequests).Parameters.GetRawText());
        Assert.Equal(Placeholders, job.Tasks[1].Parameters.GetRawText());
    }

    [Theory]
    [InlineData("""{"id":"{{tasks.1.output.missing}}"}""", true)]
    [InlineData("""{"id":"{{tasks.1.output.id}}"}""", false)]
    public async Task Execute_PlaceholderThatCannotBeResolved_FailsTheTaskWithoutCallingTheProvider(string parameters, bool firstSucceeded)
    {
        var job = AddJobWithPlaceholders(parameters, firstSucceeded);

        var result = await RunAsync(job.Id, 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Failed, job.Tasks[1].Status);
        Assert.Equal(TaskFailureCodes.ParameterResolutionFailed, job.Tasks[1].ErrorCode);
        Assert.StartsWith("Task 2: ", job.Tasks[1].ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(_client.StartRequests);
    }

    [Fact]
    public async Task Execute_RunningTaskWithoutExecutionId_ResolvesAgain()
    {
        var job = AddJobWithPlaceholders(Placeholders);
        Assert.True(job.Tasks[1].Start(_clock.GetUtcNow()).IsSuccess);

        await RunAsync(job.Id, 2);

        Assert.Equal("""{"id":7,"note":"id 7"}""", Assert.Single(_client.StartRequests).Parameters.GetRawText());
    }

    [Fact]
    public async Task Execute_RunningTaskWithExecutionId_ResolvesNothing()
    {
        // Task 1 has not succeeded, which cannot happen for a started task: it makes any attempt to resolve fail the test.
        var job = AddJobWithPlaceholders(Placeholders, firstSucceeded: false);
        Assert.True(job.Tasks[1].Start(_clock.GetUtcNow()).IsSuccess);
        Assert.True(job.Tasks[1].SetExecutionId("e-1").IsSuccess);

        await RunAsync(job.Id, 2);

        Assert.Equal(JobTaskStatus.Succeeded, job.Tasks[1].Status);
        Assert.Empty(_client.StartRequests);
    }

    [Fact]
    public async Task Execute_PendingTask_IsSavedAsRunningBeforeTheProviderIsCalledThenWithTheExecutionIdThenWhenFinished()
    {
        var job = AddJob();
        var savesAtTheCall = -1;
        var statusAtTheCall = JobTaskStatus.Pending;
        _client.OnStart = _ =>
        {
            savesAtTheCall = _repository.SaveCount;
            statusAtTheCall = job.Tasks[0].Status;
        };

        await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal(1, savesAtTheCall);
        Assert.Equal(JobTaskStatus.Running, statusAtTheCall);
        Assert.Equal(3, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_TheCancellationToken_ReachesTheProvider()
    {
        var job = AddJob();
        using var source = new CancellationTokenSource();

        await RunAsync(job.Id, 1, source.Token);

        Assert.Equal(source.Token, _client.LastStartToken);
        Assert.Equal(source.Token, _repository.LastToken);
    }

    [Fact]
    public async Task Execute_TaskTypeThatIsNotConfigured_FailsTheTaskWithoutCallingTheProvider()
    {
        _taskProvider = new FakeTaskProvider("other");
        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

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

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(code, task.ErrorCode);
        Assert.Equal("The provider said no.", task.ErrorMessage);
        Assert.Null(task.ExecutionId);
        Assert.Equal(2, _repository.SaveCount);
    }

    [Theory]
    [InlineData(JobTaskStatus.Succeeded)]
    [InlineData(JobTaskStatus.Failed)]
    [InlineData(JobTaskStatus.Cancelled)]
    public async Task Execute_TaskThatIsFinished_IsLeftAloneWithoutCallingTheProvider(JobTaskStatus status)
    {
        var job = AddJob();
        SetStatus(job.Tasks[0], status);

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(status, job.Tasks[0].Status);
        Assert.Empty(_client.StartRequests);
        Assert.Empty(_client.StatusRequests);
        Assert.Empty(_taskProvider.Lookups);
        Assert.Equal(0, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_RunningTaskWithAnExecutionId_IsOnlyPolledAndNotStartedAgain()
    {
        var job = AddJob();
        var task = job.Tasks[0];
        task.Start(_clock.GetUtcNow());
        task.SetExecutionId("e-9");

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(_client.StartRequests);
        Assert.Equal("https://provider.example.com/tasks/e-9", _client.StatusRequests.Single().StatusUrl.ToString());
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal("e-9", task.ExecutionId);
    }

    [Fact]
    public async Task Execute_RunningTaskWithoutAnExecutionId_IsStartedAgainWithTheSameIdempotencyKey()
    {
        var job = AddJob();
        var task = job.Tasks[0];
        task.Start(_clock.GetUtcNow());

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(IdempotencyKey.For(task), _client.StartRequests.Single().IdempotencyKey);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
    }

    [Fact]
    public async Task Execute_RunningTaskPastItsDeadline_TimesOutOnTheFirstStatusCheck()
    {
        _client.DefaultStatusResult = Report(TaskStatusReport.Running());
        var job = AddJob();
        var task = job.Tasks[0];
        task.Start(_clock.GetUtcNow());
        task.SetExecutionId("e-9");
        _clock.Advance(TimeSpan.FromHours(2));

        await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal(TaskFailureCodes.TimedOut, task.ErrorCode);
        Assert.Single(_client.StatusRequests);
    }

    [Fact]
    public async Task Execute_SaveThatLosesAgainstAnotherWriter_StopsAndGivesTheConflict()
    {
        _repository.SaveResult = Error.Conflict("job.concurrency_conflict", "Someone else changed the job.");
        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal("job.concurrency_conflict", result.Error.Code);
        Assert.Empty(_client.StartRequests);
    }

    [Fact]
    public async Task Execute_Logs_TheStartAndTheFailureWithIdsAndCodesOnly()
    {
        _client.StartResult = TaskCallResult<string>.Fail(new TaskCallFailure(TaskCallFailureKind.Permanent, "provider.rejected", "secret detail"));
        var job = AddJob();

        await RunAsync(job.Id, 1, CancellationToken.None);

        var entry = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal($"Task 1 of job {job.Id} failed: provider.rejected", entry.Message);
        Assert.DoesNotContain("secret detail", entry.Message);
    }

    [Fact]
    public async Task Execute_StartedTask_IsLogged()
    {
        var job = AddJob();

        await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.Contains(_logger.Collector.GetSnapshot(), entry => entry.Message == $"Task 1 of job {job.Id} was started on its provider");
    }

    [Fact]
    public async Task Execute_StartedTask_WaitsThePollingIntervalBeforeTheFirstStatusCall()
    {
        var job = AddJob();

        var running = Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);
        Assert.False(running.IsCompleted);
        Assert.Empty(_client.StatusRequests);

        _clock.Advance(PollingInterval - TimeSpan.FromSeconds(1));
        Assert.Empty(_client.StatusRequests);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await running.WaitAsync(TimeSpan.FromSeconds(5));

        var request = Assert.Single(_client.StatusRequests);
        Assert.Equal(new Uri("https://provider.example.com/tasks/e-1"), request.StatusUrl);
        Assert.Equal($"{job.Id}-1-1", request.CorrelationId);
    }

    [Fact]
    public async Task Execute_ProviderStillRunning_PollsAgainEveryIntervalUntilItSucceedsAndStoresTheOutput()
    {
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Running()));
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Running()));
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Succeeded(JsonDocument.Parse("""{"id":"c-1"}""").RootElement)));
        var job = AddJob();
        var startedAt = _clock.GetUtcNow();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal("c-1", task.Output!.Value.GetProperty("id").GetString());
        Assert.Equal(3, _client.StatusRequests.Count);
        Assert.Equal(startedAt, task.StartedAt);
        Assert.Equal(startedAt + (3 * PollingInterval), task.FinishedAt);
        Assert.Single(_client.StartRequests);
    }

    [Fact]
    public async Task Execute_ProviderReportsFailure_FailsTheTaskWithTheProvidersCodeAndMessage()
    {
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Failed("quota", "Quota exceeded.")));
        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal("quota", task.ErrorCode);
        Assert.Equal("Quota exceeded.", task.ErrorMessage);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Null(task.Output);
        Assert.Equal(3, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_ProviderReportsFailureWithoutACode_FailsTheTaskWithTheUnknownCode()
    {
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Failed(null, null)));
        var job = AddJob();

        await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal(TaskFailureCodes.Unknown, job.Tasks[0].ErrorCode);
        Assert.Null(job.Tasks[0].ErrorMessage);
    }

    [Fact]
    public async Task Execute_StatusCallFailsTransiently_KeepsPollingUntilTheProviderAnswers()
    {
        var unavailable = new TaskCallFailure(TaskCallFailureKind.Transient, TaskCallFailure.UnavailableCode, "The provider did not answer.");
        _client.StatusResults.Enqueue(TaskCallResult<TaskStatusReport>.Fail(unavailable));
        _client.StatusResults.Enqueue(TaskCallResult<TaskStatusReport>.Fail(unavailable));
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Succeeded(JsonDocument.Parse("""{"id":"c-1"}""").RootElement)));
        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Succeeded, job.Tasks[0].Status);
        Assert.Equal(3, _client.StatusRequests.Count);
    }

    [Fact]
    public async Task Execute_ProviderStaysUnavailableUntilTheTypesDefaultTimeout_FailsTheTaskWithTimedOut()
    {
        _taskProvider.DefaultTimeout = TimeSpan.FromSeconds(30);
        _client.DefaultStatusResult = TaskCallResult<TaskStatusReport>.Fail(new TaskCallFailure(TaskCallFailureKind.Transient, TaskCallFailure.UnavailableCode, "The provider did not answer."));
        var job = AddJob();
        var startedAt = _clock.GetUtcNow();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(TaskFailureCodes.TimedOut, task.ErrorCode);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Equal(startedAt + TimeSpan.FromSeconds(30), task.FinishedAt);
    }

    [Fact]
    public async Task Execute_TaskWithItsOwnTimeout_UsesItInsteadOfTheTypesDefault()
    {
        _client.DefaultStatusResult = Report(TaskStatusReport.Running());
        var job = AddJob(timeout: TimeSpan.FromSeconds(20));

        await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal(TaskFailureCodes.TimedOut, job.Tasks[0].ErrorCode);
        Assert.InRange(_client.StatusRequests.Count, 3, 4);
    }

    [Fact]
    public async Task Execute_ProviderFinishesJustBeforeTheTimeout_SucceedsTheTask()
    {
        _taskProvider.DefaultTimeout = TimeSpan.FromSeconds(30);
        for (var poll = 0; poll < 4; poll++)
        {
            _client.StatusResults.Enqueue(Report(TaskStatusReport.Running()));
        }

        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Succeeded, job.Tasks[0].Status);
    }

    [Fact]
    public async Task Execute_StatusCallFailsPermanently_FailsTheTaskWithTheCodeOfTheCall()
    {
        var rejected = new TaskCallFailure(TaskCallFailureKind.Permanent, TaskCallFailure.RejectedCode, "The provider refused the call.");
        _client.StatusResults.Enqueue(TaskCallResult<TaskStatusReport>.Fail(rejected));
        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(TaskCallFailure.RejectedCode, task.ErrorCode);
        Assert.Equal("The provider refused the call.", task.ErrorMessage);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Single(_client.StatusRequests);
    }

    [Fact]
    public async Task Execute_ProviderDoesNotKnowTheExecution_FailsTheTaskWithExecutionNotFound()
    {
        var notFound = new TaskCallFailure(TaskCallFailureKind.NotFound, "provider.not_found", "Unknown execution.");
        _client.StatusResults.Enqueue(TaskCallResult<TaskStatusReport>.Fail(notFound));
        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Failed, job.Tasks[0].Status);
        Assert.Equal(TaskFailureCodes.ExecutionNotFound, job.Tasks[0].ErrorCode);
        Assert.Equal("Unknown execution.", job.Tasks[0].ErrorMessage);
        Assert.Single(_client.StatusRequests);
    }

    [Fact]
    public async Task Execute_OutputOverTheLimit_FailsTheTaskWithOutputTooLargeAndDoesNotStoreIt()
    {
        _options = new TaskExecutionOptions(5);
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Succeeded(JsonDocument.Parse("""{"id":"c-1"}""").RootElement)));
        var job = AddJob();

        var result = await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(TaskFailureCodes.OutputTooLarge, task.ErrorCode);
        Assert.Equal("The output is larger than 5 bytes.", task.ErrorMessage);
        Assert.Null(task.Output);
        Assert.Equal(3, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_OutputAtTheLimit_IsStored()
    {
        const string Output = """{"id":"c-1"}""";
        _options = new TaskExecutionOptions(Output.Length);
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Succeeded(JsonDocument.Parse(Output).RootElement)));
        var job = AddJob();

        await RunAsync(job.Id, 1, CancellationToken.None);

        Assert.Equal(JobTaskStatus.Succeeded, job.Tasks[0].Status);
        Assert.Equal(Output, job.Tasks[0].Output!.Value.GetRawText());
    }

    [Fact]
    public async Task Execute_FinishedTask_IsLogged()
    {
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Failed("quota", "Quota exceeded.")));
        var failed = AddJob();
        var succeeded = AddJob();

        await RunAsync(failed.Id, 1, CancellationToken.None);
        await RunAsync(succeeded.Id, 1, CancellationToken.None);

        var messages = _logger.Collector.GetSnapshot().Select(entry => entry.Message).ToList();
        Assert.Contains($"Task 1 of job {failed.Id} failed: quota", messages);
        Assert.Contains($"Task 1 of job {succeeded.Id} succeeded", messages);
    }

    [Fact]
    public async Task Execute_CancelledWhileWaitingForTheProvider_StopsWithoutFailingTheTask()
    {
        var job = AddJob();
        using var source = new CancellationTokenSource();
        var running = Executor.ExecuteAsync(job.Id, 1, source.Token);

        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(5)));
        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Running, task.Status);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Null(task.ErrorCode);
        Assert.Null(task.FinishedAt);
    }

    [Fact]
    public async Task Execute_CancelledDuringTheStartCall_StopsWithoutFailingTheTask()
    {
        var job = AddJob();
        using var source = new CancellationTokenSource();
        _client.OnStart = _ => source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(job.Id, 1, source.Token));

        var task = job.Tasks[0];
        Assert.Equal(JobTaskStatus.Running, task.Status);
        Assert.Null(task.ErrorCode);
    }

    [Fact]
    public async Task Execute_WholeRun_LogsNoParametersMessagesOrExecutionIds()
    {
        _client.StatusResults.Enqueue(Report(TaskStatusReport.Failed("quota", "secret-message")));
        var secretParameters = JsonDocument.Parse("""{"token":"secret-value"}""").RootElement;
        var failed = Job.Create("Sync", null, [new TaskDefinition("type.1", secretParameters)]).Value;
        var resumed = Job.Create("Sync", null, [new TaskDefinition("type.1", secretParameters)]).Value;
        _repository.Add(failed);
        _repository.Add(resumed);
        resumed.Tasks[0].Start(_clock.GetUtcNow());
        resumed.Tasks[0].SetExecutionId("secret-execution");
        _client.DefaultStatusResult = Report(TaskStatusReport.Running());

        await RunAsync(failed.Id, 1, CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(2));
        await RunAsync(resumed.Id, 1, CancellationToken.None);

        var messages = _logger.Collector.GetSnapshot().Select(entry => entry.Message).ToList();
        Assert.Contains($"Task 1 of job {failed.Id} failed: quota", messages);
        Assert.Contains($"Task 1 of job {resumed.Id} was already running and is resumed", messages);
        Assert.Contains($"Task 1 of job {resumed.Id} failed: TimedOut", messages);
        Assert.DoesNotContain(messages, message => message.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Execute_SaveThatLosesWhileFinishing_GivesTheConflict()
    {
        var job = AddJob();
        var running = Executor.ExecuteAsync(job.Id, 1, CancellationToken.None);
        _repository.SaveResult = Error.Conflict("job.concurrency_conflict", "Someone else changed the job.");

        _clock.Advance(PollingInterval);
        var result = await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("job.concurrency_conflict", result.Error.Code);
    }
}
