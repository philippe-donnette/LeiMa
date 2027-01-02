namespace LeiMa.Runner.Application.Queue;

/// <summary>
/// The queue of jobs waiting to run (ADR 0004): a job is in it while it is <c>Queued</c>. Implementations hide the data-access technology.
/// </summary>
public interface IJobQueue
{
    /// <summary>
    /// Takes the oldest queued job, sets it to <c>Running</c>, leases it to this instance and saves both in one atomic step, so that two callers, also in different
    /// Runner instances, never get the same job. Soft deleted jobs are not taken.
    /// </summary>
    /// <param name="leaseDuration">How long the lease on the job holds without being renewed (ADR 0007).</param>
    /// <param name="cancellationToken">Cancels the claim.</param>
    /// <returns>The id of the claimed job, or <c>null</c> if no job is waiting.</returns>
    Task<Guid?> ClaimNextAsync(TimeSpan leaseDuration, CancellationToken cancellationToken);
}
