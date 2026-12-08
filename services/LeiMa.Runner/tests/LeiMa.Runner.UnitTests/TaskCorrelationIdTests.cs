using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskCorrelationId"/>: the id that ties the calls of one task together.</summary>
public class TaskCorrelationIdTests
{
    private static readonly Guid JobId = Guid.Parse("0198a2f0-4b1c-7d3e-9a10-5c2f6e8b1a44");

    [Fact]
    public void For_IsTheJobIdAndThePosition()
    {
        Assert.Equal("0198a2f0-4b1c-7d3e-9a10-5c2f6e8b1a44-2", TaskCorrelationId.For(JobId, 2));
    }

    [Fact]
    public void For_SameTaskAgain_GivesTheSameIdForEveryCallOfTheTask()
    {
        Assert.Equal(TaskCorrelationId.For(JobId, 3), TaskCorrelationId.For(JobId, 3));
    }

    [Fact]
    public void For_TwoTasksOfOneJobOrTheSamePositionOfTwoJobs_GiveDifferentIds()
    {
        Assert.NotEqual(TaskCorrelationId.For(JobId, 1), TaskCorrelationId.For(JobId, 2));
        Assert.NotEqual(TaskCorrelationId.For(JobId, 1), TaskCorrelationId.For(Guid.NewGuid(), 1));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public void For_Position_KeepsTheIdWithinWhatTheCorrelationMiddlewareAccepts(int position)
    {
        var id = TaskCorrelationId.For(JobId, position);

        Assert.InRange(id.Length, 1, 64);
        Assert.All(id, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c == '-'));
    }
}
