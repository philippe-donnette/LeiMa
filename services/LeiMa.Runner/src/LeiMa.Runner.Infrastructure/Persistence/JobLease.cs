namespace LeiMa.Runner.Infrastructure.Persistence;

/// <summary>
/// The time-limited claim a worker has on a job (ADR 0007). It is kept apart from the job, so that renewing it does not change the job's
/// concurrency token. It is persistence only: no rule of the domain depends on it.
/// </summary>
internal sealed class JobLease
{
    /// <summary>Gets the id of the leased job; a job has at most one lease.</summary>
    public required Guid JobId { get; init; }

    /// <summary>Gets or sets the id of the worker instance that holds the lease.</summary>
    public required Guid Owner { get; set; }

    /// <summary>Gets or sets the time from which the lease no longer holds.</summary>
    public required DateTimeOffset ExpiresAt { get; set; }
}
