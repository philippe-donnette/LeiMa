using LeiMa.Common;
using LeiMa.Runner.Application.TaskTypes;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the checks <see cref="TaskTypeCatalog"/> makes on the configured task types.</summary>
public class TaskTypeCatalogTests
{
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromDays(1);

    private static TaskTypeEntry Entry(
        string? type = "provider.list",
        string? actionUrl = "https://provider.example.com/tasks/list",
        string? statusUrl = "https://provider.example.com/tasks/{executionId}",
        int? polling = null,
        int? timeout = null) =>
        new(type, actionUrl, statusUrl, polling, timeout);

    private static Result<TaskTypeCatalog> Create(params TaskTypeEntry?[] entries) =>
        TaskTypeCatalog.Create(entries!, MaxTimeout);

    private static void AssertInvalid(Result<TaskTypeCatalog> result, string expectedMessage)
    {
        Assert.True(result.IsFailure, "The configuration should have been refused.");
        Assert.Equal(TaskTypeCatalog.InvalidCode, result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal(expectedMessage, result.Error.Message);
    }

    [Fact]
    public void Create_NoEntries_GivesAnEmptyCatalog()
    {
        var result = Create();

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Definitions);
    }

    [Fact]
    public void Create_EntryWithOnlyTheRequiredValues_GetsTheDefaults()
    {
        var result = Create(Entry());

        var definition = Assert.Single(result.Value.Definitions);
        Assert.Equal("provider.list", definition.TaskType);
        Assert.Equal(new Uri("https://provider.example.com/tasks/list"), definition.ActionUrl);
        Assert.Equal("https://provider.example.com/tasks/{executionId}", definition.StatusUrlTemplate);
        Assert.Equal(TimeSpan.FromSeconds(5), definition.PollingInterval);
        Assert.Equal(TimeSpan.FromHours(1), definition.DefaultTimeout);
    }

    [Fact]
    public void Create_EntryWithAllValues_KeepsThem()
    {
        var result = Create(Entry(polling: 2, timeout: 90));

        var definition = Assert.Single(result.Value.Definitions);
        Assert.Equal(TimeSpan.FromSeconds(2), definition.PollingInterval);
        Assert.Equal(TimeSpan.FromSeconds(90), definition.DefaultTimeout);
    }

    [Fact]
    public void Create_SeveralEntries_KeepTheirOrder()
    {
        var result = Create(Entry("b"), Entry("a"), Entry("c"));

        Assert.Equal(["b", "a", "c"], result.Value.Definitions.Select(d => d.TaskType));
    }

    [Fact]
    public void Create_TypesThatDifferOnlyInCase_AreDifferentTypes()
    {
        var result = Create(Entry("Provider.List"), Entry("provider.list"));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Definitions.Count);
    }

    [Fact]
    public void Create_DefaultTimeoutLeftOut_IsCappedByTheMaximumTimeout()
    {
        var result = TaskTypeCatalog.Create([Entry()], TimeSpan.FromMinutes(10));

        Assert.Equal(TimeSpan.FromMinutes(10), result.Value.Definitions[0].DefaultTimeout);
    }

    [Fact]
    public void Create_DefaultTimeoutEqualToTheMaximum_IsAccepted()
    {
        var result = Create(Entry(timeout: (int)MaxTimeout.TotalSeconds));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Create_NullEntry_IsRefused()
    {
        AssertInvalid(Create(Entry(), null), "Runner:TaskTypes:1: the entry is empty.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_MissingType_IsRefused(string? type)
    {
        AssertInvalid(Create(Entry(type: type)), "Runner:TaskTypes:0: Type is required.");
    }

    [Theory]
    [InlineData(" provider.list")]
    [InlineData("provider.list ")]
    public void Create_TypeWithSurroundingSpaces_IsRefusedBecauseJobsStoreTrimmedTypes(string type)
    {
        AssertInvalid(Create(Entry(type: type)), $"Runner:TaskTypes:0 ('{type}'): Type must not start or end with spaces.");
    }

    [Fact]
    public void Create_TypeLongerThanATaskTypeCanBe_IsRefusedWithoutRepeatingIt()
    {
        var result = Create(Entry(type: new string('a', Job.TaskTypeMaxLength + 1)));

        AssertInvalid(result, $"Runner:TaskTypes:0: Type can have at most {Job.TaskTypeMaxLength} characters.");
    }

    [Fact]
    public void Create_TypeAtTheMaximumLength_IsAccepted()
    {
        Assert.True(Create(Entry(type: new string('a', Job.TaskTypeMaxLength))).IsSuccess);
    }

    [Fact]
    public void Create_SameTypeTwice_IsRefusedNamingTheFirstEntry()
    {
        AssertInvalid(
            Create(Entry("a"), Entry("b"), Entry("a")),
            "Runner:TaskTypes:2 ('a'): the task type is already configured at Runner:TaskTypes:0.");
    }

    [Theory]
    [InlineData(null, "ActionUrl is required.")]
    [InlineData("", "ActionUrl is required.")]
    [InlineData("/tasks/list", "ActionUrl must be an absolute http or https URL.")]
    [InlineData("provider.example.com/tasks", "ActionUrl must be an absolute http or https URL.")]
    [InlineData("ftp://provider.example.com/tasks", "ActionUrl must be an absolute http or https URL.")]
    [InlineData("https://user:secret@provider.example.com/tasks", "ActionUrl must not contain credentials; tokens are added by the Runner.")]
    public void Create_WrongActionUrl_IsRefused(string? url, string problem)
    {
        AssertInvalid(Create(Entry(actionUrl: url)), $"Runner:TaskTypes:0 ('provider.list'): {problem}");
    }

    [Theory]
    [InlineData(null, "StatusUrl is required.")]
    [InlineData("", "StatusUrl is required.")]
    [InlineData("https://provider.example.com/tasks/status", "StatusUrl must contain {executionId}.")]
    [InlineData("/tasks/{executionId}", "StatusUrl must be an absolute http or https URL.")]
    [InlineData("ftp://provider.example.com/{executionId}", "StatusUrl must be an absolute http or https URL.")]
    [InlineData("https://user:secret@provider.example.com/{executionId}", "StatusUrl must not contain credentials; tokens are added by the Runner.")]
    public void Create_WrongStatusUrl_IsRefused(string? url, string problem)
    {
        AssertInvalid(Create(Entry(statusUrl: url)), $"Runner:TaskTypes:0 ('provider.list'): {problem}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Create_PollingIntervalBelowOneSecond_IsRefused(int seconds)
    {
        AssertInvalid(Create(Entry(polling: seconds)), "Runner:TaskTypes:0 ('provider.list'): PollingIntervalSeconds must be at least 1.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(86_401)]
    public void Create_DefaultTimeoutOutsideTheAllowedRange_IsRefusedNamingTheMaximum(int seconds)
    {
        AssertInvalid(
            Create(Entry(timeout: seconds)),
            "Runner:TaskTypes:0 ('provider.list'): DefaultTimeoutSeconds must be from 1 to 86400 (the maximum task timeout).");
    }

    [Fact]
    public void Create_SeveralWrongEntries_ReportsTheFirstOne()
    {
        var result = Create(Entry("ok"), Entry("bad1", actionUrl: null), Entry("bad2", statusUrl: null));

        AssertInvalid(result, "Runner:TaskTypes:1 ('bad1'): ActionUrl is required.");
    }

    [Fact]
    public async Task GetAsync_ConfiguredType_GivesItsDefinition()
    {
        ITaskProvider provider = Create(Entry("a"), Entry("b", polling: 2)).Value;

        var result = await provider.GetAsync("b", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("b", result.Value.TaskType);
        Assert.Equal(TimeSpan.FromSeconds(2), result.Value.PollingInterval);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("Provider.List")]
    [InlineData("provider.list ")]
    [InlineData("")]
    public async Task GetAsync_TypeThatIsNotConfigured_IsUnknownAndMatchedExactly(string taskType)
    {
        ITaskProvider provider = Create(Entry("provider.list")).Value;

        var result = await provider.GetAsync(taskType, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(ITaskProvider.Unknown(taskType), result.Error);
    }

    [Fact]
    public async Task GetAsync_EmptyCatalog_EveryTypeIsUnknown()
    {
        ITaskProvider provider = Create().Value;

        var result = await provider.GetAsync("provider.list", CancellationToken.None);

        Assert.Equal(ITaskProvider.UnknownTypeCode, result.Error.Code);
    }

    [Fact]
    public async Task GetAsync_NullType_Throws()
    {
        ITaskProvider provider = Create().Value;

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await provider.GetAsync(null!, CancellationToken.None));
    }

    [Fact]
    public void Create_NullList_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => TaskTypeCatalog.Create(null!, MaxTimeout));
    }
}
