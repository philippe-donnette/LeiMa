using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the use case that creates a job: validation by the domain, then storing it.</summary>
public class CreateJobTests
{
    private readonly FakeJobRepository _repository = new();

    private FakeTaskProvider _taskProvider = new();

    private readonly FakeLogger<CreateJob> _logger = new();

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private static CreateTaskCommand NewTask(string type = "provider.sync", string parameters = """{"customerId":"c-1"}""", int? timeoutSeconds = null) =>
        new(type, Json(parameters), timeoutSeconds);

    private static CreateJobCommand Command(params CreateTaskCommand?[] tasks) =>
        new("Nightly sync", "Copies customers", tasks.Length == 0 ? [NewTask()] : tasks);

    private Task<Result<JobDetails>> ExecuteAsync(CreateJobCommand command, CancellationToken cancellationToken = default, JobLimits? limits = null) =>
        new CreateJob(_repository, _taskProvider, limits ?? JobLimits.Default, _logger).ExecuteAsync(command, cancellationToken);

    private void AssertRefusedAndNothingStored(Result<JobDetails> result, string code)
    {
        Assert.True(result.IsFailure, "The request should have been refused.");
        Assert.Equal(code, result.Error.Code);
        Assert.Empty(_repository.Added);
        Assert.Equal(0, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_ValidRequest_StoresAQueuedJobAndReturnsIt()
    {
        var result = await ExecuteAsync(Command(NewTask("a", timeoutSeconds: 90), NewTask("b", """{"id":"{{tasks.1.output.id}}"}""")));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var stored = Assert.Single(_repository.Added);
        Assert.Equal(1, _repository.SaveCount);
        var details = result.Value;
        Assert.Equal(stored.Id, details.Id);
        Assert.Equal("Nightly sync", details.Name);
        Assert.Equal("Copies customers", details.Description);
        Assert.Equal("Queued", details.Status);
        Assert.Equal([1, 2], details.Tasks.Select(t => t.Position));
        Assert.Equal(["a", "b"], details.Tasks.Select(t => t.TaskType));
        Assert.All(details.Tasks, task => Assert.Equal("Pending", task.Status));
    }

    [Fact]
    public async Task Execute_TimeoutInSeconds_IsStoredAsATimeSpanAndReturnedInSeconds()
    {
        var result = await ExecuteAsync(Command(NewTask(timeoutSeconds: 90), NewTask()));

        var stored = Assert.Single(_repository.Added);
        Assert.Equal(TimeSpan.FromSeconds(90), stored.Tasks[0].Timeout);
        Assert.Null(stored.Tasks[1].Timeout);
        Assert.Equal(90, result.Value.Tasks[0].TimeoutSeconds);
        Assert.Null(result.Value.Tasks[1].TimeoutSeconds);
    }

    [Fact]
    public async Task Execute_Parameters_ComeBackUnchangedPlaceholdersIncluded()
    {
        const string second = """{"customerId":"{{tasks.1.output.items[0].id}}","count":3}""";

        var result = await ExecuteAsync(Command(NewTask(), NewTask("b", second)));

        Assert.True(JsonElement.DeepEquals(Json(second), result.Value.Tasks[1].Parameters));
    }

    [Fact]
    public async Task Execute_TaskOfAnUnknownType_IsRefusedNamingTheTaskAndTheTypeAndNothingIsStored()
    {
        _taskProvider = new FakeTaskProvider("a", "b");

        var result = await ExecuteAsync(Command(NewTask("a"), NewTask("nope"), NewTask("b")));

        AssertRefusedAndNothingStored(result, "task.type_unknown");
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal("Task 2: No task type 'nope' is configured.", result.Error.Message);
    }

    [Fact]
    public async Task Execute_SeveralUnknownTypes_ReportsTheFirstTask()
    {
        _taskProvider = new FakeTaskProvider("a");

        var result = await ExecuteAsync(Command(NewTask("a"), NewTask("x"), NewTask("y")));

        Assert.StartsWith("Task 2:", result.Error.Message);
        Assert.Equal(["a", "x"], _taskProvider.Lookups);
    }

    [Fact]
    public async Task Execute_TypeWithSurroundingSpaces_IsLookedUpTrimmedAsItIsStored()
    {
        _taskProvider = new FakeTaskProvider("a");

        var result = await ExecuteAsync(Command(NewTask("  a ")));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(["a"], _taskProvider.Lookups);
    }

    [Fact]
    public async Task Execute_RequestThatBreaksAnotherRule_IsRefusedForThatRuleBeforeTheTypesAreLookedUp()
    {
        _taskProvider = new FakeTaskProvider();

        var result = await ExecuteAsync(new CreateJobCommand(" ", null, [NewTask("nope")]));

        AssertRefusedAndNothingStored(result, "job.name_required");
        Assert.Empty(_taskProvider.Lookups);
    }

    [Fact]
    public async Task Execute_UnknownType_IsLoggedWithTheCodeOnlyNotTheType()
    {
        _taskProvider = new FakeTaskProvider("other");

        await ExecuteAsync(Command(NewTask("secret.type")));

        var entry = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Contains("task.type_unknown", entry.Message);
        Assert.DoesNotContain("secret.type", entry.Message);
    }

    [Fact]
    public async Task Execute_TheCancellationToken_ReachesTheRepository()
    {
        using var source = new CancellationTokenSource();

        await ExecuteAsync(Command(), source.Token);

        Assert.Equal(source.Token, _repository.LastToken);
    }

    [Fact]
    public async Task Execute_EmptyName_IsRefusedAndNothingIsStored()
    {
        var result = await ExecuteAsync(new CreateJobCommand("  ", null, [NewTask()]));

        AssertRefusedAndNothingStored(result, "job.name_required");
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public async Task Execute_NoTasksOrAMissingList_IsRefused()
    {
        AssertRefusedAndNothingStored(await ExecuteAsync(new CreateJobCommand("Sync", null, [])), "job.tasks_required");
        AssertRefusedAndNothingStored(await ExecuteAsync(new CreateJobCommand("Sync", null, null)), "job.tasks_required");
    }

    [Fact]
    public async Task Execute_ATaskThatIsNull_IsRefusedNamingItsPosition()
    {
        var result = await ExecuteAsync(Command(NewTask(), null));

        AssertRefusedAndNothingStored(result, "task.required");
        Assert.Contains("Task 2", result.Error.Message);
    }

    [Fact]
    public async Task Execute_TaskWithoutType_IsRefused()
    {
        var result = await ExecuteAsync(new CreateJobCommand("Sync", null, [new CreateTaskCommand(null, Json("{}"))]));

        AssertRefusedAndNothingStored(result, "task.type_required");
    }

    [Fact]
    public async Task Execute_TaskWithoutParameters_IsStoredWithAnEmptyObject()
    {
        var result = await ExecuteAsync(new CreateJobCommand("Sync", null, [new CreateTaskCommand("a", default)]));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(JsonValueKind.Object, result.Value.Tasks[0].Parameters.ValueKind);
        Assert.Empty(result.Value.Tasks[0].Parameters.EnumerateObject());
        Assert.Single(_repository.Added);
    }

    [Fact]
    public async Task Execute_ParametersNotAnObject_AreRefused()
    {
        var result = await ExecuteAsync(new CreateJobCommand("Sync", null, [new CreateTaskCommand("a", Json("[1]"))]));

        AssertRefusedAndNothingStored(result, "task.parameters_invalid");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Execute_TimeoutNotPositive_IsRefused(int seconds)
    {
        var result = await ExecuteAsync(Command(NewTask(timeoutSeconds: seconds)));

        AssertRefusedAndNothingStored(result, "task.timeout_invalid");
    }

    [Fact]
    public async Task Execute_TimeoutAboveTheConfiguredMaximum_IsRefusedAndNothingIsStored()
    {
        var limits = new JobLimits(10, TimeSpan.FromMinutes(5));

        var tooLong = await ExecuteAsync(Command(NewTask(timeoutSeconds: 301)), limits: limits);
        AssertRefusedAndNothingStored(tooLong, "task.timeout_too_long");

        var atMaximum = await ExecuteAsync(Command(NewTask(timeoutSeconds: 300)), limits: limits);
        Assert.True(atMaximum.IsSuccess, atMaximum.IsFailure ? atMaximum.Error.Message : null);
    }

    [Fact]
    public async Task Execute_TimeoutBeyondTheDefaultMaximum_IsRefusedWithoutOverflow()
    {
        var result = await ExecuteAsync(Command(NewTask(timeoutSeconds: int.MaxValue)));

        AssertRefusedAndNothingStored(result, "task.timeout_too_long");
    }

    [Fact]
    public async Task Execute_MoreTasksThanTheConfiguredMaximum_IsRefused()
    {
        var result = await ExecuteAsync(Command(NewTask(), NewTask(), NewTask()), limits: new JobLimits(2, TimeSpan.FromHours(1)));

        AssertRefusedAndNothingStored(result, "job.too_many_tasks");
    }

    [Fact]
    public async Task Execute_PlaceholderToALaterTask_IsRefusedAndNothingIsStored()
    {
        var result = await ExecuteAsync(Command(NewTask("a", """{"id":"{{tasks.2.output.id}}"}"""), NewTask()));

        AssertRefusedAndNothingStored(result, Job.PlaceholderReferenceInvalidCode);
    }

    [Fact]
    public async Task Execute_SaveFails_ReturnsThatError()
    {
        _repository.SaveResult = Error.Conflict(IJobRepository.ConcurrencyConflictCode, "changed by someone else");

        var result = await ExecuteAsync(Command());

        Assert.True(result.IsFailure);
        Assert.Equal(IJobRepository.ConcurrencyConflictCode, result.Error.Code);
    }

    [Fact]
    public async Task Execute_CreatedJob_LogsOneInformationWithTheIdAndTheTaskCount()
    {
        var result = await ExecuteAsync(Command(NewTask(), NewTask()));

        var record = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Equal($"Created job {result.Value.Id} with 2 tasks", record.Message);
    }

    [Fact]
    public async Task Execute_RefusedRequest_LogsTheErrorCodeButNothingFromTheRequest()
    {
        var command = new CreateJobCommand("  ", "private description", [NewTask(parameters: """{"token":"s3cr3t-value"}""")]);

        await ExecuteAsync(command);

        var record = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Equal("Refused a new job: job.name_required", record.Message);
        Assert.DoesNotContain("s3cr3t-value", record.Message);
        Assert.DoesNotContain("private description", record.Message);
    }

    [Fact]
    public async Task Execute_SaveFails_LogsAWarningWithTheErrorCode()
    {
        _repository.SaveResult = Error.Conflict(IJobRepository.ConcurrencyConflictCode, "changed by someone else");

        await ExecuteAsync(Command());

        var record = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Contains(IJobRepository.ConcurrencyConflictCode, record.Message);
    }

    [Fact]
    public async Task Execute_NullCommand_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => new CreateJob(_repository, _taskProvider, JobLimits.Default, _logger).ExecuteAsync(null!, CancellationToken.None));
    }
}
