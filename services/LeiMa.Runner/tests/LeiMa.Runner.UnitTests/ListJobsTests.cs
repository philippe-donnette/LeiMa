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
        Assert.True(query.Created.IsEmpty);
        Assert.True(query.Updated.IsEmpty);
        Assert.True(query.Started.IsEmpty);
        Assert.True(query.Finished.IsEmpty);
        Assert.True(query.Deleted.IsEmpty);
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

    [Theory]
    [InlineData("2026-12-01", "2026-12-01T00:00:00+00:00")]
    [InlineData("2026-12-01T10:30:00Z", "2026-12-01T10:30:00+00:00")]
    [InlineData("2026-12-01T10:30:00+02:00", "2026-12-01T08:30:00+00:00")]
    [InlineData("2026-12-01T10:30:00", "2026-12-01T10:30:00+00:00")]
    [InlineData("2026-12-01T10:30Z", "2026-12-01T10:30:00+00:00")]
    [InlineData("2026-12-01T10:30:00.123Z", "2026-12-01T10:30:00.123+00:00")]
    public async Task Execute_Dates_AreReadAsIsoAndConvertedToUtc(string text, string expected)
    {
        var query = await QueryOfAsync(new ListJobsRequest(CreatedFrom: text));

        Assert.Equal(DateTimeOffset.Parse(expected), query.Created.From);
        Assert.Equal(TimeSpan.Zero, query.Created.From!.Value.Offset);
        Assert.Null(query.Created.To);
    }

    [Fact]
    public async Task Execute_OnlyAnEnd_LeavesTheStartOpen()
    {
        var query = await QueryOfAsync(new ListJobsRequest(CreatedTo: "2026-12-01T10:30:00+02:00"));

        Assert.Null(query.Created.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero), query.Created.To);
        Assert.False(query.Created.IsEmpty);
    }

    [Theory]
    [InlineData("12/01/2026")]
    [InlineData("tomorrow")]
    [InlineData("2026-13-01")]
    [InlineData("2026-12-01 10:30")]
    [InlineData("20261201")]
    [InlineData("1")]
    public async Task Execute_BadDate_IsRefusedNamingTheParameter(string text)
    {
        var result = await ListAsync(new ListJobsRequest(CreatedTo: text));

        Assert.True(result.IsFailure);
        Assert.Equal("query.date_invalid", result.Error.Code);
        Assert.Contains("createdTo", result.Error.Message);
        Assert.Equal(0, _store.Calls);
    }

    [Fact]
    public async Task Execute_CreatedRange_ReachesTheQuery()
    {
        var query = await QueryOfAsync(new ListJobsRequest(CreatedFrom: "2026-01-01", CreatedTo: "2026-01-02"));

        Assert.Equal(
            new DateRange(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero)),
            query.Created);
    }

    [Theory]
    [InlineData("2026-12-02", "2026-12-01")]
    [InlineData("2026-12-01", "2026-12-01")]
    [InlineData("2026-12-01T10:00:00+02:00", "2026-12-01T07:00:00Z")]
    public async Task Execute_RangeWhoseStartIsNotBeforeItsEnd_IsRefused(string from, string to)
    {
        var result = await ListAsync(new ListJobsRequest(CreatedFrom: from, CreatedTo: to));

        Assert.True(result.IsFailure);
        Assert.Equal("query.date_range_invalid", result.Error.Code);
        Assert.Contains("createdFrom must be before createdTo", result.Error.Message);
        Assert.Equal(0, _store.Calls);
    }

    [Fact]
    public async Task Execute_UpdatedRange_ReachesItsOwnFilter()
    {
        var query = await QueryOfAsync(new ListJobsRequest(UpdatedFrom: "2026-02-01", UpdatedTo: "2026-02-02"));

        Assert.Equal(
            new DateRange(new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 2, 2, 0, 0, 0, TimeSpan.Zero)),
            query.Updated);
        Assert.True(query.Created.IsEmpty);
    }

    [Fact]
    public async Task Execute_UpdatedRangeWhoseStartIsNotBeforeItsEnd_IsRefusedNamingIt()
    {
        var result = await ListAsync(new ListJobsRequest(UpdatedFrom: "2026-02-02", UpdatedTo: "2026-02-01"));

        Assert.Equal("query.date_range_invalid", result.Error.Code);
        Assert.Contains("updatedFrom must be before updatedTo", result.Error.Message);
    }

    [Fact]
    public async Task Execute_StartedRange_ReachesItsOwnFilter()
    {
        var query = await QueryOfAsync(new ListJobsRequest(StartedFrom: "2026-03-01", StartedTo: "2026-03-02"));

        Assert.Equal(
            new DateRange(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero)),
            query.Started);
        Assert.True(query.Created.IsEmpty);
        Assert.True(query.Updated.IsEmpty);
    }

    [Fact]
    public async Task Execute_StartedRangeWhoseStartIsNotBeforeItsEnd_IsRefusedNamingIt()
    {
        var result = await ListAsync(new ListJobsRequest(StartedFrom: "2026-03-02", StartedTo: "2026-03-01"));

        Assert.Equal("query.date_range_invalid", result.Error.Code);
        Assert.Contains("startedFrom must be before startedTo", result.Error.Message);
    }

    [Fact]
    public async Task Execute_FinishedRange_ReachesItsOwnFilter()
    {
        var query = await QueryOfAsync(new ListJobsRequest(FinishedFrom: "2026-04-01", FinishedTo: "2026-04-02"));

        Assert.Equal(
            new DateRange(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 4, 2, 0, 0, 0, TimeSpan.Zero)),
            query.Finished);
        Assert.True(query.Started.IsEmpty);
    }

    [Fact]
    public async Task Execute_FinishedRangeWhoseStartIsNotBeforeItsEnd_IsRefusedNamingIt()
    {
        var result = await ListAsync(new ListJobsRequest(FinishedFrom: "2026-04-02", FinishedTo: "2026-04-01"));

        Assert.Equal("query.date_range_invalid", result.Error.Code);
        Assert.Contains("finishedFrom must be before finishedTo", result.Error.Message);
    }

    [Fact]
    public async Task Execute_DeletedRange_ReachesItsOwnFilter()
    {
        var query = await QueryOfAsync(new ListJobsRequest(DeletedFrom: "2026-05-01", DeletedTo: "2026-05-02"));

        Assert.Equal(
            new DateRange(new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero)),
            query.Deleted);
        Assert.True(query.Finished.IsEmpty);
    }

    [Fact]
    public async Task Execute_DeletedRangeWhoseStartIsNotBeforeItsEnd_IsRefusedNamingIt()
    {
        var result = await ListAsync(new ListJobsRequest(DeletedFrom: "2026-05-02", DeletedTo: "2026-05-01"));

        Assert.Equal("query.date_range_invalid", result.Error.Code);
        Assert.Contains("deletedFrom must be before deletedTo", result.Error.Message);
    }

    [Theory]
    [InlineData("2026-12-01", null)]
    [InlineData(null, "2026-12-01")]
    public async Task Execute_ADeletedBound_SelectsDeletedJobsEvenWithoutIncludeDeleted(string? from, string? to)
    {
        var query = await QueryOfAsync(new ListJobsRequest(IncludeDeleted: "false", DeletedFrom: from, DeletedTo: to));

        Assert.True(query.IncludeDeleted);
        Assert.False(query.Deleted.IsEmpty);
    }

    [Fact]
    public async Task Execute_NoDeletedBound_KeepsDeletedJobsOut()
    {
        var query = await QueryOfAsync(new ListJobsRequest(CreatedFrom: "2026-12-01"));

        Assert.False(query.IncludeDeleted);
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
