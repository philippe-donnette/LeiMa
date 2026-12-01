using LeiMa.Runner.Application.Jobs;

namespace LeiMa.Runner.Application.ReadStore;

/// <summary>
/// Reads jobs for clients as read models. It is separate from <c>IJobRepository</c>, which loads and saves the aggregate:
/// reading needs no change tracking and no domain objects, and no ORM type crosses this boundary (ADR 0003).
/// </summary>
public interface IJobReadStore
{
    /// <summary>Gets one job with its tasks in position order. Soft-deleted jobs are returned too, with <c>DeletedAt</c> set.</summary>
    /// <param name="id">The id of the job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The job, or <see langword="null"/> if no job has that id.</returns>
    Task<JobDetails?> GetAsync(Guid id, CancellationToken cancellationToken);
}
