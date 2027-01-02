using System.Collections.Concurrent;
using System.Threading.Channels;
using LeiMa.Common;
using LeiMa.Runner.Application.JobExecution;
using LeiMa.Runner.Application.Queue;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;
using LeiMa.Runner.Infrastructure;
using LeiMa.Runner.Infrastructure.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>
/// Tests the registered background service with a queue and a repository in memory, so no Docker is needed. A job "runs" for as long as the
/// repository takes to load it: the test decides when that ends, and the job runner then finds no job, which ends it.
/// </summary>
public class JobQueueServiceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FakeQueue _queue = new();
    private readonly HeldJobs _jobs = new();
    private readonly FakeLogCollector _logs = new();

    private async Task<(ServiceProvider Services, IHostedService Service)> StartAsync(int maxConcurrentJobs = 2, bool runJobs = true)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(new FakeLoggerProvider(_logs)));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new JobQueueOptions(runJobs, maxConcurrentJobs, TimeSpan.FromMilliseconds(10), TimeSpan.FromMinutes(1)));
        services.AddSingleton<IJobQueue>(_queue);
        services.AddScoped(provider =>
        {
            // The executor is never reached, since no job is ever found.
            var clock = provider.GetRequiredService<TimeProvider>();
            var executor = new TaskExecutor(_jobs, null!, null!, clock, TaskExecutionOptions.Default, provider.GetRequiredService<ILogger<TaskExecutor>>());
            return new JobRunner(_jobs, executor, clock, provider.GetRequiredService<ILogger<JobRunner>>());
        });
        services.AddJobQueueService();

        var provider = services.BuildServiceProvider();
        var service = provider.GetServices<IHostedService>().Single();
        await service.StartAsync(CancellationToken.None);
        return (provider, service);
    }

    private Guid Enqueue()
    {
        var id = Guid.NewGuid();
        _queue.Ids.Enqueue(id);
        return id;
    }

    private async Task<Guid> NextStartedAsync() => await _jobs.Started.Reader.ReadAsync().AsTask().WaitAsync(Patience);

    [Fact]
    public async Task Service_NeverRunsMoreJobsThanTheLimit_AndTakesTheNextWhenOneEnds()
    {
        var ids = new[] { Enqueue(), Enqueue(), Enqueue() };
        var (services, service) = await StartAsync(maxConcurrentJobs: 2);
        await using var _ = services;

        var first = new[] { await NextStartedAsync(), await NextStartedAsync() };
        await Task.Delay(100);
        Assert.Equal(ids.Take(2).Order(), first.Order());
        Assert.Single(_queue.Ids);

        _jobs.Release(ids[0]);

        Assert.Equal(ids[2], await NextStartedAsync());
        await service.StopAsync(CancellationToken.None).WaitAsync(Patience);
    }

    [Fact]
    public async Task Service_JobAddedToAnEmptyQueue_IsPickedUp()
    {
        var (services, service) = await StartAsync();
        await using var _ = services;
        await Task.Delay(50);

        var id = Enqueue();

        Assert.Equal(id, await NextStartedAsync());
        await service.StopAsync(CancellationToken.None).WaitAsync(Patience);
    }

    [Fact]
    public async Task Service_JobAndClaimThatThrow_AreLoggedByTypeAndDoNotStopIt()
    {
        _queue.FailuresLeft = 1;
        var failing = Enqueue();
        var next = Enqueue();
        _jobs.Throwing.Add(failing);
        var (services, service) = await StartAsync(maxConcurrentJobs: 1);
        await using var _ = services;

        Assert.Equal(failing, await NextStartedAsync());
        Assert.Equal(next, await NextStartedAsync());
        await service.StopAsync(CancellationToken.None).WaitAsync(Patience);

        var messages = _logs.GetSnapshot().Select(entry => entry.Message).ToList();
        Assert.Contains("Claiming a job failed with InvalidOperationException", messages);
        Assert.Contains($"Job {failing} stopped with InvalidOperationException and stays Running", messages);
        Assert.DoesNotContain(messages, message => message.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Service_Stopped_CancelsTheRunningJobsAndClaimsNothingMore()
    {
        var id = Enqueue();
        var (services, service) = await StartAsync(maxConcurrentJobs: 1);
        await using var _ = services;
        await NextStartedAsync();
        Enqueue();

        await service.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.Single(_queue.Ids);
        Assert.Contains(_logs.GetSnapshot(), entry => entry.Message == $"Job {id} was interrupted by the shutdown and stays Running");
    }

    [Fact]
    public async Task Service_RunningJobsTurnedOff_ClaimsNothing()
    {
        Enqueue();
        var (services, service) = await StartAsync(runJobs: false);
        await using var _ = services;
        await Task.Delay(50);

        await service.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.Single(_queue.Ids);
    }

    /// <summary>A queue in memory that can fail a number of claims first.</summary>
    private sealed class FakeQueue : IJobQueue
    {
        public ConcurrentQueue<Guid> Ids { get; } = new();

        public int FailuresLeft { get; set; }

        public Task<Guid?> ClaimNextAsync(TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new InvalidOperationException("secret connection detail");
            }

            return Task.FromResult(Ids.TryDequeue(out var id) ? id : (Guid?)null);
        }
    }

    /// <summary>A repository that finds no job, but only answers when the test releases the id, the run is cancelled, or at once by throwing.</summary>
    private sealed class HeldJobs : IJobRepository
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _held = new();

        public Channel<Guid> Started { get; } = Channel.CreateUnbounded<Guid>();

        public HashSet<Guid> Throwing { get; } = [];

        public void Release(Guid id) => _held[id].SetResult();

        public async Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken)
        {
            var held = _held.GetOrAdd(id, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            await Started.Writer.WriteAsync(id, cancellationToken);
            if (Throwing.Contains(id))
            {
                throw new InvalidOperationException("secret job detail");
            }

            await held.Task.WaitAsync(cancellationToken);
            return null;
        }

        public void Add(Job job) => throw new NotSupportedException();

        public void Remove(Job job) => throw new NotSupportedException();

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
