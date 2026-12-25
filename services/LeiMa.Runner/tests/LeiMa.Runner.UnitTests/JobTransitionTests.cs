using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests how a <see cref="Job"/> moves from queued to running to its result.</summary>
public class JobTransitionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddMinutes(5);
    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement;

    private static Job QueuedJob()
    {
        var task = new TaskDefinition("provider.sync", Empty);
        return Job.Create("Nightly sync", null, [task, task]).Value;
    }

    private static Job RunningJob()
    {
        var job = QueuedJob();
        job.Start(Now);
        return job;
    }

    private static void SucceedTask(JobTask task)
    {
        task.Start(Now);
        task.Succeed(Empty, JobTask.DefaultMaxOutputBytes, Now);
    }

    private static void AssertRefused(Result result, Job job, JobStatus status, DateTimeOffset? startedAt)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(Job.InvalidStateCode, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal(status, job.Status);
        Assert.Equal(startedAt, job.StartedAt);
        Assert.Null(job.FinishedAt);
    }

    [Fact]
    public void Start_QueuedJob_IsRunningWithItsStartTime()
    {
        var job = QueuedJob();

        var result = job.Start(Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobStatus.Running, job.Status);
        Assert.Equal(Now, job.StartedAt);
        Assert.Null(job.FinishedAt);
    }

    [Fact]
    public void Start_RunningJob_IsRefusedAndKeepsTheFirstStartTime()
    {
        var job = RunningJob();

        AssertRefused(job.Start(Later), job, JobStatus.Running, Now);
    }

    [Fact]
    public void Succeed_WhenEveryTaskSucceeded_FinishesTheJob()
    {
        var job = RunningJob();
        SucceedTask(job.Tasks[0]);
        SucceedTask(job.Tasks[1]);

        var result = job.Succeed(Later);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.Equal(Later, job.FinishedAt);
    }

    [Fact]
    public void Succeed_WithATaskThatHasNotSucceeded_IsRefused()
    {
        var job = RunningJob();
        SucceedTask(job.Tasks[0]);

        AssertRefused(job.Succeed(Later), job, JobStatus.Running, Now);
    }

    [Fact]
    public void Fail_AfterATaskFailed_FinishesTheJobAndLeavesLaterTasksPending()
    {
        var job = RunningJob();
        job.Tasks[0].Fail("quota", "Out of quota", Now);

        var result = job.Fail(Later);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal(Later, job.FinishedAt);
        Assert.Equal(JobTaskStatus.Pending, job.Tasks[1].Status);
    }

    [Fact]
    public void Fail_WithoutAFailedTask_IsRefused()
    {
        var job = RunningJob();

        AssertRefused(job.Fail(Later), job, JobStatus.Running, Now);
    }

    [Fact]
    public void SucceedAndFail_QueuedJob_AreRefused()
    {
        var job = QueuedJob();

        AssertRefused(job.Succeed(Later), job, JobStatus.Queued, null);
        AssertRefused(job.Fail(Later), job, JobStatus.Queued, null);
    }

    [Fact]
    public void Moves_FinishedJob_AreRefusedAndKeepItsResult()
    {
        var job = RunningJob();
        job.Tasks[0].Fail("quota", "Out of quota", Now);
        job.Fail(Later);

        foreach (var result in new[] { job.Start(Later.AddHours(1)), job.Succeed(Later.AddHours(1)), job.Fail(Later.AddHours(1)) })
        {
            Assert.Equal(Job.InvalidStateCode, result.Error.Code);
        }

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal(Now, job.StartedAt);
        Assert.Equal(Later, job.FinishedAt);
    }
}
