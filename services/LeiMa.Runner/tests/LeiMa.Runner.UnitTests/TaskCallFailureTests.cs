using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskCallFailure"/>: a call to a provider that failed.</summary>
public class TaskCallFailureTests
{
    [Fact]
    public void Create_ValidValues_KeepsKindCodeAndMessage()
    {
        var failure = new TaskCallFailure(TaskCallFailureKind.NotFound, "provider.not_found", "Unknown execution.");

        Assert.Equal(TaskCallFailureKind.NotFound, failure.Kind);
        Assert.Equal("provider.not_found", failure.Code);
        Assert.Equal("Unknown execution.", failure.Message);
    }

    [Theory]
    [InlineData("", "message")]
    [InlineData("  ", "message")]
    [InlineData("code", "")]
    [InlineData("code", "  ")]
    public void Create_BlankCodeOrMessage_Throws(string code, string message)
    {
        Assert.Throws<ArgumentException>(() => new TaskCallFailure(TaskCallFailureKind.Permanent, code, message));
    }

    [Fact]
    public void Codes_AreStable()
    {
        Assert.Equal("provider.unavailable", TaskCallFailure.UnavailableCode);
        Assert.Equal("provider.rejected", TaskCallFailure.RejectedCode);
        Assert.Equal("provider.invalid_response", TaskCallFailure.InvalidResponseCode);
    }
}
