using LeiMa.Common;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LeiMa.Runner.Infrastructure.Persistence;

/// <summary>The EF Core implementation of <see cref="IJobRepository"/>; the <see cref="DbContext"/> tracks the changes until they are saved.</summary>
internal sealed partial class JobRepository : IJobRepository
{
    /// <summary>The model and change tracker of the current scope.</summary>
    private readonly RunnerDbContext _db;

    /// <summary>Where the repository writes its log entries.</summary>
    private readonly ILogger<JobRepository> _logger;

    /// <summary>Initializes a new instance of the <see cref="JobRepository"/> class.</summary>
    /// <param name="db">The database context of the current scope.</param>
    /// <param name="logger">Where the repository writes its log entries.</param>
    public JobRepository(RunnerDbContext db, ILogger<JobRepository> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <inheritdoc />
    public void Add(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _db.Jobs.Add(job);
    }

    /// <inheritdoc />
    public Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        _db.Jobs
            .Include(job => job.Tasks.OrderBy(task => task.Position))
            .FirstOrDefaultAsync(job => job.Id == id, cancellationToken);

    /// <inheritdoc />
    public void Remove(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _db.Jobs.Remove(job);
    }

    /// <inheritdoc />
    public async Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException exception)
        {
            LogConcurrencyConflict(exception);
            return Error.Conflict(
                IJobRepository.ConcurrencyConflictCode,
                "The job was changed by someone else after it was loaded. Nothing was saved; load it again and retry.");
        }
    }

    /// <summary>Logs that a save lost against another writer; the exception is turned into a result, so this is its only trace.</summary>
    /// <param name="exception">The concurrency exception raised by EF Core.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Saving changes lost against another writer; nothing was saved")]
    private partial void LogConcurrencyConflict(Exception exception);
}
