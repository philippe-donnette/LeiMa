using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Application.ReadStore;
using LeiMa.Runner.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Reads jobs through <see cref="IJobReadStore"/> against a real PostgreSQL database.</summary>
[Collection(PostgresCollection.Name)]
public class JobReadStoreTests(PostgreSqlFixture postgres)
{
    private static async Task SaveNewAsync(PostgresTestHost host, Job job)
    {
        await using var scope = host.NewScope();
        var repository = scope.ServiceProvider.GetRequiredService<IJobRepository>();
        repository.Add(job);
        var saved = await repository.SaveChangesAsync(CancellationToken.None);
        Assert.True(saved.IsSuccess, "The new job should have been saved.");
    }

    [RequiresDockerFact]
    public async Task Get_ExistingJob_ReturnsItsDataWithTheTasksInPositionOrder()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = TestJobs.WithTasks("a", "b", "c");
        await SaveNewAsync(host, job);

        await using var scope = host.NewScope();
        var details = await scope.ServiceProvider.GetRequiredService<IJobReadStore>().GetAsync(job.Id, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal(job.Id, details.Id);
        Assert.Equal("Nightly sync", details.Name);
        Assert.Equal("Copies customers", details.Description);
        Assert.Equal("Queued", details.Status);
        Assert.Equal(RunnerPersistenceHost.StartTime, details.CreatedAt);
        Assert.Equal(RunnerPersistenceHost.StartTime, details.UpdatedAt);
        Assert.Null(details.StartedAt);
        Assert.Null(details.FinishedAt);
        Assert.Null(details.DeletedAt);
        Assert.Equal([1, 2, 3], details.Tasks.Select(t => t.Position));
        Assert.Equal(["a", "b", "c"], details.Tasks.Select(t => t.TaskType));
        Assert.Equal(300, details.Tasks[0].TimeoutSeconds);
        Assert.Null(details.Tasks[1].TimeoutSeconds);
        Assert.Equal(3, details.Tasks[2].Parameters.GetProperty("step").GetInt32());
        Assert.All(details.Tasks, task =>
        {
            Assert.Equal("Pending", task.Status);
            Assert.Null(task.StartedAt);
            Assert.Null(task.FinishedAt);
        });
    }

    [RequiresDockerFact]
    public async Task Get_TasksStoredInAnotherOrder_ComeBackInPositionOrder()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = TestJobs.WithTasks("a", "b", "c");
        await SaveNewAsync(host, job);

        // Drop the unique (JobId, Position) index so that only the query's own ordering counts, then reverse the positions.
        await host.ExecuteAsync("""DROP INDEX "IX_job_tasks_JobId_Position" """);
        await host.ExecuteAsync("""UPDATE job_tasks SET "Position" = 4 - "Position" """);

        await using var scope = host.NewScope();
        var details = await scope.ServiceProvider.GetRequiredService<IJobReadStore>().GetAsync(job.Id, CancellationToken.None);

        Assert.Equal([1, 2, 3], details!.Tasks.Select(t => t.Position));
        Assert.Equal(["c", "b", "a"], details.Tasks.Select(t => t.TaskType));
    }

    [RequiresDockerFact]
    public async Task Get_SoftDeletedJob_IsReturnedWithItsDeletionTime()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = TestJobs.WithTasks("a");
        await SaveNewAsync(host, job);
        await host.ExecuteAsync("""UPDATE jobs SET "DeletedAt" = '2026-11-21T09:30:00Z'""");

        await using var scope = host.NewScope();
        var details = await scope.ServiceProvider.GetRequiredService<IJobReadStore>().GetAsync(job.Id, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 9, 30, 0, TimeSpan.Zero), details.DeletedAt);
        Assert.Single(details.Tasks);
    }

    [RequiresDockerFact]
    public async Task Get_ParametersWithPlaceholders_AreUnchanged()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        const string json = """{"customerId":"{{tasks.1.output.items[0].id}}","nested":{"list":[1,2.5,{"x":null}]},"flag":true}""";
        var job = Job.Create("Sync", null, [new TaskDefinition("a", TestJobs.Json("""{"seed":1}""")), new TaskDefinition("b", TestJobs.Json(json))]).Value;
        await SaveNewAsync(host, job);

        await using var scope = host.NewScope();
        var details = await scope.ServiceProvider.GetRequiredService<IJobReadStore>().GetAsync(job.Id, CancellationToken.None);

        Assert.True(JsonElement.DeepEquals(TestJobs.Json(json), details!.Tasks[1].Parameters), "The JSON should be unchanged apart from formatting.");
    }

    [RequiresDockerFact]
    public async Task Get_UnknownId_ReturnsNull()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);

        await using var scope = host.NewScope();

        Assert.Null(await scope.ServiceProvider.GetRequiredService<IJobReadStore>().GetAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [RequiresDockerFact]
    public async Task Get_ReadsWithoutTrackingAnything()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = TestJobs.WithTasks("a", "b");
        await SaveNewAsync(host, job);

        await using var scope = host.NewScope();
        await scope.ServiceProvider.GetRequiredService<IJobReadStore>().GetAsync(job.Id, CancellationToken.None);

        var db = scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.RunnerDbContext>();
        Assert.Empty(db.ChangeTracker.Entries());
    }
}
