using System.Net.Http.Json;
using System.Text.Json;
using LeiMa.Common;
using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;
using LeiMa.Runner.Infrastructure;
using LeiMa.Runner.Infrastructure.Http;
using LeiMa.Runner.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>The whole Runner Api running in memory on one new, migrated test database, with an HTTP client for it.</summary>
internal sealed class RunnerApiHost : IAsyncDisposable
{
    private readonly LeiMaWebApplicationFactory<Program> _factory;

    private RunnerApiHost(LeiMaWebApplicationFactory<Program> factory)
    {
        _factory = factory;
        Client = factory.CreateClient();
    }

    /// <summary>Gets the client that sends requests to the Api.</summary>
    public HttpClient Client { get; }

    /// <summary>Gets the time on the fake clock the Api uses, which only moves when the test advances it.</summary>
    public DateTimeOffset Now => _factory.Clock.GetUtcNow();

    /// <summary>Moves the fake clock of the Api forward, so that jobs created next get a later creation time.</summary>
    /// <param name="time">How far to move the clock.</param>
    public void Advance(TimeSpan time) => _factory.Clock.Advance(time);

    /// <summary>Gets a service from the Api's container, for example to check what configuration produced.</summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    public T GetRequiredService<T>()
        where T : notnull => _factory.Services.GetRequiredService<T>();

    /// <summary>Creates a scope of the Api's container, for the services that live per scope, such as the use cases and the task executor.</summary>
    /// <returns>The scope; dispose it when done.</returns>
    public AsyncServiceScope CreateScope() => _factory.Services.CreateAsyncScope();

    /// <summary>The task types the Api knows by default in tests: the ones the tests put in their jobs. Real types come from <c>Runner:TaskTypes</c>.</summary>
    private static readonly string[] DefaultTaskTypes = ["a", "b", "c", "t", "x", "y", "provider.list", "provider.ping", "provider.sync"];

    /// <summary>Starts the Api on a new database in the shared container and applies the migrations, knowing <see cref="DefaultTaskTypes"/>.</summary>
    /// <param name="postgres">The shared PostgreSQL fixture.</param>
    /// <param name="settings">Configuration values that replace the Api's, such as <c>Runner:Limits:MaxTasksPerJob</c>.</param>
    /// <returns>The host; dispose it when done.</returns>
    public static Task<RunnerApiHost> CreateAsync(PostgreSqlFixture postgres, params (string Key, string Value)[] settings) =>
        StartAsync(postgres, DefaultTaskTypes, settings, null);

    /// <summary>Starts the Api like <see cref="CreateAsync"/>, but its task client talks to the given fake provider instead of the network.</summary>
    /// <param name="postgres">The shared PostgreSQL fixture.</param>
    /// <param name="provider">The fake provider that answers the task action and status calls.</param>
    /// <param name="settings">Configuration values that replace the Api's, such as <c>Runner:Execution:RetryDelaySeconds</c>.</param>
    /// <returns>The host; dispose it when done.</returns>
    public static Task<RunnerApiHost> CreateWithProviderAsync(PostgreSqlFixture postgres, FakeProvider provider, params (string Key, string Value)[] settings) =>
        StartAsync(postgres, DefaultTaskTypes, settings, provider);

    /// <summary>Starts the Api like <see cref="CreateAsync"/>, but with no task types configured except the ones in the settings.</summary>
    /// <param name="postgres">The shared PostgreSQL fixture.</param>
    /// <param name="settings">Configuration values that replace the Api's, such as <c>Runner:TaskTypes:0:Type</c>.</param>
    /// <returns>The host; dispose it when done.</returns>
    public static Task<RunnerApiHost> CreateWithoutTaskTypesAsync(PostgreSqlFixture postgres, params (string Key, string Value)[] settings) =>
        StartAsync(postgres, [], settings, null);

    /// <summary>Starts the Api on a new database, with the given task types configured first and the settings applied after them.</summary>
    /// <param name="postgres">The shared PostgreSQL fixture.</param>
    /// <param name="taskTypes">The names of the task types to configure, each with placeholder URLs.</param>
    /// <param name="settings">Configuration values that replace the Api's.</param>
    /// <param name="provider">The fake provider the task client talks to, or <see langword="null"/> for the real network.</param>
    /// <returns>The host.</returns>
    private static async Task<RunnerApiHost> StartAsync(
        PostgreSqlFixture postgres, string[] taskTypes, (string Key, string Value)[] settings, FakeProvider? provider)
    {
        var factory = new ProviderApiFactory(provider)
            .WithSetting($"ConnectionStrings:{DependencyInjection.ConnectionStringName}", await postgres.CreateDatabaseAsync());

        // Tests run the tasks themselves, so the background service must not take their jobs; a test that wants it turns it on.
        factory.WithSetting("Runner:RunJobs", "false");
        for (var index = 0; index < taskTypes.Length; index++)
        {
            factory.WithSetting($"Runner:TaskTypes:{index}:Type", taskTypes[index]);
            factory.WithSetting($"Runner:TaskTypes:{index}:ActionUrl", "https://provider.example.com/tasks");
            factory.WithSetting($"Runner:TaskTypes:{index}:StatusUrl", "https://provider.example.com/tasks/{executionId}");
        }

        foreach (var (key, value) in settings)
        {
            factory.WithSetting(key, value);
        }

        await RunnerDatabase.MigrateAsync(factory.Services, NullLogger.Instance, CancellationToken.None);
        return new RunnerApiHost(factory);
    }

    /// <summary>Loads a job straight from the database, in its own scope, to check what the Api stored.</summary>
    /// <param name="id">The id of the job.</param>
    /// <returns>The job, or <see langword="null"/> if none has that id.</returns>
    public async Task<Job?> LoadJobAsync(Guid id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IJobRepository>().GetAsync(id, CancellationToken.None);
    }

    /// <summary>Finds the endpoint the Api maps for a method and route, to inspect its metadata.</summary>
    /// <param name="method">The HTTP method, such as <c>POST</c>.</param>
    /// <param name="route">The route pattern, such as <c>/jobs</c>.</param>
    /// <returns>The endpoint.</returns>
    public RouteEndpoint FindEndpoint(string method, string route)
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        return endpoints.SingleOrDefault(endpoint => string.Equals(endpoint.RoutePattern.RawText?.TrimEnd('/'), route.TrimEnd('/'), StringComparison.Ordinal)
                && endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) == true)
            ?? throw new InvalidOperationException(
                $"No {method} endpoint for '{route}'. Mapped: {string.Join(", ", endpoints.Select(e => $"'{e.RoutePattern.RawText}'"))}");
    }

    /// <summary>Runs SQL straight on the database, to set up states the Api cannot reach yet, such as a soft-deleted job.</summary>
    /// <param name="sql">The SQL statement.</param>
    /// <returns>A task that completes when the statement has run.</returns>
    public async Task ExecuteAsync(string sql)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RunnerDbContext>().Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>Creates a job with two tasks through <c>POST /jobs</c>.</summary>
    /// <param name="name">The name of the job.</param>
    /// <returns>The id of the new job.</returns>
    public async Task<Guid> CreateJobAsync(string name = "Nightly sync")
    {
        var job = new
        {
            name,
            tasks = new[] { new { taskType = "provider.list" }, new { taskType = "provider.sync" } },
        };
        using var response = await Client.PostAsJsonAsync("/jobs", job);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>Creates a job with one <c>provider.sync</c> task whose parameters tell the <see cref="FakeProvider"/> how the execution ends.</summary>
    /// <param name="outcome">What the fake provider does: <c>succeed</c>, <c>fail</c>, <c>never</c> or <c>reject</c>.</param>
    /// <param name="timeoutSeconds">The timeout of the task, or <see langword="null"/> for the task type's default.</param>
    /// <returns>The id of the new job.</returns>
    public async Task<Guid> CreateTaskJobAsync(string outcome = "succeed", int? timeoutSeconds = null)
    {
        var job = new { name = "Execution", tasks = new[] { new { taskType = "provider.sync", parameters = new { outcome }, timeoutSeconds } } };
        using var response = await Client.PostAsJsonAsync("/jobs", job);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Creates a job with two <c>provider.sync</c> tasks: the first succeeds, and the second has the given parameters, which can use the output of the first.
    /// </summary>
    /// <param name="secondParameters">The parameters of the second task, with an <c>outcome</c> for the <see cref="FakeProvider"/>.</param>
    /// <returns>The id of the new job.</returns>
    public async Task<Guid> CreateTwoTaskJobAsync(object secondParameters)
    {
        var job = new
        {
            name = "Placeholders",
            tasks = new[]
            {
                new { taskType = "provider.sync", parameters = (object)new { outcome = "succeed" } },
                new { taskType = "provider.sync", parameters = secondParameters },
            },
        };
        using var response = await Client.PostAsJsonAsync("/jobs", job);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Runs the task executor on one task, like a worker would, and lets the fake clock run one second at a time until it is done, so that the polling
    /// waits and the retries take no real time.
    /// </summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The position of the task in the job.</param>
    /// <returns>The result of the executor; the state of the task is in <see cref="LoadJobAsync"/>.</returns>
    public async Task<Result> ExecuteTaskAsync(Guid jobId, int position = 1)
    {
        await using var scope = CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<TaskExecutor>().ExecuteAsync(jobId, position, CancellationToken.None);
        while (!execution.IsCompleted)
        {
            Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        return await execution;
    }

    /// <summary>
    /// Waits for the background service to bring a job to a status, and lets the fake clock run one second at a time meanwhile, so that the queue
    /// and polling waits take no real time. Needs a host started with <c>Runner:RunJobs</c> turned on.
    /// </summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="status">The status to wait for.</param>
    /// <returns>The job in that status.</returns>
    /// <exception cref="TimeoutException">The job did not get there in half a minute of real time.</exception>
    public async Task<Job> WaitForJobAsync(Guid jobId, JobStatus status)
    {
        var giveUp = Task.Delay(TimeSpan.FromSeconds(30));
        while (true)
        {
            var job = await LoadJobAsync(jobId) ?? throw new InvalidOperationException("The job was not found.");
            if (job.Status == status)
            {
                return job;
            }

            if (giveUp.IsCompleted)
            {
                throw new TimeoutException($"The job is {job.Status}, not {status}.");
            }

            Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }
    }

    /// <summary>Puts a pending task in the state a stopped Runner leaves it in: <c>Running</c>, with the execution id if the provider had given one.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="position">The position of the task in the job.</param>
    /// <param name="executionId">The execution id to store, or <see langword="null"/> if the Runner stopped before it got one.</param>
    /// <returns>A task that completes when the state is saved.</returns>
    public async Task MarkTaskRunningAsync(Guid jobId, int position = 1, string? executionId = null)
    {
        await using var scope = CreateScope();
        var jobs = scope.ServiceProvider.GetRequiredService<IJobRepository>();
        var task = (await jobs.GetAsync(jobId, CancellationToken.None))!.Tasks.Single(candidate => candidate.Position == position);
        Assert.True(task.Start(Now).IsSuccess);
        if (executionId is not null)
        {
            Assert.True(task.SetExecutionId(executionId).IsSuccess);
        }

        Assert.True((await jobs.SaveChangesAsync(CancellationToken.None)).IsSuccess);
    }

    /// <summary>Counts the jobs in the database.</summary>
    /// <returns>The number of jobs.</returns>
    public async Task<int> CountJobsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RunnerDbContext>().Jobs.CountAsync();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
    }

    /// <summary>The Api factory that, when it has a fake provider, makes the task client talk to it instead of the network.</summary>
    private sealed class ProviderApiFactory(FakeProvider? provider) : LeiMaWebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (provider is not null)
            {
                builder.ConfigureTestServices(services =>
                    services.AddHttpClient<ITaskClient, HttpTaskClient>().ConfigurePrimaryHttpMessageHandler(() => provider));
            }
        }
    }
}
