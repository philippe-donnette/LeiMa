using System.Reflection;
using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the rule for soft deleting a <see cref="Job"/>.</summary>
public class JobDeletionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 9, 30, 0, TimeSpan.Zero);

    /// <summary>Builds a job and puts it in the given status; nothing in the domain moves a job there yet, so the test sets it directly.</summary>
    private static Job JobWith(JobStatus status)
    {
        var task = new TaskDefinition("provider.sync", JsonDocument.Parse("{}").RootElement);
        var job = Job.Create("Nightly sync", null, [task]).Value;
        typeof(Job).GetProperty(nameof(Job.Status))!.SetValue(job, status, BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);
        return job;
    }

    [Theory]
    [InlineData(JobStatus.Stopped)]
    [InlineData(JobStatus.Succeeded)]
    [InlineData(JobStatus.Failed)]
    [InlineData(JobStatus.Cancelled)]
    public void Delete_JobThatIsNotQueuedOrRunning_SetsTheDeletionTimeAndKeepsTheStatus(JobStatus status)
    {
        var job = JobWith(status);

        var result = job.Delete(Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(Now, job.DeletedAt);
        Assert.Equal(status, job.Status);
    }

    [Fact]
    public void Delete_JobThatIsAlreadyDeleted_SucceedsAndKeepsTheFirstDeletionTime()
    {
        var job = JobWith(JobStatus.Failed);
        job.Delete(Now);

        var result = job.Delete(Now.AddHours(3));

        Assert.True(result.IsSuccess);
        Assert.Equal(Now, job.DeletedAt);
    }

    [Theory]
    [InlineData(JobStatus.Queued)]
    [InlineData(JobStatus.Running)]
    public void Delete_QueuedOrRunningJob_IsRefusedWithAConflictAndChangesNothing(JobStatus status)
    {
        var job = JobWith(status);

        var result = job.Delete(Now);

        Assert.True(result.IsFailure);
        Assert.Equal(Job.NotDeletableCode, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Contains("Stop or cancel it first", result.Error.Message);
        Assert.Null(job.DeletedAt);
        Assert.Equal(status, job.Status);
    }
}
