using LeiMa.Runner.Application.TaskExecution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace LeiMa.Runner.Infrastructure.Http;

/// <summary>Registers the <see cref="ITaskClient"/> with the retries that ADR 0004 asks for.</summary>
public static class TaskClientRegistration
{
    /// <summary>
    /// The largest answer of a provider that is read, in bytes. A bigger one makes the call fail with a <see cref="HttpRequestException"/>, which counts as transient,
    /// so it is tried again and the task fails when its time is over.
    /// </summary>
    public const int MaxResponseBytes = 1024 * 1024;

    /// <summary>
    /// Registers <see cref="HttpTaskClient"/> as the <see cref="ITaskClient"/>. A call that fails in a way worth trying again (HTTP 408, 429 and 5xx, network errors
    /// and attempts that take over <see cref="TaskClientOptions.AttemptTimeout"/>) is retried <see cref="TaskClientOptions.MaxRetries"/> times with exponential backoff
    /// and jitter, and a <c>Retry-After</c> header of the provider is honoured. There is no circuit breaker. A start call is retried too: the provider recognises it by its idempotency key.
    /// The client needs an <see cref="ITokenProvider"/> and a <see cref="TimeProvider"/> in the services. The <see cref="TaskClientOptions"/> come from the services too:
    /// register them before this call to change them, otherwise <see cref="TaskClientOptions.Default"/> is used.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <returns>The same collection, for chaining.</returns>
    public static IServiceCollection AddTaskClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TaskClientOptions.Default);

        // The pipeline below owns every timeout, so that the default 100 seconds of the HttpClient cannot cut a call with its retries short.
        // RemoveAllLoggers drops the log lines of the client factory, which have the method and the URL of every request; HttpTaskClient logs what is safe.
        services.AddHttpClient<ITaskClient, HttpTaskClient>(client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.MaxResponseContentBufferSize = MaxResponseBytes;
            })
            .RemoveAllLoggers()
            .AddResilienceHandler("task-api", (builder, context) =>
            {
                var options = context.ServiceProvider.GetRequiredService<TaskClientOptions>();
                builder.AddTimeout(options.TotalTimeout);

                // Polly refuses a retry strategy with no retries, so "no retries" means no strategy.
                if (options.MaxRetries > 0)
                {
                    builder.AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = options.MaxRetries,
                        BackoffType = DelayBackoffType.Exponential,
                        UseJitter = true,
                        Delay = options.RetryDelay,
                        ShouldHandle = args => ValueTask.FromResult(IsTransient(args.Outcome)),
                        ShouldRetryAfterHeader = true,
                    });
                }

                builder.AddTimeout(options.AttemptTimeout);
            });

        return services;
    }

    /// <summary>
    /// Tells whether an attempt is worth repeating, by the rules of <see cref="TaskApiFailures"/>, so that what is retried is what is classified as transient:
    /// a transient status, a network error or a timeout. Everything else, such as a <c>400</c> or an unexpected exception, goes to the caller at once.
    /// </summary>
    /// <param name="outcome">The response of the attempt, or the exception it threw.</param>
    /// <returns><see langword="true"/> to try again.</returns>
    private static bool IsTransient(Outcome<HttpResponseMessage> outcome) =>
        outcome.Exception is { } exception
            ? TaskApiFailures.TryGetTransientFailure(exception, out _)
            : outcome.Result is { } response && TaskApiFailures.IsTransientStatus(response.StatusCode);
}
