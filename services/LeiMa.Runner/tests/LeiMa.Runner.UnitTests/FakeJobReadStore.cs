using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Application.ReadStore;

namespace LeiMa.Runner.UnitTests;

/// <summary>A read store that returns what a test gives it and remembers what it was asked.</summary>
internal sealed class FakeJobReadStore : IJobReadStore
{
    public JobDetails? Job { get; set; }

    public PagedResult<JobSummary> Page { get; set; } = new([], 1, 20, 0);

    public Guid? LastId { get; private set; }

    public JobListQuery? LastQuery { get; private set; }

    public CancellationToken LastToken { get; private set; }

    public int Calls { get; private set; }

    public Task<JobDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        Calls++;
        LastId = id;
        LastToken = cancellationToken;
        return Task.FromResult(Job);
    }

    public Task<PagedResult<JobSummary>> ListAsync(JobListQuery query, CancellationToken cancellationToken)
    {
        Calls++;
        LastQuery = query;
        LastToken = cancellationToken;
        return Task.FromResult(Page);
    }
}
