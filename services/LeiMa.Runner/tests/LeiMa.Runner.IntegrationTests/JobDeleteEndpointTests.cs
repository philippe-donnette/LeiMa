using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Domain;
using Microsoft.AspNetCore.Authorization;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Deletes jobs over HTTP from the whole Runner Api, running against a real PostgreSQL database.</summary>
[Collection(PostgresCollection.Name)]
public class JobDeleteEndpointTests(PostgreSqlFixture postgres)
{
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static Task SetStatusAsync(RunnerApiHost api, Guid id, JobStatus status) =>
        api.ExecuteAsync($"""UPDATE jobs SET "Status" = '{status}' WHERE "Id" = '{id}'""");

    [RequiresDockerFact]
    public async Task Delete_FailedJob_Returns204AndTheJobLeavesTheListButCanStillBeRead()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        await SetStatusAsync(api, id, JobStatus.Failed);

        using var response = await api.Client.DeleteAsync($"/jobs/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        var list = await ReadAsync(await api.Client.GetAsync("/jobs"));
        Assert.Equal(0, list.GetProperty("totalCount").GetInt64());
        var withDeleted = await ReadAsync(await api.Client.GetAsync("/jobs?includeDeleted=true"));
        Assert.Equal(1, withDeleted.GetProperty("totalCount").GetInt64());
        var job = await ReadAsync(await api.Client.GetAsync($"/jobs/{id}"));
        Assert.Equal(2, job.GetProperty("tasks").GetArrayLength());
    }

    [RequiresDockerFact]
    public async Task Delete_Job_SetsTheDeletionTimeAndMovesUpdatedAt()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        var createdAt = api.Now;
        await SetStatusAsync(api, id, JobStatus.Succeeded);
        api.Advance(TimeSpan.FromHours(1));

        using var response = await api.Client.DeleteAsync($"/jobs/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var job = await ReadAsync(await api.Client.GetAsync($"/jobs/{id}"));
        Assert.Equal(createdAt.AddHours(1), job.GetProperty("deletedAt").GetDateTimeOffset());
        Assert.Equal(createdAt.AddHours(1), job.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(createdAt, job.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal("Succeeded", job.GetProperty("status").GetString());
    }

    [RequiresDockerFact]
    public async Task Delete_JobThatIsAlreadyDeleted_Returns204AndKeepsTheFirstDeletionTime()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        await SetStatusAsync(api, id, JobStatus.Cancelled);
        var firstTime = api.Now;
        await api.Client.DeleteAsync($"/jobs/{id}");
        api.Advance(TimeSpan.FromHours(2));

        using var response = await api.Client.DeleteAsync($"/jobs/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var job = await ReadAsync(await api.Client.GetAsync($"/jobs/{id}"));
        Assert.Equal(firstTime, job.GetProperty("deletedAt").GetDateTimeOffset());
    }

    [RequiresDockerFact]
    public async Task Delete_QueuedJob_Returns409WithTheErrorCodeAndTheJobStaysLive()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();

        using var response = await api.Client.DeleteAsync($"/jobs/{id}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal("job.not_deletable", problem.GetProperty("code").GetString());
        Assert.Contains("Stop or cancel it first", problem.GetProperty("detail").GetString());
        var job = await ReadAsync(await api.Client.GetAsync($"/jobs/{id}"));
        Assert.Equal(JsonValueKind.Null, job.GetProperty("deletedAt").ValueKind);
    }

    [RequiresDockerFact]
    public async Task Delete_RunningJob_Returns409WithTheErrorCode()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        await SetStatusAsync(api, id, JobStatus.Running);

        using var response = await api.Client.DeleteAsync($"/jobs/{id}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("job.not_deletable", (await ReadAsync(response)).GetProperty("code").GetString());
    }

    [RequiresDockerFact]
    public async Task Delete_UnknownJob_Returns404WithTheErrorCode()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.DeleteAsync($"/jobs/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("job.not_found", (await ReadAsync(response)).GetProperty("code").GetString());
    }

    [RequiresDockerFact]
    public async Task Delete_IdThatIsNotAGuid_IsRefused()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.DeleteAsync("/jobs/not-a-guid");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [RequiresDockerFact]
    public async Task DeleteHard_SoftDeletedJob_Returns204AndTheJobIsGoneForGoodWhileOthersStay()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var removed = await api.CreateJobAsync("removed");
        var kept = await api.CreateJobAsync("kept");
        await SetStatusAsync(api, removed, JobStatus.Failed);
        await api.Client.DeleteAsync($"/jobs/{removed}");

        using var response = await api.Client.DeleteAsync($"/jobs/{removed}?hard=true");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var gone = await api.Client.GetAsync($"/jobs/{removed}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        var list = await ReadAsync(await api.Client.GetAsync("/jobs?includeDeleted=true"));
        Assert.Equal(1, list.GetProperty("totalCount").GetInt64());
        Assert.Equal(kept, list.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(1, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task DeleteHard_ValueIgnoresCaseAndSpaces()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        await SetStatusAsync(api, id, JobStatus.Cancelled);
        await api.Client.DeleteAsync($"/jobs/{id}");

        using var response = await api.Client.DeleteAsync($"/jobs/{id}?hard=%20TRUE%20");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task DeleteHard_LiveJob_Returns409WithTheErrorCodeAndTheJobStays()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        await SetStatusAsync(api, id, JobStatus.Failed);

        using var response = await api.Client.DeleteAsync($"/jobs/{id}?hard=true");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal("job.not_soft_deleted", problem.GetProperty("code").GetString());
        Assert.Contains("hard=true", problem.GetProperty("detail").GetString());
        Assert.Equal(1, await api.CountJobsAsync());
        var job = await ReadAsync(await api.Client.GetAsync($"/jobs/{id}"));
        Assert.Equal(JsonValueKind.Null, job.GetProperty("deletedAt").ValueKind);
    }

    [RequiresDockerFact]
    public async Task DeleteHard_False_SoftDeletesLikeNoParameter()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        await SetStatusAsync(api, id, JobStatus.Succeeded);

        using var response = await api.Client.DeleteAsync($"/jobs/{id}?hard=false");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var job = await ReadAsync(await api.Client.GetAsync($"/jobs/{id}"));
        Assert.Equal(api.Now, job.GetProperty("deletedAt").GetDateTimeOffset());
    }

    [RequiresDockerFact]
    public async Task DeleteHard_UnknownJob_Returns404()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.DeleteAsync($"/jobs/{Guid.NewGuid()}?hard=true");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("job.not_found", (await ReadAsync(response)).GetProperty("code").GetString());
    }

    [RequiresDockerFact]
    public async Task DeleteHard_WrongValue_Returns400WithTheErrorCodeAndNothingChanges()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var id = await api.CreateJobAsync();
        await SetStatusAsync(api, id, JobStatus.Failed);

        using var response = await api.Client.DeleteAsync($"/jobs/{id}?hard=maybe");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("query.hard_invalid", (await ReadAsync(response)).GetProperty("code").GetString());
        var job = await ReadAsync(await api.Client.GetAsync($"/jobs/{id}"));
        Assert.Equal(JsonValueKind.Null, job.GetProperty("deletedAt").ValueKind);
    }

    [RequiresDockerFact]
    public async Task Delete_IsAnonymousForNow()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        var endpoint = api.FindEndpoint("DELETE", "/jobs/{id}");

        Assert.NotNull(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
    }
}
