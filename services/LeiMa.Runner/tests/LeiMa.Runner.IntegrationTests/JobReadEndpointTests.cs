using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Domain;
using Microsoft.AspNetCore.Authorization;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Reads jobs over HTTP from the whole Runner Api, running against a real PostgreSQL database.</summary>
[Collection(PostgresCollection.Name)]
public class JobReadEndpointTests(PostgreSqlFixture postgres)
{
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static object NewJob(string name = "Nightly sync") => new
    {
        name,
        description = "Copies customers",
        tasks = new object[]
        {
            new { taskType = "provider.list", parameters = new { page = 1 }, timeoutSeconds = 90 },
            new { taskType = "provider.sync", parameters = new { customerId = "{{tasks.1.output.items[0].id}}" } },
        },
    };

    private static async Task<Guid> CreateAsync(RunnerApiHost api, string name = "Nightly sync")
    {
        using var response = await api.Client.PostAsync("/jobs", JsonContent.Create(NewJob(name)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync(response)).GetProperty("id").GetGuid();
    }

    [RequiresDockerFact]
    public async Task GetById_ExistingJob_Returns200WithTheSameShapeAsCreate()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await CreateAsync(api);

        using var response = await api.Client.GetAsync($"/jobs/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var job = await ReadAsync(response);
        Assert.Equal(id, job.GetProperty("id").GetGuid());
        Assert.Equal("Nightly sync", job.GetProperty("name").GetString());
        Assert.Equal("Copies customers", job.GetProperty("description").GetString());
        Assert.Equal("Queued", job.GetProperty("status").GetString());
        Assert.Equal(api.Now, job.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("deletedAt").ValueKind);
        var tasks = job.GetProperty("tasks");
        Assert.Equal(2, tasks.GetArrayLength());
        Assert.Equal(["provider.list", "provider.sync"], tasks.EnumerateArray().Select(t => t.GetProperty("taskType").GetString()));
        Assert.Equal(90, tasks[0].GetProperty("timeoutSeconds").GetDouble());
        Assert.Equal("{{tasks.1.output.items[0].id}}", tasks[1].GetProperty("parameters").GetProperty("customerId").GetString());
        Assert.Equal("Pending", tasks[1].GetProperty("status").GetString());
    }

    [RequiresDockerFact]
    public async Task GetById_SoftDeletedJob_Returns200WithItsDeletionTime()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await CreateAsync(api);
        await api.ExecuteAsync("""UPDATE jobs SET "DeletedAt" = '2026-11-21T09:30:00Z'""");

        using var response = await api.Client.GetAsync($"/jobs/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var job = await ReadAsync(response);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 9, 30, 0, TimeSpan.Zero), job.GetProperty("deletedAt").GetDateTimeOffset());
        Assert.Equal(2, job.GetProperty("tasks").GetArrayLength());
    }

    [RequiresDockerFact]
    public async Task GetById_UnknownJob_Returns404WithTheErrorCode()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.GetAsync($"/jobs/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("job.not_found", (await ReadAsync(response)).GetProperty("code").GetString());
    }

    [RequiresDockerFact]
    public async Task GetById_IdThatIsNotAGuid_IsRefused()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.GetAsync("/jobs/not-a-guid");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Creates jobs one minute apart on the fake clock, so each has its own creation time.</summary>
    private static async Task<List<Guid>> CreateManyAsync(RunnerApiHost api, params string[] names)
    {
        var ids = new List<Guid>();
        foreach (var name in names)
        {
            ids.Add(await CreateAsync(api, name));
            api.Advance(TimeSpan.FromMinutes(1));
        }

        return ids;
    }

    private static IEnumerable<string?> Names(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(job => job.GetProperty("name").GetString());

    [RequiresDockerFact]
    public async Task List_NoParameters_Returns200WithTheNewestJobsFirstAndTheDefaultPaging()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateManyAsync(api, "first", "second", "third");

        using var response = await api.Client.GetAsync("/jobs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await ReadAsync(response);
        Assert.Equal(["third", "second", "first"], Names(page));
        Assert.Equal(1, page.GetProperty("page").GetInt32());
        Assert.Equal(20, page.GetProperty("pageSize").GetInt32());
        Assert.Equal(3, page.GetProperty("totalCount").GetInt64());
    }

    [RequiresDockerFact]
    public async Task List_Items_AreSummariesWithTheTaskCountAndNoTasks()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var ids = await CreateManyAsync(api, "only");

        using var response = await api.Client.GetAsync("/jobs");

        var job = (await ReadAsync(response)).GetProperty("items")[0];
        Assert.Equal(ids[0], job.GetProperty("id").GetGuid());
        Assert.Equal("Copies customers", job.GetProperty("description").GetString());
        Assert.Equal("Queued", job.GetProperty("status").GetString());
        Assert.Equal(2, job.GetProperty("taskCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("startedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, job.GetProperty("deletedAt").ValueKind);
        Assert.False(job.TryGetProperty("tasks", out _), "A list item must not carry the tasks.");
    }

    [RequiresDockerFact]
    public async Task List_PageAndPageSize_SelectASlice()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateManyAsync(api, "j1", "j2", "j3", "j4", "j5");

        using var response = await api.Client.GetAsync("/jobs?pageSize=2&page=2");

        var page = await ReadAsync(response);
        Assert.Equal(["j3", "j2"], Names(page));
        Assert.Equal(2, page.GetProperty("page").GetInt32());
        Assert.Equal(2, page.GetProperty("pageSize").GetInt32());
        Assert.Equal(5, page.GetProperty("totalCount").GetInt64());
    }

    [RequiresDockerFact]
    public async Task List_NoJobs_Returns200WithAnEmptyPage()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.GetAsync("/jobs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await ReadAsync(response);
        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.Equal(0, page.GetProperty("totalCount").GetInt64());
    }

    [RequiresDockerFact]
    public async Task List_SoftDeletedJobs_AreHiddenUnlessIncludeDeletedIsTrue()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var ids = await CreateManyAsync(api, "live", "gone");
        await api.ExecuteAsync($"""UPDATE jobs SET "DeletedAt" = '2026-11-21T09:30:00Z' WHERE "Id" = '{ids[1]}'""");

        var hidden = await ReadAsync(await api.Client.GetAsync("/jobs"));
        var shown = await ReadAsync(await api.Client.GetAsync("/jobs?includeDeleted=true"));
        var explicitFalse = await ReadAsync(await api.Client.GetAsync("/jobs?includeDeleted=false"));

        Assert.Equal(["live"], Names(hidden));
        Assert.Equal(["live"], Names(explicitFalse));
        Assert.Equal(["gone", "live"], Names(shown));
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 9, 30, 0, TimeSpan.Zero), shown.GetProperty("items")[0].GetProperty("deletedAt").GetDateTimeOffset());
    }

    [RequiresDockerFact]
    public async Task List_PagePastTheEnd_Returns200WithNoItemsAndTheTotal()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateManyAsync(api, "a", "b");

        using var response = await api.Client.GetAsync("/jobs?page=9");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await ReadAsync(response);
        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.Equal(2, page.GetProperty("totalCount").GetInt64());
    }

    [RequiresDockerFact]
    public async Task List_ConfiguredMaxPageSize_IsTheLimitAndTheDefault()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres, ("Runner:Limits:MaxPageSize", "3"));
        await CreateManyAsync(api, "a", "b", "c", "d", "e");

        var defaulted = await ReadAsync(await api.Client.GetAsync("/jobs"));
        using var tooBig = await api.Client.GetAsync("/jobs?pageSize=4");

        Assert.Equal(3, defaulted.GetProperty("pageSize").GetInt32());
        Assert.Equal(3, defaulted.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
    }

    [RequiresDockerFact]
    public async Task List_WrongPaging_Returns400WithTheErrorCodeAndTheValidRange()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var page = await api.Client.GetAsync("/jobs?page=0");
        using var size = await api.Client.GetAsync("/jobs?pageSize=101");
        using var includeDeleted = await api.Client.GetAsync("/jobs?includeDeleted=maybe");

        Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        Assert.Equal("query.page_invalid", (await ReadAsync(page)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, size.StatusCode);
        var sizeProblem = await ReadAsync(size);
        Assert.Equal("query.page_size_invalid", sizeProblem.GetProperty("code").GetString());
        Assert.Contains("from 1 to 100", sizeProblem.GetProperty("detail").GetString());
        Assert.Equal("query.include_deleted_invalid", (await ReadAsync(includeDeleted)).GetProperty("code").GetString());
    }

    /// <summary>Creates a job over HTTP with the given description and one task of each given type.</summary>
    private static async Task<Guid> CreateWithAsync(RunnerApiHost api, string name, string? description, params string[] taskTypes)
    {
        var job = new { name, description, tasks = taskTypes.Select(type => new { taskType = type, parameters = new { } }).ToArray() };
        using var response = await api.Client.PostAsync("/jobs", JsonContent.Create(job));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        api.Advance(TimeSpan.FromMinutes(1));
        return (await ReadAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> ListAsync(RunnerApiHost api, string query)
    {
        using var response = await api.Client.GetAsync($"/jobs?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync(response);
    }

    [RequiresDockerFact]
    public async Task List_NameAndDescription_MatchTextContainedInThemIgnoringCase()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateWithAsync(api, "Nightly Sync", "Copies customers", "t");
        await CreateWithAsync(api, "Weekly report", "Builds the SYNC summary", "t");
        await CreateWithAsync(api, "Cleanup", null, "t");

        var byName = await ListAsync(api, "name=sync");
        var byDescription = await ListAsync(api, "description=sync");
        var both = await ListAsync(api, "name=sync&description=customers");

        Assert.Equal(["Nightly Sync"], Names(byName));
        Assert.Equal(["Weekly report"], Names(byDescription));
        Assert.Equal(["Nightly Sync"], Names(both));
    }

    [RequiresDockerFact]
    public async Task List_TextFilter_TreatsWildcardCharactersAsOrdinaryText()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateWithAsync(api, "100% sure", null, "t");
        await CreateWithAsync(api, "1000 sure", null, "t");
        await CreateWithAsync(api, "a_b", null, "t");
        await CreateWithAsync(api, "axb", null, "t");

        var percent = await ListAsync(api, $"name={Uri.EscapeDataString("0% s")}");
        var underscore = await ListAsync(api, "name=a_b");

        Assert.Equal(["100% sure"], Names(percent));
        Assert.Equal(["a_b"], Names(underscore));
    }

    [RequiresDockerFact]
    public async Task List_RepeatedStatusValues_KeepJobsWithAnyOfThemIgnoringCase()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var ids = await CreateManyAsync(api, "queued", "running", "failed");
        await api.ExecuteAsync($"""UPDATE jobs SET "Status" = 'Running' WHERE "Id" = '{ids[1]}'""");
        await api.ExecuteAsync($"""UPDATE jobs SET "Status" = 'Failed' WHERE "Id" = '{ids[2]}'""");

        var one = await ListAsync(api, "status=running");
        var two = await ListAsync(api, "status=Queued&status=FAILED");

        Assert.Equal(["running"], Names(one));
        Assert.Equal(["failed", "queued"], Names(two));
        Assert.Equal(2, two.GetProperty("totalCount").GetInt64());
    }

    [RequiresDockerFact]
    public async Task List_TaskType_KeepsJobsThatHaveATaskOfThatType()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateWithAsync(api, "list only", null, "provider.list");
        await CreateWithAsync(api, "both", null, "provider.list", "provider.sync");
        await CreateWithAsync(api, "sync only", null, "provider.sync");

        var page = await ListAsync(api, "taskType=provider.list");

        Assert.Equal(["both", "list only"], Names(page));
    }

    [RequiresDockerFact]
    public async Task List_TaskTypeAndTaskStatus_MustBeOnTheSameTask()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var ids = new[]
        {
            await CreateWithAsync(api, "x failed", null, "x", "y"),
            await CreateWithAsync(api, "y failed", null, "x", "y"),
        };
        await api.ExecuteAsync($"""UPDATE job_tasks SET "Status" = 'Failed' WHERE "JobId" = '{ids[0]}' AND "Position" = 1""");
        await api.ExecuteAsync($"""UPDATE job_tasks SET "Status" = 'Failed' WHERE "JobId" = '{ids[1]}' AND "Position" = 2""");

        var byStatus = await ListAsync(api, "taskStatus=failed");
        var both = await ListAsync(api, "taskType=x&taskStatus=Failed");

        Assert.Equal(["y failed", "x failed"], Names(byStatus));
        Assert.Equal(["x failed"], Names(both));
    }

    [RequiresDockerFact]
    public async Task List_FilterWithPaging_CountsOnlyTheJobsThatMatch()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        foreach (var name in new[] { "match 1", "other", "match 2", "match 3" })
        {
            await CreateWithAsync(api, name, null, "t");
        }

        var page = await ListAsync(api, "name=match&pageSize=2&page=2");

        Assert.Equal(["match 1"], Names(page));
        Assert.Equal(3, page.GetProperty("totalCount").GetInt64());
    }

    [RequiresDockerFact]
    public async Task List_UnknownStatuses_Return400WithTheErrorCodeAndTheValidValues()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var status = await api.Client.GetAsync("/jobs?status=Queued&status=Sleeping");
        using var taskStatus = await api.Client.GetAsync("/jobs?taskStatus=Sleeping");

        Assert.Equal(HttpStatusCode.BadRequest, status.StatusCode);
        var statusProblem = await ReadAsync(status);
        Assert.Equal("query.status_invalid", statusProblem.GetProperty("code").GetString());
        var statusDetail = statusProblem.GetProperty("detail").GetString();
        Assert.Contains("Sleeping", statusDetail);
        foreach (var name in Enum.GetNames<JobStatus>())
        {
            Assert.Contains(name, statusDetail);
        }

        Assert.Equal(HttpStatusCode.BadRequest, taskStatus.StatusCode);
        var taskProblem = await ReadAsync(taskStatus);
        Assert.Equal("query.task_status_invalid", taskProblem.GetProperty("code").GetString());
        var taskDetail = taskProblem.GetProperty("detail").GetString();
        foreach (var name in Enum.GetNames<JobTaskStatus>())
        {
            Assert.Contains(name, taskDetail);
        }
    }

    /// <summary>
    /// Creates three jobs one day apart, at 10:00 UTC on 2026-01-01 (<c>j0</c>), 2026-01-02 (<c>j1</c>) and 2026-01-03 (<c>j2</c>);
    /// the fake clock of the Api starts at midnight on 2026-01-01.
    /// </summary>
    private static async Task<List<Guid>> CreateOneJobPerDayAsync(RunnerApiHost api)
    {
        api.Advance(TimeSpan.FromHours(10));
        var ids = new List<Guid>();
        foreach (var name in new[] { "j0", "j1", "j2" })
        {
            ids.Add(await CreateAsync(api, name));
            api.Advance(TimeSpan.FromDays(1));
        }

        return ids;
    }

    [RequiresDockerFact]
    public async Task List_CreatedRange_IncludesTheStartAndExcludesTheEnd()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateOneJobPerDayAsync(api);

        var fromOnly = await ListAsync(api, "createdFrom=2026-01-02T10:00:00Z");
        var toOnly = await ListAsync(api, "createdTo=2026-01-03T10:00:00Z");
        var both = await ListAsync(api, "createdFrom=2026-01-02T10:00:00Z&createdTo=2026-01-03T10:00:00Z");

        Assert.Equal(["j2", "j1"], Names(fromOnly));
        Assert.Equal(["j1", "j0"], Names(toOnly));
        Assert.Equal(["j1"], Names(both));
        Assert.Equal(1, both.GetProperty("totalCount").GetInt64());
    }

    [RequiresDockerFact]
    public async Task List_DateWithoutATime_MeansMidnightUtc()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateOneJobPerDayAsync(api);

        // j1 was created at 10:00 on 2026-01-02, so it is after midnight of that day and not before it.
        var from = await ListAsync(api, "createdFrom=2026-01-02");
        var to = await ListAsync(api, "createdTo=2026-01-02");

        Assert.Equal(["j2", "j1"], Names(from));
        Assert.Equal(["j0"], Names(to));
    }

    [RequiresDockerFact]
    public async Task List_TimeWithAnOffset_IsConvertedToUtc()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await CreateOneJobPerDayAsync(api);

        // 12:00 at +02:00 is 10:00 UTC, the creation time of j1. The + must be sent as %2B, or it reads as a space.
        var atTheSameInstant = await ListAsync(api, "createdFrom=2026-01-02T12:00:00%2B02:00");
        var oneSecondLater = await ListAsync(api, "createdFrom=2026-01-02T12:00:01%2B02:00");

        Assert.Equal(["j2", "j1"], Names(atTheSameInstant));
        Assert.Equal(["j2"], Names(oneSecondLater));
    }

    [RequiresDockerFact]
    public async Task List_UpdatedRange_FiltersOnTheLastChange()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var ids = await CreateOneJobPerDayAsync(api);
        await api.ExecuteAsync($"""UPDATE jobs SET "UpdatedAt" = '2026-02-01T00:00:00Z' WHERE "Id" = '{ids[0]}'""");

        var recent = await ListAsync(api, "updatedFrom=2026-02-01");
        var before = await ListAsync(api, "updatedTo=2026-02-01");

        Assert.Equal(["j0"], Names(recent));
        Assert.Equal(["j2", "j1"], Names(before));
    }

    [RequiresDockerFact]
    public async Task List_StartedAndFinishedRanges_NeverMatchJobsThatHaveNotReachedThatPoint()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var ids = await CreateOneJobPerDayAsync(api);
        await api.ExecuteAsync(
            $"""UPDATE jobs SET "StartedAt" = '2026-01-02T10:05:00Z', "FinishedAt" = '2026-01-02T10:30:00Z' WHERE "Id" = '{ids[1]}'""");
        await api.ExecuteAsync($"""UPDATE jobs SET "StartedAt" = '2026-01-03T10:05:00Z' WHERE "Id" = '{ids[2]}'""");

        var started = await ListAsync(api, "startedFrom=2026-01-01");
        var startedBefore = await ListAsync(api, "startedTo=2026-01-03");
        var finished = await ListAsync(api, "finishedFrom=2026-01-01");
        var finishedBefore = await ListAsync(api, "finishedTo=2027-01-01");

        Assert.Equal(["j2", "j1"], Names(started));
        Assert.Equal(["j1"], Names(startedBefore));
        Assert.Equal(["j1"], Names(finished));
        Assert.Equal(["j1"], Names(finishedBefore));
    }

    [RequiresDockerFact]
    public async Task List_DeletedRange_ReturnsDeletedJobsWithoutIncludeDeleted()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var ids = await CreateOneJobPerDayAsync(api);
        await api.ExecuteAsync($"""UPDATE jobs SET "DeletedAt" = '2026-01-04T00:00:00Z' WHERE "Id" = '{ids[0]}'""");
        await api.ExecuteAsync($"""UPDATE jobs SET "DeletedAt" = '2026-01-06T00:00:00Z' WHERE "Id" = '{ids[1]}'""");

        var any = await ListAsync(api, "deletedFrom=2026-01-01");
        var late = await ListAsync(api, "deletedFrom=2026-01-05");
        var early = await ListAsync(api, "deletedTo=2026-01-05");

        Assert.Equal(["j1", "j0"], Names(any));
        Assert.Equal(["j1"], Names(late));
        Assert.Equal(["j0"], Names(early));
    }

    [RequiresDockerFact]
    public async Task List_BadDates_Return400WithTheErrorCodeAndTheFieldName()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var notIso = await api.Client.GetAsync("/jobs?createdFrom=01/02/2026");
        using var plusAsSpace = await api.Client.GetAsync("/jobs?updatedTo=2026-01-02T12:00:00+02:00");
        using var backwards = await api.Client.GetAsync("/jobs?createdFrom=2026-01-03&createdTo=2026-01-02");
        using var empty = await api.Client.GetAsync("/jobs?startedFrom=2026-01-02&startedTo=2026-01-02");

        Assert.Equal(HttpStatusCode.BadRequest, notIso.StatusCode);
        var notIsoProblem = await ReadAsync(notIso);
        Assert.Equal("query.date_invalid", notIsoProblem.GetProperty("code").GetString());
        Assert.Contains("createdFrom", notIsoProblem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, plusAsSpace.StatusCode);
        var spaceProblem = await ReadAsync(plusAsSpace);
        Assert.Equal("query.date_invalid", spaceProblem.GetProperty("code").GetString());
        Assert.Contains("updatedTo", spaceProblem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        var backwardsProblem = await ReadAsync(backwards);
        Assert.Equal("query.date_range_invalid", backwardsProblem.GetProperty("code").GetString());
        Assert.Contains("createdFrom must be before createdTo", backwardsProblem.GetProperty("detail").GetString());
        Assert.Equal("query.date_range_invalid", (await ReadAsync(empty)).GetProperty("code").GetString());
    }

    [RequiresDockerFact]
    public async Task List_IsAnonymousForNow()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        var endpoint = api.FindEndpoint("GET", "/jobs");

        Assert.NotNull(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
    }

    [RequiresDockerFact]
    public async Task GetById_IsAnonymousForNow()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        var endpoint = api.FindEndpoint("GET", "/jobs/{id}");

        Assert.NotNull(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
    }
}
