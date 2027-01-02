using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests the <c>job_leases</c> table against a real PostgreSQL database.</summary>
[Collection(PostgresCollection.Name)]
public class JobLeasePersistenceTests(PostgreSqlFixture postgres)
{
    [RequiresDockerFact]
    public async Task DeletingAJob_DeletesItsLease()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await using var scope = host.NewScope();
        var jobs = scope.ServiceProvider.GetRequiredService<IJobRepository>();
        var db = scope.ServiceProvider.GetRequiredService<RunnerDbContext>();
        var job = TestJobs.WithTasks("a");
        jobs.Add(job);
        Assert.True((await jobs.SaveChangesAsync(CancellationToken.None)).IsSuccess);
        await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO job_leases ("JobId", "Owner", "ExpiresAt") VALUES ({job.Id}, {Guid.NewGuid()}, {host.Clock.GetUtcNow()})""");

        jobs.Remove(job);
        Assert.True((await jobs.SaveChangesAsync(CancellationToken.None)).IsSuccess);

        Assert.Equal(0, await db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM job_leases""").SingleAsync());
    }
}
