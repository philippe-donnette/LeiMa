using System.Reflection;
using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the use case that soft deletes a job.</summary>
public class DeleteJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 9, 30, 0, TimeSpan.Zero);

    private readonly FakeJobRepository _repository = new();

    private readonly TestClock _clock = new(Now);

    private readonly FakeLogger<DeleteJob> _logger = new();

    /// <summary>Stores a job in the fake repository, in the given status; nothing in the domain moves a job there yet, so the test sets it directly.</summary>
    private Job StoredJob(JobStatus status)
    {
        var task = new TaskDefinition("provider.sync", JsonDocument.Parse("{}").RootElement);
        var job = Job.Create("Nightly sync", null, [task]).Value;
        typeof(Job).GetProperty(nameof(Job.Status))!.SetValue(job, status, BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);
        _repository.Add(job);
        return job;
    }

    private Task<Result> ExecuteAsync(Guid id, CancellationToken cancellationToken = default, bool hard = false) =>
        new DeleteJob(_repository, _clock, _logger).ExecuteAsync(id, hard, cancellationToken);

    [Fact]
    public async Task Execute_FailedJob_IsMarkedDeletedAtTheCurrentTimeAndSaved()
    {
        var job = StoredJob(JobStatus.Failed);

        var result = await ExecuteAsync(job.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(Now, job.DeletedAt);
        Assert.Equal(1, _repository.SaveCount);
        Assert.Empty(_repository.Removed);
    }

    [Fact]
    public async Task Execute_UnknownJob_ReturnsNotFoundAndSavesNothing()
    {
        var result = await ExecuteAsync(Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal("job.not_found", result.Error.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal(0, _repository.SaveCount);
    }

    [Theory]
    [InlineData(JobStatus.Queued)]
    [InlineData(JobStatus.Running)]
    public async Task Execute_QueuedOrRunningJob_IsRefusedAndNothingIsSaved(JobStatus status)
    {
        var job = StoredJob(status);

        var result = await ExecuteAsync(job.Id);

        Assert.True(result.IsFailure);
        Assert.Equal(Job.NotDeletableCode, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Null(job.DeletedAt);
        Assert.Equal(0, _repository.SaveCount);
    }

    [Fact]
    public async Task Execute_JobThatIsAlreadyDeleted_SucceedsAndKeepsTheFirstDeletionTime()
    {
        var job = StoredJob(JobStatus.Succeeded);
        await ExecuteAsync(job.Id);
        _clock.Now = Now.AddHours(2);

        var result = await ExecuteAsync(job.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(Now, job.DeletedAt);
    }

    [Fact]
    public async Task Execute_SaveLosesToAnotherWriter_ReturnsTheConcurrencyConflict()
    {
        var job = StoredJob(JobStatus.Stopped);
        _repository.SaveResult = Error.Conflict(IJobRepository.ConcurrencyConflictCode, "changed by someone else");

        var result = await ExecuteAsync(job.Id);

        Assert.True(result.IsFailure);
        Assert.Equal(IJobRepository.ConcurrencyConflictCode, result.Error.Code);
    }

    [Fact]
    public async Task Execute_PassesTheCancellationTokenOn()
    {
        var job = StoredJob(JobStatus.Cancelled);
        using var source = new CancellationTokenSource();

        await ExecuteAsync(job.Id, source.Token);

        Assert.Equal(source.Token, _repository.LastToken);
    }

    [Fact]
    public async Task Execute_DeletedJob_LogsOneInformationWithTheIdOnly()
    {
        var job = StoredJob(JobStatus.Failed);

        await ExecuteAsync(job.Id);

        var record = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Equal($"Deleted job {job.Id}", record.Message);
    }

    [Fact]
    public async Task Execute_RefusedJob_LogsTheIdAndTheErrorCode()
    {
        var job = StoredJob(JobStatus.Running);

        await ExecuteAsync(job.Id);

        var record = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal($"Job {job.Id} was not deleted: job.not_deletable", record.Message);
    }

    [Fact]
    public async Task ExecuteHard_SoftDeletedJob_IsRemovedAndSaved()
    {
        var job = StoredJob(JobStatus.Failed);
        await ExecuteAsync(job.Id);

        var result = await ExecuteAsync(job.Id, hard: true);

        Assert.True(result.IsSuccess);
        Assert.Same(job, Assert.Single(_repository.Removed));
        Assert.Equal(2, _repository.SaveCount);
        Assert.Empty(_repository.Added);
    }

    [Fact]
    public async Task ExecuteHard_LiveJob_IsRefusedWithAConflictAndKept()
    {
        var job = StoredJob(JobStatus.Failed);

        var result = await ExecuteAsync(job.Id, hard: true);

        Assert.True(result.IsFailure);
        Assert.Equal(DeleteJob.NotSoftDeletedCode, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Contains("hard=true", result.Error.Message);
        Assert.Empty(_repository.Removed);
        Assert.Equal(0, _repository.SaveCount);
        Assert.Null(job.DeletedAt);
    }

    [Fact]
    public async Task ExecuteHard_QueuedJob_IsRefusedAsNotSoftDeleted()
    {
        var job = StoredJob(JobStatus.Queued);

        var result = await ExecuteAsync(job.Id, hard: true);

        Assert.Equal(DeleteJob.NotSoftDeletedCode, result.Error.Code);
        Assert.Empty(_repository.Removed);
    }

    [Fact]
    public async Task ExecuteHard_UnknownJob_ReturnsNotFound()
    {
        var result = await ExecuteAsync(Guid.NewGuid(), hard: true);

        Assert.Equal("job.not_found", result.Error.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal(0, _repository.SaveCount);
    }

    [Fact]
    public async Task ExecuteHard_SaveLosesToAnotherWriter_ReturnsTheConcurrencyConflict()
    {
        var job = StoredJob(JobStatus.Stopped);
        await ExecuteAsync(job.Id);
        _repository.SaveResult = Error.Conflict(IJobRepository.ConcurrencyConflictCode, "changed by someone else");

        var result = await ExecuteAsync(job.Id, hard: true);

        Assert.True(result.IsFailure);
        Assert.Equal(IJobRepository.ConcurrencyConflictCode, result.Error.Code);
    }

    [Fact]
    public async Task ExecuteHard_RemovedJob_LogsTheIdOnly()
    {
        var job = StoredJob(JobStatus.Succeeded);
        await ExecuteAsync(job.Id);
        _logger.Collector.Clear();

        await ExecuteAsync(job.Id, hard: true);

        var record = Assert.Single(_logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Equal($"Removed job {job.Id} for good", record.Message);
    }

    /// <summary>A clock that shows the time the test sets.</summary>
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
