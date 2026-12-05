using LeiMa.Common;
using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.ReadStore;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using LeiMa.Runner.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Runs the <see cref="DeleteJob"/> use case with the real repository against a real PostgreSQL database.</summary>
[Collection(PostgresCollection.Name)]
public class DeleteJobPersistenceTests(PostgreSqlFixture postgres)
{
    private static async Task<Job> SaveJobAsync(PostgresTestHost host, JobStatus status = JobStatus.Failed, params string[] taskTypes)
    {
        var job = TestJobs.WithTasks(taskTypes.Length == 0 ? ["a", "b"] : taskTypes);
        await using (var scope = host.NewScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IJobRepository>();
            repository.Add(job);
            Assert.True((await repository.SaveChangesAsync(CancellationToken.None)).IsSuccess);
        }

        await SetStatusAsync(host, job, status);
        return job;
    }

    private static Task SetStatusAsync(PostgresTestHost host, Job job, JobStatus status) =>
        host.ExecuteAsync($"""UPDATE jobs SET "Status" = '{status}' WHERE "Id" = '{job.Id}'""");

    private static async Task<Result> DeleteAsync(PostgresTestHost host, Guid id, bool hard = false)
    {
        await using var scope = host.NewScope();
        var useCase = new DeleteJob(
            scope.ServiceProvider.GetRequiredService<IJobRepository>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            NullLogger<DeleteJob>.Instance);
        return await useCase.ExecuteAsync(id, hard, CancellationToken.None);
    }

    private static async Task<Job?> LoadAsync(PostgresTestHost host, Guid id)
    {
        await using var scope = host.NewScope();
        return await scope.ServiceProvider.GetRequiredService<IJobRepository>().GetAsync(id, CancellationToken.None);
    }

    private static async Task<int> CountAsync<T>(PostgresTestHost host)
        where T : class
    {
        await using var scope = host.NewScope();
        return await scope.ServiceProvider.GetRequiredService<RunnerDbContext>().Set<T>().CountAsync();
    }

    [RequiresDockerFact]
    public async Task SoftDelete_FailedJob_SetsTheDeletionTimeAndMovesUpdatedAtButKeepsTheJobAndItsTasks()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = await SaveJobAsync(host);
        host.Clock.Advance(TimeSpan.FromHours(1));

        var result = await DeleteAsync(host, job.Id);

        Assert.True(result.IsSuccess);
        var stored = await LoadAsync(host, job.Id) ?? throw new InvalidOperationException("The job should still exist.");
        var deletedAt = RunnerPersistenceHost.StartTime.AddHours(1);
        Assert.Equal(deletedAt, stored.DeletedAt);
        Assert.Equal(deletedAt, stored.UpdatedAt);
        Assert.Equal(RunnerPersistenceHost.StartTime, stored.CreatedAt);
        Assert.Equal(JobStatus.Failed, stored.Status);
        Assert.Equal(["a", "b"], stored.Tasks.Select(t => t.TaskType));
    }

    [RequiresDockerFact]
    public async Task SoftDelete_Job_IsStillReadableByIdWithItsDeletionTime()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = await SaveJobAsync(host, JobStatus.Succeeded);
        await DeleteAsync(host, job.Id);

        await using var scope = host.NewScope();
        var details = await scope.ServiceProvider.GetRequiredService<IJobReadStore>().GetAsync(job.Id, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal(RunnerPersistenceHost.StartTime, details.DeletedAt);
    }

    [RequiresDockerFact]
    public async Task SoftDelete_JobDeletedTwice_KeepsTheFirstDeletionTimeAndDoesNotTouchTheRow()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = await SaveJobAsync(host, JobStatus.Cancelled);
        await DeleteAsync(host, job.Id);
        host.Clock.Advance(TimeSpan.FromHours(2));

        var result = await DeleteAsync(host, job.Id);

        Assert.True(result.IsSuccess);
        var stored = await LoadAsync(host, job.Id) ?? throw new InvalidOperationException("The job should still exist.");
        Assert.Equal(RunnerPersistenceHost.StartTime, stored.DeletedAt);
        Assert.Equal(RunnerPersistenceHost.StartTime, stored.UpdatedAt);
    }

    [RequiresDockerFact]
    public async Task SoftDelete_QueuedJob_IsRefusedAndStaysLive()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = await SaveJobAsync(host, JobStatus.Queued);

        var result = await DeleteAsync(host, job.Id);

        Assert.True(result.IsFailure);
        Assert.Equal(Job.NotDeletableCode, result.Error.Code);
        Assert.Null((await LoadAsync(host, job.Id))!.DeletedAt);
    }

    [RequiresDockerFact]
    public async Task SoftDelete_UnknownJob_ReturnsNotFound()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);

        var result = await DeleteAsync(host, Guid.NewGuid());

        Assert.Equal(GetJob.NotFoundCode, result.Error.Code);
    }

    [RequiresDockerFact]
    public async Task HardDelete_SoftDeletedJob_RemovesTheJobAndItsTasksAndLeavesOthersAlone()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var removed = await SaveJobAsync(host, JobStatus.Failed, "a", "b", "c");
        var kept = await SaveJobAsync(host, JobStatus.Failed, "d", "e");
        await DeleteAsync(host, removed.Id);

        var result = await DeleteAsync(host, removed.Id, hard: true);

        Assert.True(result.IsSuccess);
        Assert.Null(await LoadAsync(host, removed.Id));
        Assert.Equal(["d", "e"], (await LoadAsync(host, kept.Id))!.Tasks.Select(t => t.TaskType));
        Assert.Equal(1, await CountAsync<Job>(host));
        Assert.Equal(2, await CountAsync<JobTask>(host));
    }

    [RequiresDockerFact]
    public async Task HardDelete_LiveJob_IsRefusedAndNothingIsRemoved()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = await SaveJobAsync(host, JobStatus.Failed);

        var result = await DeleteAsync(host, job.Id, hard: true);

        Assert.True(result.IsFailure);
        Assert.Equal(DeleteJob.NotSoftDeletedCode, result.Error.Code);
        Assert.NotNull(await LoadAsync(host, job.Id));
        Assert.Equal(2, await CountAsync<JobTask>(host));
    }

    [RequiresDockerFact]
    public async Task SoftDelete_JobChangedAfterItWasLoaded_ReturnsTheConflictAndLeavesTheJobLive()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = await SaveJobAsync(host, JobStatus.Failed);

        // Another writer, such as a worker that claims the job, changes it between the use case's load and its save.
        var result = await DeleteWithAChangeAfterTheLoadAsync(host, job.Id, hard: false, () => SetStatusAsync(host, job, JobStatus.Queued));

        Assert.True(result.IsFailure);
        Assert.Equal(IJobRepository.ConcurrencyConflictCode, result.Error.Code);
        var stored = (await LoadAsync(host, job.Id))!;
        Assert.Null(stored.DeletedAt);
        Assert.Equal(JobStatus.Queued, stored.Status);
    }

    [RequiresDockerFact]
    public async Task HardDelete_JobChangedAfterItWasLoaded_ReturnsTheConflictAndKeepsTheJob()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var job = await SaveJobAsync(host, JobStatus.Failed);
        await DeleteAsync(host, job.Id);

        var result = await DeleteWithAChangeAfterTheLoadAsync(host, job.Id, hard: true, () => SetStatusAsync(host, job, JobStatus.Queued));

        Assert.True(result.IsFailure);
        Assert.Equal(IJobRepository.ConcurrencyConflictCode, result.Error.Code);
        Assert.NotNull(await LoadAsync(host, job.Id));
        Assert.Equal(2, await CountAsync<JobTask>(host));
    }

    /// <summary>Runs the use case on a repository that lets another writer change the database right after the job was loaded.</summary>
    private static async Task<Result> DeleteWithAChangeAfterTheLoadAsync(PostgresTestHost host, Guid id, bool hard, Func<Task> otherWriter)
    {
        await using var scope = host.NewScope();
        var repository = new ChangeAfterLoadRepository(scope.ServiceProvider.GetRequiredService<IJobRepository>(), otherWriter);
        var useCase = new DeleteJob(repository, scope.ServiceProvider.GetRequiredService<TimeProvider>(), NullLogger<DeleteJob>.Instance);
        return await useCase.ExecuteAsync(id, hard, CancellationToken.None);
    }

    /// <summary>Passes everything to the real repository and runs an action once, right after the first load.</summary>
    private sealed class ChangeAfterLoadRepository(IJobRepository inner, Func<Task> afterLoad) : IJobRepository
    {
        private bool _done;

        public void Add(Job job) => inner.Add(job);

        public async Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken)
        {
            var job = await inner.GetAsync(id, cancellationToken);
            if (!_done)
            {
                _done = true;
                await afterLoad();
            }

            return job;
        }

        public void Remove(Job job) => inner.Remove(job);

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken) => inner.SaveChangesAsync(cancellationToken);
    }
}
