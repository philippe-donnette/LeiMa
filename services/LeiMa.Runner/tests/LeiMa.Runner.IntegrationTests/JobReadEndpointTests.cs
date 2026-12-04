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

    [RequiresDockerFact]
    public async Task GetById_IsAnonymousForNow()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        var endpoint = api.FindEndpoint("GET", "/jobs/{id}");

        Assert.NotNull(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
    }
}
