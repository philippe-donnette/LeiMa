using LeiMa.Common;
using LeiMa.Runner.Application.ReadStore;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>Gets one job with its tasks, including a soft-deleted job.</summary>
public sealed class GetJob
{
    /// <summary>The error code returned when no job has the id.</summary>
    public const string NotFoundCode = "job.not_found";

    /// <summary>Where jobs are read from.</summary>
    private readonly IJobReadStore _jobs;

    /// <summary>Initializes a new instance of the <see cref="GetJob"/> class.</summary>
    /// <param name="jobs">Where jobs are read from.</param>
    public GetJob(IJobReadStore jobs) => _jobs = jobs;

    /// <summary>Reads the job.</summary>
    /// <param name="id">The id of the job.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The job, or a not-found error.</returns>
    public async Task<Result<JobDetails>> ExecuteAsync(Guid id, CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAsync(id, cancellationToken);
        return job is null ? Error.NotFound(NotFoundCode, "No job has that id.") : job;
    }
}
