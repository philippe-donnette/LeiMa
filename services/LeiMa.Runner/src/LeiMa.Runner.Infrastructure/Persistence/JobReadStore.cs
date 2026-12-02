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
    /// <summary>The model of the current scope.</summary>
    private readonly RunnerDbContext _db;

    /// <summary>Initializes a new instance of the <see cref="JobReadStore"/> class.</summary>
    /// <param name="db">The database context of the current scope.</param>
    public JobReadStore(RunnerDbContext db) => _db = db;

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
