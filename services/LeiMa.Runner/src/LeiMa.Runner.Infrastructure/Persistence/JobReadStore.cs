using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.ReadStore;
using Microsoft.EntityFrameworkCore;

namespace LeiMa.Runner.Infrastructure.Persistence;

/// <summary>
/// The EF Core implementation of <see cref="IJobReadStore"/>. It reads without change tracking and selects only the columns of the
/// read models, so no entity and no ORM type leaves the Infrastructure layer (ADR 0003).
/// </summary>
internal sealed class JobReadStore : IJobReadStore
{
    /// <summary>The escape character of the <c>ILIKE</c> patterns, so that <c>%</c>, <c>_</c> and the escape itself match literally.</summary>
    private const string LikeEscape = "\\";

    /// <summary>The model of the current scope.</summary>
    private readonly RunnerDbContext _db;

    /// <summary>Initializes a new instance of the <see cref="JobReadStore"/> class.</summary>
    /// <param name="db">The database context of the current scope.</param>
    public JobReadStore(RunnerDbContext db) => _db = db;

    /// <summary>Builds an <c>ILIKE</c> pattern that matches text containing the given text, with every wildcard in it escaped.</summary>
    /// <param name="text">The text to find; <c>%</c> and <c>_</c> in it are ordinary characters.</param>
    /// <returns>The pattern.</returns>
    private static string ContainsPattern(string text) =>
        "%" + text.Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
            .Replace("%", LikeEscape + "%", StringComparison.Ordinal)
            .Replace("_", LikeEscape + "_", StringComparison.Ordinal) + "%";

    /// <inheritdoc />
    public async Task<JobDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        // The enum, the timeout and the JSON need conversions that run in memory, so the query returns plain values first.
        var row = await _db.Jobs
            .AsNoTracking()
            .Where(job => job.Id == id)
            .Select(job => new
            {
                job.Id,
                job.Name,
                job.Description,
                job.Status,
                job.CreatedAt,
                job.UpdatedAt,
                job.StartedAt,
                job.FinishedAt,
                job.DeletedAt,
                Tasks = job.Tasks
                    .OrderBy(task => task.Position)
                    .Select(task => new
                    {
                        task.Position,
                        task.TaskType,
                        task.Parameters,
                        task.Timeout,
                        task.Status,
                        task.StartedAt,
                        task.FinishedAt,
                    })
                    .ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new JobDetails(
                row.Id,
                row.Name,
                row.Description,
                row.Status.ToString(),
                row.CreatedAt,
                row.UpdatedAt,
                row.StartedAt,
                row.FinishedAt,
                row.DeletedAt,
                row.Tasks.Select(task => new TaskDetails(
                    task.Position,
                    task.TaskType,
                    task.Parameters,
                    task.Timeout?.TotalSeconds,
                    task.Status.ToString(),
                    task.StartedAt,
                    task.FinishedAt)).ToList());
    }

    /// <inheritdoc />
    public async Task<PagedResult<JobSummary>> ListAsync(JobListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var jobs = _db.Jobs.AsNoTracking();
        if (!query.IncludeDeleted)
        {
            jobs = jobs.Where(job => job.DeletedAt == null);
        }

        if (query.Name is not null)
        {
            var pattern = ContainsPattern(query.Name);
            jobs = jobs.Where(job => EF.Functions.ILike(job.Name, pattern, LikeEscape));
        }

        if (query.Description is not null)
        {
            var pattern = ContainsPattern(query.Description);
            jobs = jobs.Where(job => EF.Functions.ILike(job.Description!, pattern, LikeEscape));
        }

        if (query.Statuses.Count > 0)
        {
            var statuses = query.Statuses.ToList();
            jobs = jobs.Where(job => statuses.Contains(job.Status));
        }

        // Both task filters apply to the same task, so one task must have the type and the status. A job with several
        // matching tasks is still one row, because the tasks are only tested for existence, never joined.
        if (query.TaskType is not null || query.TaskStatus is not null)
        {
            var taskType = query.TaskType;
            var taskStatus = query.TaskStatus;
            jobs = jobs.Where(job => job.Tasks.Any(task =>
                (taskType == null || task.TaskType == taskType) && (taskStatus == null || task.Status == taskStatus)));
        }

        // A range keeps the times from its start (included) up to its end (excluded); an open end filters nothing.
        if (query.Created.From is { } createdFrom)
        {
            jobs = jobs.Where(job => job.CreatedAt >= createdFrom);
        }

        if (query.Created.To is { } createdTo)
        {
            jobs = jobs.Where(job => job.CreatedAt < createdTo);
        }

        if (query.Updated.From is { } updatedFrom)
        {
            jobs = jobs.Where(job => job.UpdatedAt >= updatedFrom);
        }

        if (query.Updated.To is { } updatedTo)
        {
            jobs = jobs.Where(job => job.UpdatedAt < updatedTo);
        }

        // StartedAt and FinishedAt are null until the job has started or finished; a comparison with null is never true,
        // so a job that has not reached that point never matches a range on it.
        if (query.Started.From is { } startedFrom)
        {
            jobs = jobs.Where(job => job.StartedAt >= startedFrom);
        }

        if (query.Started.To is { } startedTo)
        {
            jobs = jobs.Where(job => job.StartedAt < startedTo);
        }

        if (query.Finished.From is { } finishedFrom)
        {
            jobs = jobs.Where(job => job.FinishedAt >= finishedFrom);
        }

        if (query.Finished.To is { } finishedTo)
        {
            jobs = jobs.Where(job => job.FinishedAt < finishedTo);
        }

        // A live job has no DeletedAt, so a bound on it keeps deleted jobs only. The use case turns IncludeDeleted on when a
        // bound is given; without it the soft-deleted jobs were already removed above, so the result is empty.
        if (query.Deleted.From is { } deletedFrom)
        {
            jobs = jobs.Where(job => job.DeletedAt >= deletedFrom);
        }

        if (query.Deleted.To is { } deletedTo)
        {
            jobs = jobs.Where(job => job.DeletedAt < deletedTo);
        }

        var total = await jobs.LongCountAsync(cancellationToken);

        // The page number can be as large as an int, so the offset is worked out as a long; a page past the end is empty.
        var skip = ((long)query.Page - 1) * query.PageSize;
        if (skip >= total)
        {
            return new PagedResult<JobSummary>([], query.Page, query.PageSize, total);
        }

        var rows = await jobs
            .OrderByDescending(job => job.CreatedAt)
            .ThenByDescending(job => job.Id)
            .Skip((int)skip)
            .Take(query.PageSize)
            .Select(job => new
            {
                job.Id,
                job.Name,
                job.Description,
                job.Status,
                TaskCount = job.Tasks.Count,
                job.CreatedAt,
                job.UpdatedAt,
                job.StartedAt,
                job.FinishedAt,
                job.DeletedAt,
            })
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(row => new JobSummary(
                row.Id,
                row.Name,
                row.Description,
                row.Status.ToString(),
                row.TaskCount,
                row.CreatedAt,
                row.UpdatedAt,
                row.StartedAt,
                row.FinishedAt,
                row.DeletedAt))
            .ToList();
        return new PagedResult<JobSummary>(items, query.Page, query.PageSize, total);
    }
}
