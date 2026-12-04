using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LeiMa.Common.Testing;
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
