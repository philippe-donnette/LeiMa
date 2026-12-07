using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Jobs;
using Microsoft.AspNetCore.Http.Metadata;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Sends HTTP requests to the whole Runner Api, running against a real PostgreSQL database.</summary>
[Collection(PostgresCollection.Name)]
public class JobEndpointTests(PostgreSqlFixture postgres)
{
    private const int OneMegabyte = 1_048_576;

    private static JsonContent Body(object body) => JsonContent.Create(body);

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static object ValidJob() => new
    {
        name = "Nightly sync",
        description = "Copies customers",
        tasks = new object[]
        {
            new { taskType = "provider.list", parameters = new { page = 1 }, timeoutSeconds = 90 },
            new { taskType = "provider.sync", parameters = new { customerId = "{{tasks.1.output.items[0].id}}" } },
        },
    };

    [RequiresDockerFact]
    public async Task Post_ValidJob_Returns201WithTheJobAndItsLocation()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(ValidJob()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var job = await ReadAsync(response);
        var id = job.GetProperty("id").GetGuid();
        Assert.Equal($"/jobs/{id}", response.Headers.Location?.ToString());
        Assert.Equal("Nightly sync", job.GetProperty("name").GetString());
        Assert.Equal("Copies customers", job.GetProperty("description").GetString());
        Assert.Equal("Queued", job.GetProperty("status").GetString());
        var tasks = job.GetProperty("tasks");
        Assert.Equal(2, tasks.GetArrayLength());
        Assert.Equal(1, tasks[0].GetProperty("position").GetInt32());
        Assert.Equal("provider.list", tasks[0].GetProperty("taskType").GetString());
        Assert.Equal(90, tasks[0].GetProperty("timeoutSeconds").GetDouble());
        Assert.Equal(JsonValueKind.Null, tasks[1].GetProperty("timeoutSeconds").ValueKind);
        Assert.Equal("{{tasks.1.output.items[0].id}}", tasks[1].GetProperty("parameters").GetProperty("customerId").GetString());
        Assert.Equal("Pending", tasks[1].GetProperty("status").GetString());
    }

    [RequiresDockerFact]
    public async Task Post_ValidJob_ReturnsTheTimesOfTheJobAndItsTasks()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(ValidJob()));

        var job = await ReadAsync(response);
        Assert.Equal(api.Now, job.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(api.Now, job.GetProperty("updatedAt").GetDateTimeOffset());
        foreach (var name in new[] { "startedAt", "finishedAt", "deletedAt" })
        {
            Assert.Equal(JsonValueKind.Null, job.GetProperty(name).ValueKind);
        }

        foreach (var task in job.GetProperty("tasks").EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Null, task.GetProperty("startedAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, task.GetProperty("finishedAt").ValueKind);
        }
    }

    [RequiresDockerFact]
    public async Task Limits_MaxPageSize_DefaultsToOneHundredAndCanBeConfigured()
    {
        await using var defaults = await RunnerApiHost.CreateAsync(postgres);
        await using var configured = await RunnerApiHost.CreateAsync(postgres, ("Runner:Limits:MaxPageSize", "25"));

        Assert.Equal(100, defaults.GetRequiredService<JobListLimits>().MaxPageSize);
        Assert.Equal(25, configured.GetRequiredService<JobListLimits>().MaxPageSize);
    }

    [RequiresDockerFact]
    public async Task Startup_MaxPageSizeOutOfRange_StopsTheService()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => RunnerApiHost.CreateAsync(postgres, ("Runner:Limits:MaxPageSize", "0")));

        Assert.Contains("MaxPageSize", error.ToString());
    }

    [RequiresDockerFact]
    public async Task Post_ValidJob_IsStoredQueued()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(ValidJob()));

        var id = (await ReadAsync(response)).GetProperty("id").GetGuid();
        var stored = await api.LoadJobAsync(id);
        Assert.NotNull(stored);
        Assert.Equal("Nightly sync", stored.Name);
        Assert.Equal(Domain.JobStatus.Queued, stored.Status);
        Assert.Equal(["provider.list", "provider.sync"], stored.Tasks.Select(t => t.TaskType));
        Assert.Equal(TimeSpan.FromSeconds(90), stored.Tasks[0].Timeout);
    }

    [RequiresDockerFact]
    public async Task Post_TaskWithoutParameters_IsAcceptedAndStoredAsAnEmptyObject()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(new { name = "Ping", tasks = new[] { new { taskType = "provider.ping" } } }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var parameters = (await ReadAsync(response)).GetProperty("tasks")[0].GetProperty("parameters");
        Assert.Equal(JsonValueKind.Object, parameters.ValueKind);
        Assert.Empty(parameters.EnumerateObject());
    }

    [RequiresDockerFact]
    public async Task Post_TaskOfAnUnknownType_Returns400NamingTheTaskAndTheTypeAndStoresNothing()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var body = new { name = "Sync", tasks = new[] { new { taskType = "provider.list" }, new { taskType = "provider.nope" } } };

        using var response = await api.Client.PostAsync("/jobs", Body(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal("task.type_unknown", problem.GetProperty("code").GetString());
        Assert.Equal("Task 2: No task type 'provider.nope' is configured.", problem.GetProperty("detail").GetString());
        Assert.Equal(0, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task Post_TaskTypeThatDiffersOnlyInCase_IsUnknown()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(new { name = "Sync", tasks = new[] { new { taskType = "Provider.List" } } }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("task.type_unknown", (await ReadAsync(response)).GetProperty("code").GetString());
    }

    [RequiresDockerFact]
    public async Task Post_NoTaskTypesConfigured_RefusesEveryJob()
    {
        await using var api = await RunnerApiHost.CreateWithoutTaskTypesAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(ValidJob()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("task.type_unknown", (await ReadAsync(response)).GetProperty("code").GetString());
        Assert.Equal(0, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task Post_TaskTypeFromTheConfiguration_IsAccepted()
    {
        await using var api = await RunnerApiHost.CreateWithoutTaskTypesAsync(
            postgres,
            ("Runner:TaskTypes:0:Type", "custom.type"),
            ("Runner:TaskTypes:0:ActionUrl", "https://provider.example.com/tasks"),
            ("Runner:TaskTypes:0:StatusUrl", "https://provider.example.com/tasks/{executionId}"));

        using var response = await api.Client.PostAsync("/jobs", Body(new { name = "Sync", tasks = new[] { new { taskType = "custom.type" } } }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Post_TaskTypeWithSurroundingSpaces_IsAcceptedAndStoredTrimmed()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(new { name = "Sync", tasks = new[] { new { taskType = "  provider.list " } } }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var job = await api.LoadJobAsync((await ReadAsync(response)).GetProperty("id").GetGuid());
        Assert.Equal("provider.list", Assert.Single(job!.Tasks).TaskType);
    }

    [RequiresDockerFact]
    public async Task Post_EmptyName_Returns400WithTheErrorCodeAndStoresNothing()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(new { name = " ", tasks = new[] { new { taskType = "a" } } }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal("job.name_required", problem.GetProperty("code").GetString());
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.Equal(0, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task Post_PlaceholderToALaterTask_Returns400NamingTheTask()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        var body = new
        {
            name = "Sync",
            tasks = new object[] { new { taskType = "a", parameters = new { id = "{{tasks.2.output.id}}" } }, new { taskType = "b" } },
        };

        using var response = await api.Client.PostAsync("/jobs", Body(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal("task.placeholder_reference_invalid", problem.GetProperty("code").GetString());
        Assert.Contains("Task 1", problem.GetProperty("detail").GetString());
        Assert.Equal(0, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task Post_NoTasks_Returns400()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        using var response = await api.Client.PostAsync("/jobs", Body(new { name = "Sync" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("job.tasks_required", (await ReadAsync(response)).GetProperty("code").GetString());
    }

    [RequiresDockerFact]
    public async Task Post_ConfiguredLimits_AreApplied()
    {
        await using var api = await RunnerApiHost.CreateAsync(
            postgres,
            ("Runner:Limits:MaxTasksPerJob", "2"),
            ("Runner:Limits:MaxTaskTimeoutSeconds", "60"));

        using var tooLong = await api.Client.PostAsync("/jobs", Body(new { name = "A", tasks = new[] { new { taskType = "a", timeoutSeconds = 61 } } }));
        using var tooMany = await api.Client.PostAsync("/jobs", Body(new { name = "B", tasks = new[] { new { taskType = "a" }, new { taskType = "b" }, new { taskType = "c" } } }));
        using var atTheLimits = await api.Client.PostAsync("/jobs", Body(new { name = "C", tasks = new object[] { new { taskType = "a", timeoutSeconds = 60 }, new { taskType = "b" } } }));

        Assert.Equal("task.timeout_too_long", (await ReadAsync(tooLong)).GetProperty("code").GetString());
        Assert.Equal("job.too_many_tasks", (await ReadAsync(tooMany)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Created, atTheLimits.StatusCode);
        Assert.Equal(1, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task Post_MalformedJson_Returns400NotAServerError()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        using var content = new StringContent("{ \"name\": ", Encoding.UTF8, "application/json");

        using var response = await api.Client.PostAsync("/jobs", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await api.CountJobsAsync());
    }

    [RequiresDockerFact]
    public async Task Post_EmptyBody_Returns400()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        using var content = new StringContent(string.Empty, Encoding.UTF8, "application/json");

        using var response = await api.Client.PostAsync("/jobs", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [RequiresDockerFact]
    public async Task Post_NotJson_Returns415()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        using var content = new StringContent("name=Sync", Encoding.UTF8, "text/plain");

        using var response = await api.Client.PostAsync("/jobs", content);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    // The in-memory test server does not enforce body size limits, so a big request cannot show the 413 here.
    // Kestrel enforces the limit the endpoint declares (checked by hand: with the default, a 2 MB request got 413
    // ProblemDetails; with a 5 MB limit the same request passed the size check), so these tests pin what the endpoint declares.
    [RequiresDockerFact]
    public async Task Post_Endpoint_DeclaresAOneMegabyteBodyLimitByDefault()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        var limit = api.FindEndpoint("POST", "/jobs").Metadata.GetMetadata<IRequestSizeLimitMetadata>();

        Assert.NotNull(limit);
        Assert.Equal(OneMegabyte, limit.MaxRequestBodySize);
    }

    [RequiresDockerFact]
    public async Task Post_Endpoint_DeclaresTheConfiguredBodyLimit()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres, ("Runner:Limits:MaxRequestBodyBytes", "5000000"));

        var limit = api.FindEndpoint("POST", "/jobs").Metadata.GetMetadata<IRequestSizeLimitMetadata>();

        Assert.NotNull(limit);
        Assert.Equal(5_000_000, limit.MaxRequestBodySize);
    }

    [RequiresDockerFact]
    public async Task Startup_BodyLimitOutOfRange_StopsTheService()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => RunnerApiHost.CreateAsync(postgres, ("Runner:Limits:MaxRequestBodyBytes", "10")));

        Assert.Contains("MaxRequestBodyBytes", error.ToString());
    }

    [RequiresDockerFact]
    public async Task Post_ReturnsTheCorrelationIdHeader()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/jobs") { Content = Body(ValidJob()) };
        request.Headers.Add("X-Correlation-Id", "test-correlation-1");

        using var response = await api.Client.SendAsync(request);

        Assert.Equal("test-correlation-1", Assert.Single(response.Headers.GetValues("X-Correlation-Id")));
    }
}
