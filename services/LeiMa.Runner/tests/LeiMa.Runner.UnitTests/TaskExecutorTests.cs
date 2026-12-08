using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging.Testing;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskExecutor"/>, one step at a time as the executor grows: first finding the task to execute.</summary>
public class TaskExecutorTests
{
    private readonly FakeJobRepository _repository = new();

    private readonly FakeLogger<TaskExecutor> _logger = new();

    private TaskExecutor Executor => new(_repository, _logger);

    private Job AddJob(int taskCount = 2)
    {
        var definitions = Enumerable.Range(1, taskCount).Select(index => new TaskDefinition($"type.{index}", JsonDocument.Parse("{}").RootElement)).ToList();
        var job = Job.Create("Sync", null, definitions).Value;
        _repository.Add(job);
        return job;
    }

    [Fact]
    public async Task Execute_ExistingTask_IsFoundAndSucceeds()
    {
        var job = AddJob();

        var result = await Executor.ExecuteAsync(job.Id, 2, CancellationToken.None);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
    }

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
    }

    [Fact]
    public async Task Execute_NotFound_IsLoggedWithTheIdsAndTheCodeOnly()
    {
        var job = AddJob();

        await Executor.ExecuteAsync(job.Id, 9, CancellationToken.None);

        var entry = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal($"Task 9 of job {job.Id} was not executed: task.not_found", entry.Message);
    }
}
