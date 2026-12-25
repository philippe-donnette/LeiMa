using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Queue;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Claims jobs through <see cref="IJobQueue"/> against a real PostgreSQL database.</summary>
[Collection(PostgresCollection.Name)]
public class JobQueueTests(PostgreSqlFixture postgres)
{
    private static async Task<List<Job>> SaveQueuedJobsAsync(PostgresTestHost host, int count)
    {
        var jobs = new List<Job>();
        for (var i = 0; i < count; i++)
        {
            var job = TestJobs.WithTasks("a");
            await using var scope = host.NewScope();
            var repository = scope.ServiceProvider.GetRequiredService<IJobRepository>();
            repository.Add(job);
            Assert.True((await repository.SaveChangesAsync(CancellationToken.None)).IsSuccess);
            jobs.Add(job);
            host.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        return jobs;
    }

    private static async Task<Guid?> ClaimAsync(PostgresTestHost host)
    {
        await using var scope = host.NewScope();
        return await scope.ServiceProvider.GetRequiredService<IJobQueue>().ClaimNextAsync(CancellationToken.None);
    }

    private static async Task<Job> LoadAsync(PostgresTestHost host, Guid id)
    {
        await using var scope = host.NewScope();
        var job = await scope.ServiceProvider.GetRequiredService<IJobRepository>().GetAsync(id, CancellationToken.None);
        return job ?? throw new InvalidOperationException("The job was not found.");
    }

    [RequiresDockerFact]
    public async Task ClaimNext_TakesTheOldestQueuedJobAndStartsIt()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var jobs = await SaveQueuedJobsAsync(host, 2);

        var claimed = await ClaimAsync(host);

        Assert.Equal(jobs[0].Id, claimed);
        var stored = await LoadAsync(host, jobs[0].Id);
        Assert.Equal(JobStatus.Running, stored.Status);
        Assert.Equal(host.Clock.GetUtcNow(), stored.StartedAt);
        Assert.Equal(host.Clock.GetUtcNow(), stored.UpdatedAt);
        Assert.Equal(JobStatus.Queued, (await LoadAsync(host, jobs[1].Id)).Status);
    }

    [RequiresDockerFact]
    public async Task ClaimNext_SkipsJobsThatAreNotQueuedOrAreDeleted()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var jobs = await SaveQueuedJobsAsync(host, 3);
        await host.ExecuteAsync($"""UPDATE jobs SET "Status" = 'Stopped' WHERE "Id" = '{jobs[0].Id}'""");
        await host.ExecuteAsync($"""UPDATE jobs SET "DeletedAt" = now() WHERE "Id" = '{jobs[1].Id}'""");

        Assert.Equal(jobs[2].Id, await ClaimAsync(host));
        Assert.Null(await ClaimAsync(host));
    }

    [RequiresDockerFact]
    public async Task ClaimNext_PassesOverAJobThatIsLocked()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var jobs = await SaveQueuedJobsAsync(host, 2);
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand($"""SELECT 1 FROM jobs WHERE "Id" = '{jobs[0].Id}' FOR UPDATE""", connection, transaction);
        await command.ExecuteNonQueryAsync();

        var claimed = await ClaimAsync(host);

        Assert.Equal(jobs[1].Id, claimed);
    }

    [RequiresDockerFact]
    public async Task ClaimNext_CalledAtTheSameTime_NeverGivesTheSameJobTwice()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var jobs = await SaveQueuedJobsAsync(host, 5);

        var claimed = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => ClaimAsync(host))));

        var ids = claimed.OfType<Guid>().ToList();
        Assert.Equal(jobs.Select(job => job.Id).Order(), ids.Order());
    }
}
