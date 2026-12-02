using LeiMa.Common;
using LeiMa.Runner.Application.ReadStore;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>Lists jobs with paging and filters. The request is checked first; a wrong value is refused with an error code and the valid values.</summary>
public sealed class ListJobs
{
    /// <summary>Where jobs are read from.</summary>
    private readonly IJobReadStore _jobs;

    /// <summary>The paging limits, from the configuration.</summary>
    private readonly JobListLimits _limits;

    /// <summary>Initializes a new instance of the <see cref="ListJobs"/> class.</summary>
    /// <param name="jobs">Where jobs are read from.</param>
    /// <param name="limits">The paging limits.</param>
    public ListJobs(IJobReadStore jobs, JobListLimits limits)
    {
        _jobs = jobs;
        _limits = limits;
    }

    /// <summary>Checks the request and reads the page.</summary>
    /// <param name="request">What the client sent.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The page and the total count, or the validation error of the first wrong value.</returns>
    public async Task<Result<PagedResult<JobSummary>>> ExecuteAsync(ListJobsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var query = JobListQueryParser.Parse(request, _limits);
        if (query.IsFailure)
        {
            return query.Error;
        }

        return await _jobs.ListAsync(query.Value, cancellationToken);
    }
}
