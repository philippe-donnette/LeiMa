using System.Net;
using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;
using LeiMa.Runner.Infrastructure.Tokens;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests what the registration of the task client sets up besides the retries: what is logged and how big an answer may be.</summary>
public class TaskClientRegistrationTests
{
    private readonly FakeTimeProvider _time = new();

    private ServiceProvider Provider(StubHttpHandler handler)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ITokenProvider, NoTokenProvider>();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddFakeLogging());
        services.AddTaskClient();
        services.AddHttpClient<ITaskClient, HttpTaskClient>().ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static StartTaskRequest StartRequest() => new(
        new Uri("https://secret-provider.example.com/tasks/sync?key=secret-key"),
        JsonDocument.Parse("""{"customerId":"c-1"}""").RootElement,
        "task-1:1",
        "job-1-1-1");

    private async Task<T> RunAsync<T>(Task<T> call)
    {
        while (!call.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        return await call;
    }

    [Fact]
    public async Task Calls_LogNoUrlFromAnyLogger()
    {
        await using var provider = Provider(StubHttpHandler.Answering(HttpStatusCode.OK, """{"executionId":"e-1"}"""));

        await provider.GetRequiredService<ITaskClient>().StartAsync(StartRequest(), CancellationToken.None);

        var entries = provider.GetFakeLogCollector().GetSnapshot();
        Assert.NotEmpty(entries);
        Assert.DoesNotContain(entries, entry => entry.Message.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, entry => entry.Message.Contains("example.com", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Start_AnswerOfTheLargestSize_IsRead()
    {
        var padding = new string('x', TaskClientRegistration.MaxResponseBytes - 100);
        await using var provider = Provider(StubHttpHandler.Answering(HttpStatusCode.OK, $$"""{"executionId":"e-1","padding":"{{padding}}"}"""));

        var result = await provider.GetRequiredService<ITaskClient>().StartAsync(StartRequest(), CancellationToken.None);

        Assert.Equal("e-1", result.Value);
    }

    [Fact]
    public async Task Start_AnswerOverTheLimit_IsATransientFailureAndIsNotRead()
    {
        var padding = new string('x', TaskClientRegistration.MaxResponseBytes);
        await using var provider = Provider(StubHttpHandler.Answering(HttpStatusCode.OK, $$"""{"executionId":"e-1","padding":"{{padding}}"}"""));

        var result = await RunAsync(provider.GetRequiredService<ITaskClient>().StartAsync(StartRequest(), CancellationToken.None).AsTask());

        Assert.Equal(TaskCallFailureKind.Transient, result.Failure!.Kind);
    }
}
