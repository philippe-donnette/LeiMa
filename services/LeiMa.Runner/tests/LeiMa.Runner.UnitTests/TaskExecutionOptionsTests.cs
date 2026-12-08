using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskExecutionOptions"/>: its default and the values it refuses.</summary>
public class TaskExecutionOptionsTests
{
    [Fact]
    public void Default_IsAOneMegabyteOutput()
    {
        Assert.Equal(JobTask.DefaultMaxOutputBytes, TaskExecutionOptions.Default.MaxOutputBytes);
        Assert.Equal(1_048_576, TaskExecutionOptions.Default.MaxOutputBytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2048)]
    public void Create_ValidValue_KeepsIt(int bytes)
    {
        Assert.Equal(bytes, new TaskExecutionOptions(bytes).MaxOutputBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_OutputLimitBelowOne_Throws(int bytes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TaskExecutionOptions(bytes));
    }
}
