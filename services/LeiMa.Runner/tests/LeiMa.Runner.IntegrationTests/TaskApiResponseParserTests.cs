using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests how the answers of a provider's task API are read, which needs no database.</summary>
public class TaskApiResponseParserTests
{
    private static void AssertInvalid(TaskCallFailure? failure)
    {
        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
        Assert.Equal(TaskCallFailure.InvalidResponseCode, failure.Code);
    }

    [Fact]
    public void ParseStart_ExecutionId_IsReturned()
    {
        var result = TaskApiResponseParser.ParseStart("""{ "executionId": "e-42", "other": 1 }""");

        Assert.True(result.IsSuccess);
        Assert.Equal("e-42", result.Value);
    }

    [Fact]
    public void ParseStart_ExecutionIdAtTheLimit_IsReturned()
    {
        var id = new string('x', 200);

        var result = TaskApiResponseParser.ParseStart($$"""{ "executionId": "{{id}}" }""");

        Assert.Equal(id, result.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "executionId": 42 }""")]
    [InlineData("""{ "executionId": null }""")]
    [InlineData("""{ "executionId": "" }""")]
    [InlineData("""{ "executionId": "   " }""")]
    [InlineData("""{ "executionid": "e-1" }""")]
    public void ParseStart_AnswerThatBreaksTheContract_IsAPermanentFailure(string body)
    {
        var result = TaskApiResponseParser.ParseStart(body);

        Assert.False(result.IsSuccess);
        AssertInvalid(result.Failure);
    }

    [Fact]
    public void ParseStart_ExecutionIdOverTheLimit_IsAPermanentFailure()
    {
        var result = TaskApiResponseParser.ParseStart($$"""{ "executionId": "{{new string('x', 201)}}" }""");

        AssertInvalid(result.Failure);
    }

    [Fact]
    public void ParseStatus_Running_IsRunning()
    {
        var result = TaskApiResponseParser.ParseStatus("""{ "status": "Running" }""");

        Assert.Equal(ProviderTaskState.Running, result.Value.State);
    }

    [Fact]
    public void ParseStatus_SucceededWithAnOutput_KeepsTheOutput()
    {
        var result = TaskApiResponseParser.ParseStatus("""{ "status": "Succeeded", "output": { "items": [ { "id": "c-1" } ] } }""");

        Assert.Equal(ProviderTaskState.Succeeded, result.Value.State);
        Assert.Equal("c-1", result.Value.Output.GetProperty("items")[0].GetProperty("id").GetString());
    }

    [Theory]
    [InlineData("""{ "status": "Succeeded" }""")]
    [InlineData("""{ "status": "Succeeded", "output": null }""")]
    public void ParseStatus_SucceededWithoutAnOutput_HasAnOutputOfJsonNull(string body)
    {
        var result = TaskApiResponseParser.ParseStatus(body);

        Assert.Equal(ProviderTaskState.Succeeded, result.Value.State);
        Assert.Equal(JsonValueKind.Null, result.Value.Output.ValueKind);
    }

    [Fact]
    public void ParseStatus_FailedWithAnError_KeepsTheCodeAndTheMessage()
    {
        var result = TaskApiResponseParser.ParseStatus("""{ "status": "Failed", "error": { "code": "quota", "message": "Quota exceeded." } }""");

        Assert.Equal(ProviderTaskState.Failed, result.Value.State);
        Assert.Equal("quota", result.Value.ErrorCode);
        Assert.Equal("Quota exceeded.", result.Value.ErrorMessage);
    }

    [Theory]
    [InlineData("""{ "status": "Failed" }""")]
    [InlineData("""{ "status": "Failed", "error": "boom" }""")]
    [InlineData("""{ "status": "Failed", "error": null }""")]
    [InlineData("""{ "status": "Failed", "error": { "code": 7, "message": null } }""")]
    public void ParseStatus_FailedWithoutAUsableError_HasNoCodeAndNoMessage(string body)
    {
        var result = TaskApiResponseParser.ParseStatus(body);

        Assert.Equal(ProviderTaskState.Failed, result.Value.State);
        Assert.Null(result.Value.ErrorCode);
        Assert.Null(result.Value.ErrorMessage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "status": 1 }""")]
    [InlineData("""{ "status": null }""")]
    [InlineData("""{ "status": "Done" }""")]
    [InlineData("""{ "status": "running" }""")]
    [InlineData("""{ "state": "Running" }""")]
    public void ParseStatus_AnswerThatBreaksTheContract_IsAPermanentFailure(string body)
    {
        var result = TaskApiResponseParser.ParseStatus(body);

        Assert.False(result.IsSuccess);
        AssertInvalid(result.Failure);
    }

    [Fact]
    public void Failures_NeverRepeatTheAnswer()
    {
        var start = TaskApiResponseParser.ParseStart("""{ "executionId": 42, "secret": "secret-value" }""");
        var status = TaskApiResponseParser.ParseStatus("""{ "status": "secret-status" }""");

        Assert.DoesNotContain("secret", start.Failure!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", status.Failure!.Message, StringComparison.Ordinal);
    }
}
