using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskStatusReport"/>: the three answers a provider's status endpoint can give.</summary>
public class TaskStatusReportTests
{
    [Fact]
    public void Running_HasNeitherOutputNorError()
    {
        var report = TaskStatusReport.Running();

        Assert.Equal(ProviderTaskState.Running, report.State);
        Assert.Equal(JsonValueKind.Undefined, report.Output.ValueKind);
        Assert.Null(report.ErrorCode);
        Assert.Null(report.ErrorMessage);
    }

    [Theory]
    [InlineData("""{"items":[1]}""")]
    [InlineData("null")]
    [InlineData("42")]
    public void Succeeded_KeepsTheOutputWhateverItsKind(string json)
    {
        var report = TaskStatusReport.Succeeded(JsonDocument.Parse(json).RootElement);

        Assert.Equal(ProviderTaskState.Succeeded, report.State);
        Assert.Equal(json, report.Output.GetRawText());
        Assert.Null(report.ErrorCode);
    }

    [Fact]
    public void Succeeded_NoOutputValue_Throws()
    {
        Assert.Throws<ArgumentException>(() => TaskStatusReport.Succeeded(default));
    }

    [Fact]
    public void Failed_KeepsWhatTheProviderSent()
    {
        var report = TaskStatusReport.Failed("quota", "Quota exceeded.");

        Assert.Equal(ProviderTaskState.Failed, report.State);
        Assert.Equal("quota", report.ErrorCode);
        Assert.Equal("Quota exceeded.", report.ErrorMessage);
        Assert.Equal(JsonValueKind.Undefined, report.Output.ValueKind);
    }

    [Fact]
    public void Failed_WithoutCodeOrMessage_IsStillAFailure()
    {
        var report = TaskStatusReport.Failed(null, null);

        Assert.Equal(ProviderTaskState.Failed, report.State);
        Assert.Null(report.ErrorCode);
        Assert.Null(report.ErrorMessage);
    }
}
