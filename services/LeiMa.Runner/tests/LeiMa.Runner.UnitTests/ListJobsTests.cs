using LeiMa.Common;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.ReadStore;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests how a request to list jobs is checked and turned into a query for the read store.</summary>
public class ListJobsTests
{
    private readonly FakeJobReadStore _store = new();

    private async Task<Result<PagedResult<JobSummary>>> ListAsync(ListJobsRequest request, JobListLimits? limits = null, CancellationToken token = default) =>
        await new ListJobs(_store, limits ?? JobListLimits.Default).ExecuteAsync(request, token);

    private async Task<JobListQuery> QueryOfAsync(ListJobsRequest request, JobListLimits? limits = null)
    {
        var result = await ListAsync(request, limits);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return _store.LastQuery!;
    }

    private async Task AssertRefusedAsync(ListJobsRequest request, string code, JobListLimits? limits = null)
    {
        var result = await ListAsync(request, limits);

        Assert.True(result.IsFailure, "The request should have been refused.");
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal(0, _store.Calls);
    }

    [Fact]
    public async Task Execute_NothingGiven_UsesTheDefaults()
    {
        var query = await QueryOfAsync(new ListJobsRequest());

        Assert.Equal(1, query.Page);
        Assert.Equal(JobListLimits.DefaultPageSize, query.PageSize);
        Assert.False(query.IncludeDeleted);
        Assert.Null(query.Name);
        Assert.Null(query.Description);
        Assert.Empty(query.Statuses);
        Assert.Null(query.TaskType);
        Assert.Null(query.TaskStatus);
    }

    [Fact]
    public async Task Execute_MaximumBelowTheDefaultPageSize_UsesTheMaximumAsDefault()
    {
        var query = await QueryOfAsync(new ListJobsRequest(), new JobListLimits(5));

        Assert.Equal(5, query.PageSize);
    }

    [Fact]
    public async Task Execute_TheStoreResult_IsReturnedUnchanged()
    {
        _store.Page = new PagedResult<JobSummary>([], 3, 10, 42);

        var result = await ListAsync(new ListJobsRequest(Page: "3", PageSize: "10"));

        Assert.Same(_store.Page, result.Value);
    }

    [Fact]
    public async Task Execute_TheCancellationToken_ReachesTheStore()
    {
        using var source = new CancellationTokenSource();

        await ListAsync(new ListJobsRequest(), token: source.Token);

        Assert.Equal(source.Token, _store.LastToken);
    }

    [Fact]
    public async Task Execute_ValidPaging_IsPassedOn()
    {
        var query = await QueryOfAsync(new ListJobsRequest(Page: " 3 ", PageSize: "100"));

        Assert.Equal(3, query.Page);
        Assert.Equal(100, query.PageSize);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("+2")]
    [InlineData("99999999999")]
    public async Task Execute_BadPage_IsRefused(string page) =>
        await AssertRefusedAsync(new ListJobsRequest(Page: page), "query.page_invalid");

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-5")]
    [InlineData("many")]
    public async Task Execute_BadPageSize_IsRefusedNamingTheMaximum(string pageSize)
    {
        var result = await ListAsync(new ListJobsRequest(PageSize: pageSize));

        Assert.True(result.IsFailure);
        Assert.Equal("query.page_size_invalid", result.Error.Code);
        Assert.Contains("from 1 to 100", result.Error.Message);
        Assert.Equal(0, _store.Calls);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData(" False ", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public async Task Execute_IncludeDeleted_IsParsed(string? text, bool expected)
    {
        var query = await QueryOfAsync(new ListJobsRequest(IncludeDeleted: text));

        Assert.Equal(expected, query.IncludeDeleted);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    public async Task Execute_BadIncludeDeleted_IsRefused(string text) =>
        await AssertRefusedAsync(new ListJobsRequest(IncludeDeleted: text), "query.include_deleted_invalid");

    [Fact]
    public async Task Execute_TextFilters_AreTrimmedAndBlankMeansNone()
    {
        var query = await QueryOfAsync(new ListJobsRequest(Name: "  sync ", Description: "   ", TaskType: " provider.list "));

        Assert.Equal("sync", query.Name);
        Assert.Null(query.Description);
        Assert.Equal("provider.list", query.TaskType);
    }

    [Fact]
    public async Task Execute_Statuses_AreMatchedIgnoringCaseWithoutDuplicates()
    {
        var query = await QueryOfAsync(new ListJobsRequest(Status: ["queued", "RUNNING", " Queued "]));

        Assert.Equal([JobStatus.Queued, JobStatus.Running], query.Statuses);
    }

    [Theory]
    [InlineData("done")]
    [InlineData("1")]
    [InlineData("")]
    public async Task Execute_UnknownStatus_IsRefusedListingTheValidOnes(string status)
    {
        var result = await ListAsync(new ListJobsRequest(Status: ["Queued", status]));

        Assert.True(result.IsFailure);
        Assert.Equal("query.status_invalid", result.Error.Code);
        foreach (var valid in Enum.GetNames<JobStatus>())
        {
            Assert.Contains(valid, result.Error.Message);
        }

        Assert.Equal(0, _store.Calls);
    }

    [Fact]
    public async Task Execute_TaskStatus_IsMatchedIgnoringCase()
    {
        var query = await QueryOfAsync(new ListJobsRequest(TaskStatus: "failed"));

        Assert.Equal(JobTaskStatus.Failed, query.TaskStatus);
    }

    [Fact]
    public async Task Execute_UnknownTaskStatus_IsRefusedListingTheValidOnes()
    {
        var result = await ListAsync(new ListJobsRequest(TaskStatus: "Stopped"));

        Assert.Equal("query.task_status_invalid", result.Error.Code);
        foreach (var valid in Enum.GetNames<JobTaskStatus>())
        {
            Assert.Contains(valid, result.Error.Message);
        }

        Assert.Equal(0, _store.Calls);
    }

    [Fact]
    public async Task Execute_NullRequest_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => new ListJobs(_store, JobListLimits.Default).ExecuteAsync(null!, CancellationToken.None));
    }

    [Fact]
    public void Limits_ZeroOrNegativeMaximum_IsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JobListLimits(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new JobListLimits(-1));
    }
}
