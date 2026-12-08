using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskCallResult{T}"/>: the value of a call to a provider, or its failure.</summary>
public class TaskCallResultTests
{
    [Fact]
    public void Success_HasTheValueAndNoFailure()
    {
        var result = TaskCallResult<string>.Success("e-1");

        Assert.True(result.IsSuccess);
        Assert.Equal("e-1", result.Value);
        Assert.Null(result.Failure);
    }

    [Fact]
    public void Fail_HasTheFailureAndNoValue()
    {
        var failure = new TaskCallFailure(TaskCallFailureKind.Transient, TaskCallFailure.UnavailableCode, "The provider did not answer.");

        var result = TaskCallResult<string>.Fail(failure);

        Assert.False(result.IsSuccess);
        Assert.Same(failure, result.Failure);
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }

    [Fact]
    public void Fail_NullFailure_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => TaskCallResult<string>.Fail(null!));
    }
}
