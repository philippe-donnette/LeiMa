using LeiMa.Runner.Application.TaskTypes;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests <see cref="TaskTypeDefinition"/>: its guards and the status URL it builds.</summary>
public class TaskTypeDefinitionTests
{
    private static readonly Uri Action = new("https://provider.example.com/tasks/list");

    private const string Template = "https://provider.example.com/tasks/{executionId}/status";

    private static TaskTypeDefinition Create(
        string taskType = "provider.list",
        Uri? actionUrl = null,
        string statusUrlTemplate = Template,
        double pollingSeconds = 5,
        double timeoutSeconds = 3600) =>
        new(taskType, actionUrl ?? Action, statusUrlTemplate, TimeSpan.FromSeconds(pollingSeconds), TimeSpan.FromSeconds(timeoutSeconds));

    [Fact]
    public void Create_ValidValues_KeepsThem()
    {
        var definition = Create();

        Assert.Equal("provider.list", definition.TaskType);
        Assert.Equal(Action, definition.ActionUrl);
        Assert.Equal(Template, definition.StatusUrlTemplate);
        Assert.Equal(TimeSpan.FromSeconds(5), definition.PollingInterval);
        Assert.Equal(TimeSpan.FromHours(1), definition.DefaultTimeout);
    }

    [Fact]
    public void StatusUrl_PutsTheExecutionIdIntoTheTemplate()
    {
        var url = Create().StatusUrl("e-42");

        Assert.Equal(new Uri("https://provider.example.com/tasks/e-42/status"), url);
    }

    [Fact]
    public void StatusUrl_TemplateWithAQueryString_KeepsTheRestOfTheTemplate()
    {
        var url = Create(statusUrlTemplate: "https://provider.example.com/status?id={executionId}&format=json").StatusUrl("e-42");

        Assert.Equal("https://provider.example.com/status?id=e-42&format=json", url.ToString());
    }

    [Theory]
    [InlineData("a/b", "a%2Fb")]
    [InlineData("a b", "a%20b")]
    [InlineData("../admin", "..%2Fadmin")]
    [InlineData("x?y=1#z", "x%3Fy%3D1%23z")]
    public void StatusUrl_ExecutionIdWithSpecialCharacters_IsEscapedSoItCannotChangeTheUrl(string executionId, string escaped)
    {
        var url = Create().StatusUrl(executionId);

        Assert.Equal($"https://provider.example.com/tasks/{escaped}/status", url.AbsoluteUri);
        Assert.Equal("provider.example.com", url.Host);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void StatusUrl_BlankExecutionId_Throws(string executionId)
    {
        Assert.Throws<ArgumentException>(() => Create().StatusUrl(executionId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Create_BlankTaskType_Throws(string taskType)
    {
        Assert.Throws<ArgumentException>(() => Create(taskType: taskType));
    }

    [Theory]
    [InlineData("ftp://provider.example.com/tasks")]
    [InlineData("file:///tasks")]
    public void Create_ActionUrlThatIsNotHttp_Throws(string url)
    {
        Assert.Throws<ArgumentException>(() => Create(actionUrl: new Uri(url)));
    }

    [Fact]
    public void Create_RelativeActionUrl_Throws()
    {
        Assert.Throws<ArgumentException>(() => Create(actionUrl: new Uri("/tasks", UriKind.Relative)));
    }

    [Theory]
    [InlineData("https://provider.example.com/tasks/status")]
    [InlineData("/tasks/{executionId}")]
    [InlineData("ftp://provider.example.com/{executionId}")]
    [InlineData("not a url {executionId}")]
    public void Create_StatusTemplateWithoutThePlaceholderOrNotHttp_Throws(string template)
    {
        Assert.Throws<ArgumentException>(() => Create(statusUrlTemplate: template));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_PollingIntervalOfZeroOrLess_Throws(double seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(pollingSeconds: seconds));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_DefaultTimeoutOfZeroOrLess_Throws(double seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(timeoutSeconds: seconds));
    }
}
