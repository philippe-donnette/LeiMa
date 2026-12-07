using LeiMa.Common.Testing;
using LeiMa.Runner.Application.TaskTypes;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests that the Api reads the configured task types, checks them when it starts, and offers them as the <see cref="ITaskProvider"/>.</summary>
[Collection(PostgresCollection.Name)]
public class TaskTypeConfigurationTests(PostgreSqlFixture postgres)
{
    private static (string Key, string Value)[] ListType(int index, string type, string? polling = null) =>
    [
        ($"Runner:TaskTypes:{index}:Type", type),
        ($"Runner:TaskTypes:{index}:ActionUrl", "https://provider.example.com/tasks/" + type),
        ($"Runner:TaskTypes:{index}:StatusUrl", "https://provider.example.com/tasks/{executionId}"),
        .. polling is null ? [] : new[] { ($"Runner:TaskTypes:{index}:PollingIntervalSeconds", polling) },
    ];

    [RequiresDockerFact]
    public async Task Startup_NoTaskTypesConfigured_StartsAndEveryTypeIsUnknown()
    {
        await using var api = await RunnerApiHost.CreateWithoutTaskTypesAsync(postgres);

        var result = await api.GetRequiredService<ITaskProvider>().GetAsync("provider.list", CancellationToken.None);

        Assert.Equal(ITaskProvider.UnknownTypeCode, result.Error.Code);
    }

    [RequiresDockerFact]
    public async Task Startup_TaskTypesConfigured_TheProviderResolvesThem()
    {
        await using var api = await RunnerApiHost.CreateWithoutTaskTypesAsync(postgres, [.. ListType(0, "provider.list"), .. ListType(1, "provider.sync", polling: "2")]);
        var provider = api.GetRequiredService<ITaskProvider>();

        var list = await provider.GetAsync("provider.list", CancellationToken.None);
        var sync = await provider.GetAsync("provider.sync", CancellationToken.None);
        var other = await provider.GetAsync("Provider.List", CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(5), list.Value.PollingInterval);
        Assert.Equal(new Uri("https://provider.example.com/tasks/provider.list"), list.Value.ActionUrl);
        Assert.Equal(TimeSpan.FromSeconds(2), sync.Value.PollingInterval);
        Assert.Equal(TimeSpan.FromHours(1), sync.Value.DefaultTimeout);
        Assert.True(other.IsFailure);
    }

    [RequiresDockerFact]
    public async Task Startup_TheProviderAndTheCatalogAreTheSameInstance()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        Assert.Same(api.GetRequiredService<TaskTypeCatalog>(), api.GetRequiredService<ITaskProvider>());
    }

    [RequiresDockerFact]
    public async Task Startup_WrongEntry_StopsTheServiceNamingTheEntry()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => RunnerApiHost.CreateWithoutTaskTypesAsync(postgres, [.. ListType(0, "provider.list"), ("Runner:TaskTypes:1:Type", "provider.sync")]));

        Assert.Contains("Runner:TaskTypes:1 ('provider.sync'): ActionUrl is required.", error.ToString());
    }

    [RequiresDockerFact]
    public async Task Startup_ExplicitTimeoutAboveTheMaximum_StopsTheService()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => RunnerApiHost.CreateWithoutTaskTypesAsync(postgres, [.. ListType(0, "provider.list"), ("Runner:TaskTypes:0:DefaultTimeoutSeconds", "120"), ("Runner:Limits:MaxTaskTimeoutSeconds", "60")]));

        Assert.Contains("DefaultTimeoutSeconds must be from 1 to 60", error.ToString());
    }

    [RequiresDockerFact]
    public async Task Startup_WrongEntry_DoesNotRepeatTheUrlsInTheMessage()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => RunnerApiHost.CreateWithoutTaskTypesAsync(postgres, ("Runner:TaskTypes:0:Type", "t"), ("Runner:TaskTypes:0:ActionUrl", "https://user:secret@provider.example.com/x")));

        Assert.DoesNotContain("secret", error.ToString());
    }
}
