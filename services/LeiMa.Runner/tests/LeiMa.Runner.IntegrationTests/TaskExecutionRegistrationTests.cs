using LeiMa.Common.Testing;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;
using LeiMa.Runner.Infrastructure.Tokens;
using Microsoft.Extensions.DependencyInjection;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests that the Api registers what a task needs to run: the executor, the HTTP client and the token provider.</summary>
[Collection(PostgresCollection.Name)]
public class TaskExecutionRegistrationTests(PostgreSqlFixture postgres)
{
    [RequiresDockerFact]
    public async Task Api_ResolvesTheTaskExecutorInAScope()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await using var scope = api.CreateScope();

        var executor = scope.ServiceProvider.GetRequiredService<TaskExecutor>();

        Assert.NotNull(executor);
    }

    [RequiresDockerFact]
    public async Task Api_TheTaskClientIsTheHttpClientOfTheTaskApi()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);
        await using var scope = api.CreateScope();

        var client = scope.ServiceProvider.GetRequiredService<ITaskClient>();

        Assert.IsType<HttpTaskClient>(client);
    }

    [RequiresDockerFact]
    public async Task Api_WithoutAnIdentityService_GivesNoToken()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        var tokens = api.GetRequiredService<ITokenProvider>();

        Assert.IsType<NoTokenProvider>(tokens);
        Assert.Null(await tokens.GetTokenAsync(CancellationToken.None));
    }
}
