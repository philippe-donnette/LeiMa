using System.Text.Json;
using LeiMa.Common.Testing;
using LeiMa.Runner.Application.Jobs;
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

    private static JobListQuery Query(int page = 1, int pageSize = 20, bool includeDeleted = false) => new(
        page,
        pageSize,
        includeDeleted,
        null,
        null,
        [],
        null,
        null,
        default,
        default,
        default,
        default,
        default);

    /// <summary>Saves jobs one minute apart on the fake clock, so each has its own creation time.</summary>
    private static async Task<List<Job>> SaveJobsAsync(PostgresTestHost host, int count)
    {
        var jobs = new List<Job>();
        for (var i = 0; i < count; i++)
        {
            var job = TestJobs.WithTasks(Enumerable.Range(0, i + 1).Select(n => $"task{n}").ToArray());
            await SaveNewAsync(host, job);
            jobs.Add(job);
            host.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        return jobs;
    }

    private static async Task<PagedResult<JobSummary>> ListAsync(PostgresTestHost host, JobListQuery query)
    {
        await using var scope = host.NewScope();
        return await scope.ServiceProvider.GetRequiredService<IJobReadStore>().ListAsync(query, CancellationToken.None);
    }

    [RequiresDockerFact]
    public async Task List_Jobs_AreReturnedNewestFirstWithTheirDataAndTaskCount()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var jobs = await SaveJobsAsync(host, 3);

        var page = await ListAsync(host, Query());

        Assert.Equal(jobs.AsEnumerable().Reverse().Select(j => j.Id), page.Items.Select(j => j.Id));
        Assert.Equal([3, 2, 1], page.Items.Select(j => j.TaskCount));
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(1, page.Page);
        Assert.Equal(20, page.PageSize);
        var newest = page.Items[0];
        Assert.Equal("Nightly sync", newest.Name);
        Assert.Equal("Copies customers", newest.Description);
        Assert.Equal("Queued", newest.Status);
        Assert.Equal(RunnerPersistenceHost.StartTime.AddMinutes(2), newest.CreatedAt);
        Assert.Null(newest.StartedAt);
        Assert.Null(newest.FinishedAt);
        Assert.Null(newest.DeletedAt);
    }

    [RequiresDockerFact]
    public async Task List_SameCreationTime_AreOrderedByIdDescending()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var first = TestJobs.WithTasks("a");
        var second = TestJobs.WithTasks("a");
        var third = TestJobs.WithTasks("a");
        foreach (var job in new[] { first, second, third })
        {
            await SaveNewAsync(host, job);
        }

        var page = await ListAsync(host, Query());

        Assert.Equal(new[] { first.Id, second.Id, third.Id }.OrderByDescending(id => id), page.Items.Select(j => j.Id));
    }

    [RequiresDockerFact]
    public async Task List_Pages_AreSlicesOfTheSameOrder()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var newestFirst = (await SaveJobsAsync(host, 5)).AsEnumerable().Reverse().Select(j => j.Id).ToList();

        var first = await ListAsync(host, Query(1, 2));
        var second = await ListAsync(host, Query(2, 2));
        var third = await ListAsync(host, Query(3, 2));

        Assert.Equal(newestFirst.Take(2), first.Items.Select(j => j.Id));
        Assert.Equal(newestFirst.Skip(2).Take(2), second.Items.Select(j => j.Id));
        Assert.Equal(newestFirst.Skip(4), third.Items.Select(j => j.Id));
        Assert.All(new[] { first, second, third }, page => Assert.Equal(5, page.TotalCount));
        Assert.Equal(3, third.Page);
        Assert.Equal(2, third.PageSize);
    }

    [RequiresDockerFact]
    public async Task List_NoJobs_ReturnsAnEmptyPage()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);

        var page = await ListAsync(host, Query());

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_PagePastTheEnd_IsEmptyButKeepsTheTotal()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsAsync(host, 3);

        var page = await ListAsync(host, Query(5, 2));

        Assert.Empty(page.Items);
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(5, page.Page);
    }

    [RequiresDockerFact]
    public async Task List_LargestPageNumber_IsEmptyWithoutOverflowing()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsAsync(host, 2);

        var page = await ListAsync(host, Query(int.MaxValue, 1000));

        Assert.Empty(page.Items);
        Assert.Equal(2, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_SoftDeletedJobs_AreHiddenUnlessIncluded()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var jobs = await SaveJobsAsync(host, 3);
        await host.ExecuteAsync($"""UPDATE jobs SET "DeletedAt" = '2026-11-21T09:30:00Z' WHERE "Id" = '{jobs[1].Id}'""");

        var live = await ListAsync(host, Query());
        var all = await ListAsync(host, Query(includeDeleted: true));

        Assert.Equal([jobs[2].Id, jobs[0].Id], live.Items.Select(j => j.Id));
        Assert.Equal(2, live.TotalCount);
        Assert.Equal([jobs[2].Id, jobs[1].Id, jobs[0].Id], all.Items.Select(j => j.Id));
        Assert.Equal(3, all.TotalCount);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 9, 30, 0, TimeSpan.Zero), all.Items[1].DeletedAt);
    }

    private static Job NamedJob(string name, string? description = null) =>
        Job.Create(name, description, [new TaskDefinition("a", TestJobs.Json("{}"))]).Value;

    private static async Task SaveAllAsync(PostgresTestHost host, params Job[] jobs)
    {
        foreach (var job in jobs)
        {
            await SaveNewAsync(host, job);
            host.Clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    private static IEnumerable<string> Names(PagedResult<JobSummary> page) => page.Items.Select(j => j.Name).Order();

    [RequiresDockerFact]
    public async Task List_NameFilter_FindsTextInsideTheNameIgnoringCase()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveAllAsync(host, NamedJob("Nightly sync"), NamedJob("Weekly report"), NamedJob("NIGHTLY cleanup"), NamedJob("Re-nightlyzed"));

        var page = await ListAsync(host, Query() with { Name = "nightly" });

        Assert.Equal(["NIGHTLY cleanup", "Nightly sync", "Re-nightlyzed"], Names(page));
        Assert.Equal(3, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_DescriptionFilter_FindsTextInsideTheDescriptionAndSkipsJobsWithoutOne()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveAllAsync(host, NamedJob("a", "Copies CUSTOMERS to billing"), NamedJob("b", "Sends invoices"), NamedJob("c"));

        var page = await ListAsync(host, Query() with { Description = "customers" });

        Assert.Equal(["a"], Names(page));
        Assert.Equal(1, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_NameAndDescriptionFilters_MustBothMatch()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveAllAsync(
            host,
            NamedJob("Sync A", "billing"),
            NamedJob("Sync B", "shipping"),
            NamedJob("Report", "billing"));

        var page = await ListAsync(host, Query() with { Name = "sync", Description = "billing" });

        Assert.Equal(["Sync A"], Names(page));
    }

    [RequiresDockerFact]
    public async Task List_TextFilter_TreatsWildcardCharactersAsOrdinaryText()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveAllAsync(host, NamedJob("100% done"), NamedJob("100 items"), NamedJob("a_b"), NamedJob("axb"), NamedJob(@"back\slash"), NamedJob("backslash"));

        Assert.Equal(["100% done"], Names(await ListAsync(host, Query() with { Name = "%" })));
        Assert.Equal(["a_b"], Names(await ListAsync(host, Query() with { Name = "_" })));
        Assert.Equal([@"back\slash"], Names(await ListAsync(host, Query() with { Name = @"\" })));
        Assert.Equal(["a_b"], Names(await ListAsync(host, Query() with { Name = "a_b" })));
    }

    [RequiresDockerFact]
    public async Task List_TextFilter_CountsAndPagesOnlyTheMatches()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveAllAsync(host, NamedJob("sync 1"), NamedJob("other"), NamedJob("sync 2"), NamedJob("sync 3"));

        var page = await ListAsync(host, Query(2, 2) with { Name = "sync" });

        Assert.Equal(["sync 1"], page.Items.Select(j => j.Name));
        Assert.Equal(3, page.TotalCount);
    }

    private static Job JobWithTypes(string name, params string[] taskTypes) =>
        Job.Create(name, null, taskTypes.Select(type => new TaskDefinition(type, TestJobs.Json("{}"))).ToList()).Value;

    private static Task SetJobStatusAsync(PostgresTestHost host, Job job, string status) =>
        host.ExecuteAsync($"""UPDATE jobs SET "Status" = '{status}' WHERE "Id" = '{job.Id}'""");

    private static Task SetTaskStatusAsync(PostgresTestHost host, Job job, int position, string status) =>
        host.ExecuteAsync($"""UPDATE job_tasks SET "Status" = '{status}' WHERE "JobId" = '{job.Id}' AND "Position" = {position}""");

    [RequiresDockerFact]
    public async Task List_StatusFilter_KeepsJobsWithOneOfTheGivenStatuses()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var queued = NamedJob("queued");
        var running = NamedJob("running");
        var failed = NamedJob("failed");
        await SaveAllAsync(host, queued, running, failed);
        await SetJobStatusAsync(host, running, "Running");
        await SetJobStatusAsync(host, failed, "Failed");

        var one = await ListAsync(host, Query() with { Statuses = [JobStatus.Running] });
        var two = await ListAsync(host, Query() with { Statuses = [JobStatus.Queued, JobStatus.Failed] });
        var any = await ListAsync(host, Query());

        Assert.Equal(["running"], Names(one));
        Assert.Equal(["failed", "queued"], Names(two));
        Assert.Equal(2, two.TotalCount);
        Assert.Equal(3, any.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_TaskTypeFilter_KeepsJobsWithATaskOfExactlyThatType()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveAllAsync(
            host,
            JobWithTypes("one", "provider.list", "provider.sync"),
            JobWithTypes("two", "provider.list"),
            JobWithTypes("three", "provider.other"));

        var page = await ListAsync(host, Query() with { TaskType = "provider.sync" });
        var both = await ListAsync(host, Query() with { TaskType = "provider.list" });
        var partial = await ListAsync(host, Query() with { TaskType = "provider" });

        Assert.Equal(["one"], Names(page));
        Assert.Equal(["one", "two"], Names(both));
        Assert.Empty(partial.Items);
    }

    [RequiresDockerFact]
    public async Task List_TaskStatusFilter_KeepsJobsWithATaskInThatStatus()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var first = JobWithTypes("one", "a", "b");
        var second = JobWithTypes("two", "a", "b");
        await SaveAllAsync(host, first, second);
        await SetTaskStatusAsync(host, first, 2, "Failed");

        var page = await ListAsync(host, Query() with { TaskStatus = JobTaskStatus.Failed });

        Assert.Equal(["one"], Names(page));
    }

    [RequiresDockerFact]
    public async Task List_TaskTypeAndTaskStatus_MustBeOnTheSameTask()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var failedSync = JobWithTypes("failed sync", "x", "y");
        var syncFailedElsewhere = JobWithTypes("other failed", "x", "y");
        await SaveAllAsync(host, failedSync, syncFailedElsewhere);
        await SetTaskStatusAsync(host, failedSync, 1, "Failed");
        await SetTaskStatusAsync(host, syncFailedElsewhere, 2, "Failed");

        var page = await ListAsync(host, Query() with { TaskType = "x", TaskStatus = JobTaskStatus.Failed });

        Assert.Equal(["failed sync"], Names(page));
    }

    [RequiresDockerFact]
    public async Task List_JobWithSeveralMatchingTasks_IsListedAndCountedOnce()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveAllAsync(host, JobWithTypes("many", "x", "x", "y"));

        var page = await ListAsync(host, Query() with { TaskType = "x", TaskStatus = JobTaskStatus.Pending });

        Assert.Single(page.Items);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(3, page.Items[0].TaskCount);
    }

    [RequiresDockerFact]
    public async Task List_FiltersOfDifferentKinds_AreCombinedWithAnd()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        var match = JobWithTypes("Sync match", "x");
        var wrongName = JobWithTypes("Report", "x");
        var wrongStatus = JobWithTypes("Sync running", "x");
        await SaveAllAsync(host, match, wrongName, wrongStatus);
        await SetJobStatusAsync(host, wrongStatus, "Running");

        var page = await ListAsync(host, Query() with { Name = "sync", Statuses = [JobStatus.Queued], TaskType = "x" });

        Assert.Equal(["Sync match"], Names(page));
        Assert.Equal(1, page.TotalCount);
    }

    /// <summary>Saves jobs named j0, j1, ... created one minute apart, starting at the start time of the test host.</summary>
    private static async Task SaveTimedJobsAsync(PostgresTestHost host, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await SaveAllAsync(host, NamedJob($"j{i}"));
        }
    }

    private static DateRange Minutes(int? from, int? to) => new(
        from is null ? null : RunnerPersistenceHost.StartTime.AddMinutes(from.Value),
        to is null ? null : RunnerPersistenceHost.StartTime.AddMinutes(to.Value));

    [RequiresDockerFact]
    public async Task List_CreatedRange_IncludesTheStartAndExcludesTheEnd()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 5);

        var page = await ListAsync(host, Query() with { Created = Minutes(1, 3) });

        Assert.Equal(["j1", "j2"], Names(page));
        Assert.Equal(2, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_CreatedRangeWithOneEnd_IsOpenOnTheOtherSide()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 5);

        var after = await ListAsync(host, Query() with { Created = Minutes(3, null) });
        var before = await ListAsync(host, Query() with { Created = Minutes(null, 2) });

        Assert.Equal(["j3", "j4"], Names(after));
        Assert.Equal(["j0", "j1"], Names(before));
    }

    [RequiresDockerFact]
    public async Task List_CreatedRangeWithNoJobs_ReturnsAnEmptyPage()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 3);

        var page = await ListAsync(host, Query() with { Created = Minutes(10, 20) });

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_UpdatedRange_FiltersOnTheTimeOfTheLastUpdate()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 3);
        await host.ExecuteAsync("""UPDATE jobs SET "UpdatedAt" = '2026-12-01T10:00:00Z' WHERE "Name" = 'j0'""");
        await host.ExecuteAsync("""UPDATE jobs SET "UpdatedAt" = '2026-12-02T10:00:00Z' WHERE "Name" = 'j1'""");
        await host.ExecuteAsync("""UPDATE jobs SET "UpdatedAt" = '2026-12-03T10:00:00Z' WHERE "Name" = 'j2'""");
        var day2 = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var day3 = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

        var inside = await ListAsync(host, Query() with { Updated = new DateRange(day2, day3) });
        var from = await ListAsync(host, Query() with { Updated = new DateRange(day2, null) });
        var to = await ListAsync(host, Query() with { Updated = new DateRange(null, day3) });

        Assert.Equal(["j1"], Names(inside));
        Assert.Equal(["j1", "j2"], Names(from));
        Assert.Equal(["j0", "j1"], Names(to));
    }

    [RequiresDockerFact]
    public async Task List_CreatedAndUpdatedRanges_MustBothMatch()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 4);
        await host.ExecuteAsync("""UPDATE jobs SET "UpdatedAt" = '2026-12-05T00:00:00Z' WHERE "Name" IN ('j1', 'j3')""");

        var page = await ListAsync(
            host,
            Query() with { Created = Minutes(1, 3), Updated = new DateRange(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), null) });

        Assert.Equal(["j1"], Names(page));
    }

    private static DateTimeOffset Day(int day) => new(2026, 12, day, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Saves jobs j0, j1, j2 and j3 and sets the given column to day 1, 2 and 3 of December for j1, j2 and j3; j0 keeps null.</summary>
    private static async Task SaveJobsWithTimesAsync(PostgresTestHost host, string column)
    {
        await SaveTimedJobsAsync(host, 4);
        for (var day = 1; day <= 3; day++)
        {
            await host.ExecuteAsync($"""UPDATE jobs SET "{column}" = '2026-12-0{day}T10:00:00Z' WHERE "Name" = 'j{day}'""");
        }
    }

    [RequiresDockerFact]
    public async Task List_StartedRange_IncludesTheStartExcludesTheEndAndSkipsJobsThatNeverStarted()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsWithTimesAsync(host, "StartedAt");

        var inside = await ListAsync(host, Query() with { Started = new DateRange(Day(2), Day(3)) });
        var from = await ListAsync(host, Query() with { Started = new DateRange(Day(2), null) });
        var to = await ListAsync(host, Query() with { Started = new DateRange(null, Day(3)) });

        Assert.Equal(["j2"], Names(inside));
        Assert.Equal(["j2", "j3"], Names(from));
        Assert.Equal(["j1", "j2"], Names(to));
        Assert.Equal(2, to.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_FinishedRange_IncludesTheStartExcludesTheEndAndSkipsJobsThatNeverFinished()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsWithTimesAsync(host, "FinishedAt");

        var inside = await ListAsync(host, Query() with { Finished = new DateRange(Day(1), Day(3)) });
        var from = await ListAsync(host, Query() with { Finished = new DateRange(Day(3), null) });
        var to = await ListAsync(host, Query() with { Finished = new DateRange(null, Day(2)) });

        Assert.Equal(["j1", "j2"], Names(inside));
        Assert.Equal(["j3"], Names(from));
        Assert.Equal(["j1"], Names(to));
    }

    [RequiresDockerFact]
    public async Task List_AnyStartedOrFinishedBound_NeverMatchesAJobWithoutThatTime()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 2);

        var started = await ListAsync(host, Query() with { Started = new DateRange(null, Day(31)) });
        var finished = await ListAsync(host, Query() with { Finished = new DateRange(Day(1), null) });

        Assert.Empty(started.Items);
        Assert.Empty(finished.Items);
        Assert.Equal(0, started.TotalCount);
        Assert.Equal(0, finished.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_StartedAndFinishedRanges_MustBothMatch()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 3);
        await host.ExecuteAsync("""UPDATE jobs SET "StartedAt" = '2026-12-01T10:00:00Z', "FinishedAt" = '2026-12-01T11:00:00Z' WHERE "Name" = 'j0'""");
        await host.ExecuteAsync("""UPDATE jobs SET "StartedAt" = '2026-12-01T10:00:00Z' WHERE "Name" = 'j1'""");
        await host.ExecuteAsync("""UPDATE jobs SET "StartedAt" = '2026-12-02T10:00:00Z', "FinishedAt" = '2026-12-02T11:00:00Z' WHERE "Name" = 'j2'""");

        var page = await ListAsync(
            host,
            Query() with { Started = new DateRange(Day(1), Day(2)), Finished = new DateRange(Day(1), null) });

        Assert.Equal(["j0"], Names(page));
    }

    [RequiresDockerFact]
    public async Task List_DeletedRange_KeepsOnlyDeletedJobsInTheRange()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsWithTimesAsync(host, "DeletedAt");

        var inside = await ListAsync(host, Query(includeDeleted: true) with { Deleted = new DateRange(Day(2), Day(3)) });
        var from = await ListAsync(host, Query(includeDeleted: true) with { Deleted = new DateRange(Day(2), null) });
        var to = await ListAsync(host, Query(includeDeleted: true) with { Deleted = new DateRange(null, Day(3)) });

        Assert.Equal(["j2"], Names(inside));
        Assert.Equal(["j2", "j3"], Names(from));
        Assert.Equal(["j1", "j2"], Names(to));
        Assert.Equal(2, to.TotalCount);
        Assert.All(to.Items, job => Assert.NotNull(job.DeletedAt));
    }

    [RequiresDockerFact]
    public async Task List_DeletedRange_NeverMatchesALiveJob()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveTimedJobsAsync(host, 3);

        var page = await ListAsync(host, Query(includeDeleted: true) with { Deleted = new DateRange(null, Day(31)) });

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_DeletedRangeWithoutIncludeDeleted_FindsNothing()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsWithTimesAsync(host, "DeletedAt");

        var page = await ListAsync(host, Query() with { Deleted = new DateRange(Day(1), null) });

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [RequiresDockerFact]
    public async Task List_DeletedRangeAndOtherFilters_MustAllMatch()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsWithTimesAsync(host, "DeletedAt");

        var page = await ListAsync(
            host,
            Query(includeDeleted: true) with { Deleted = new DateRange(Day(1), null), Created = Minutes(2, null), Name = "j" });

        Assert.Equal(["j2", "j3"], Names(page));
    }

    [RequiresDockerFact]
    public async Task List_ReadsWithoutTrackingAnything()
    {
        await using var host = await RunnerPersistenceHost.CreateAsync(postgres);
        await SaveJobsAsync(host, 2);

        await using var scope = host.NewScope();
        await scope.ServiceProvider.GetRequiredService<IJobReadStore>().ListAsync(Query(), CancellationToken.None);

        Assert.Empty(scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.RunnerDbContext>().ChangeTracker.Entries());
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
