using System.Net.Http.Json;
using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using LeiMa.Runner.Infrastructure;
using LeiMa.Runner.Infrastructure.Persistence;
using Microsoft.AspNetCore.Routing;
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
        StartAsync(postgres, DefaultTaskTypes, settings);

    /// <summary>Starts the Api like <see cref="CreateAsync"/>, but with no task types configured except the ones in the settings.</summary>
    /// <param name="postgres">The shared PostgreSQL fixture.</param>
    /// <param name="settings">Configuration values that replace the Api's, such as <c>Runner:TaskTypes:0:Type</c>.</param>
    /// <returns>The host; dispose it when done.</returns>
    public static Task<RunnerApiHost> CreateWithoutTaskTypesAsync(PostgreSqlFixture postgres, params (string Key, string Value)[] settings) =>
        StartAsync(postgres, [], settings);

    /// <summary>Starts the Api on a new database, with the given task types configured first and the settings applied after them.</summary>
    /// <param name="postgres">The shared PostgreSQL fixture.</param>
    /// <param name="taskTypes">The names of the task types to configure, each with placeholder URLs.</param>
    /// <param name="settings">Configuration values that replace the Api's.</param>
    /// <returns>The host.</returns>
    private static async Task<RunnerApiHost> StartAsync(PostgreSqlFixture postgres, string[] taskTypes, (string Key, string Value)[] settings)
    {
        var factory = new LeiMaWebApplicationFactory<Program>()
            .WithSetting($"ConnectionStrings:{DependencyInjection.ConnectionStringName}", await postgres.CreateDatabaseAsync());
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
}
