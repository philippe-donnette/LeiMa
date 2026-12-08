using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the guards of <see cref="StartTaskRequest"/> and <see cref="TaskStatusRequest"/>.</summary>
public class TaskRequestTests
{
    private static readonly Uri Url = new("https://provider.example.com/tasks");

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void StartTaskRequest_ValidValues_KeepsThem()
    {
        var request = new StartTaskRequest(Url, Json("""{"page":1}"""), "task-1:1", "corr-1");

        Assert.Equal(Url, request.ActionUrl);
        Assert.Equal("""{"page":1}""", request.Parameters.GetRawText());
        Assert.Equal("task-1:1", request.IdempotencyKey);
        Assert.Equal("corr-1", request.CorrelationId);
    }

    [Theory]
    [InlineData("ftp://provider.example.com/tasks")]
    [InlineData("file:///tasks")]
    public void StartTaskRequest_UrlThatIsNotHttp_Throws(string url)
    {
        Assert.Throws<ArgumentException>(() => new StartTaskRequest(new Uri(url), Json("{}"), "k", "c"));
    }

    [Fact]
    public void StartTaskRequest_RelativeUrl_Throws()
    {
        Assert.Throws<ArgumentException>(() => new StartTaskRequest(new Uri("/tasks", UriKind.Relative), Json("{}"), "k", "c"));
    }

    [Theory]
    [InlineData("", "c")]
    [InlineData("  ", "c")]
    [InlineData("k", "")]
    [InlineData("k", "  ")]
    public void StartTaskRequest_BlankKeyOrCorrelationId_Throws(string key, string correlationId)
    {
        Assert.Throws<ArgumentException>(() => new StartTaskRequest(Url, Json("{}"), key, correlationId));
    }

    [Fact]
    public void StartTaskRequest_NoParametersValueOrNoUrl_Throws()
    {
        Assert.Throws<ArgumentException>(() => new StartTaskRequest(Url, default, "k", "c"));
        Assert.Throws<ArgumentNullException>(() => new StartTaskRequest(null!, Json("{}"), "k", "c"));
    }

    [Fact]
    public void TaskStatusRequest_ValidValues_KeepsThem()
    {
        var request = new TaskStatusRequest(new Uri("https://provider.example.com/tasks/e-1"), "corr-1");

        Assert.Equal(new Uri("https://provider.example.com/tasks/e-1"), request.StatusUrl);
        Assert.Equal("corr-1", request.CorrelationId);
    }

    [Fact]
    public void TaskStatusRequest_WrongUrlOrBlankCorrelationId_Throws()
    {
        Assert.Throws<ArgumentException>(() => new TaskStatusRequest(new Uri("ftp://provider.example.com/x"), "c"));
        Assert.Throws<ArgumentException>(() => new TaskStatusRequest(new Uri("/x", UriKind.Relative), "c"));
        Assert.Throws<ArgumentException>(() => new TaskStatusRequest(Url, " "));
        Assert.Throws<ArgumentNullException>(() => new TaskStatusRequest(null!, "c"));
    }
}
