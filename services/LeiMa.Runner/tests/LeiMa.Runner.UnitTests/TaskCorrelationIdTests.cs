using System.Reflection;
using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskCorrelationId"/>: the id that ties the calls of one run of a task together.</summary>
public class TaskCorrelationIdTests
{
    private static readonly Guid JobId = Guid.Parse("0198a2f0-4b1c-7d3e-9a10-5c2f6e8b1a44");

    private static JobTask[] TasksOfAJob()
    {
        var definitions = new[] { new TaskDefinition("a", JsonDocument.Parse("{}").RootElement), new TaskDefinition("b", JsonDocument.Parse("{}").RootElement) };
        return [.. Job.Create("Sync", null, definitions).Value.Tasks];
    }

    private static void SetRun(JobTask task, int run) =>
        typeof(JobTask).GetProperty(nameof(JobTask.Run))!.SetValue(task, run, BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);

    [Fact]
    public void For_IsTheJobIdThePositionAndTheRun()
    {
        var task = TasksOfAJob()[1];

        Assert.Equal("0198a2f0-4b1c-7d3e-9a10-5c2f6e8b1a44-2-1", TaskCorrelationId.For(JobId, task));
    }

    [Fact]
    public void For_SameTaskAndRunAgain_GivesTheSameIdForEveryCallOfTheRun()
    {
        var task = TasksOfAJob()[0];

        Assert.Equal(TaskCorrelationId.For(JobId, task), TaskCorrelationId.For(JobId, task));
    }

    [Fact]
    public void For_TwoTasksOfOneJobOrTheSameTaskOfTwoJobs_GiveDifferentIds()
    {
        var tasks = TasksOfAJob();

        Assert.NotEqual(TaskCorrelationId.For(JobId, tasks[0]), TaskCorrelationId.For(JobId, tasks[1]));
        Assert.NotEqual(TaskCorrelationId.For(JobId, tasks[0]), TaskCorrelationId.For(Guid.NewGuid(), tasks[0]));
    }

    [Fact]
    public void For_AfterARestartRaisedTheRun_GivesANewId()
    {
        var task = TasksOfAJob()[0];
        var firstRun = TaskCorrelationId.For(JobId, task);

        SetRun(task, 2);

        Assert.Equal("0198a2f0-4b1c-7d3e-9a10-5c2f6e8b1a44-1-2", TaskCorrelationId.For(JobId, task));
        Assert.NotEqual(firstRun, TaskCorrelationId.For(JobId, task));
    }

    [Fact]
    public void For_LargeRunNumber_KeepsTheIdWithinWhatTheCorrelationMiddlewareAccepts()
    {
        var task = TasksOfAJob()[0];
        SetRun(task, 99_999);

        var id = TaskCorrelationId.For(JobId, task);

        Assert.InRange(id.Length, 1, 64);
        Assert.All(id, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c == '-'));
    }

    [Fact]
    public void For_NullTask_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => TaskCorrelationId.For(JobId, null!));
    }
}
