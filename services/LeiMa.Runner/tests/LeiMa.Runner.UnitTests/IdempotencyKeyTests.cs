using System.Reflection;
using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="IdempotencyKey"/>: the key that makes a repeated start call safe.</summary>
public class IdempotencyKeyTests
{
    private static JobTask[] TasksOfAJob()
    {
        var definitions = new[] { new TaskDefinition("a", JsonDocument.Parse("{}").RootElement), new TaskDefinition("b", JsonDocument.Parse("{}").RootElement) };
        return [.. Job.Create("Sync", null, definitions).Value.Tasks];
    }

    [Fact]
    public void For_NewTask_IsTheTaskIdAndRunOne()
    {
        var task = TasksOfAJob()[0];

        Assert.Equal($"{task.Id}:1", IdempotencyKey.For(task));
    }

    [Fact]
    public void For_TheSameTaskAgain_GivesTheSameKeyAsForARetryOrAResume()
    {
        var task = TasksOfAJob()[0];

        Assert.Equal(IdempotencyKey.For(task), IdempotencyKey.For(task));
    }

    [Fact]
    public void For_DifferentTasks_GiveDifferentKeys()
    {
        var tasks = TasksOfAJob();

        Assert.NotEqual(IdempotencyKey.For(tasks[0]), IdempotencyKey.For(tasks[1]));
    }

    [Fact]
    public void For_AfterARestartRaisedTheRun_GivesANewKey()
    {
        var task = TasksOfAJob()[0];
        var first = IdempotencyKey.For(task);

        typeof(JobTask).GetProperty(nameof(JobTask.Run))!.SetValue(task, 2, BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);

        Assert.Equal($"{task.Id}:2", IdempotencyKey.For(task));
        Assert.NotEqual(first, IdempotencyKey.For(task));
    }

    [Fact]
    public void For_NullTask_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => IdempotencyKey.For(null!));
    }
}
