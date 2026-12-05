using LeiMa.Common;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Keeps the jobs in memory and counts what a use case does with them.</summary>
internal sealed class FakeJobRepository : IJobRepository
{
    public List<Job> Added { get; } = [];

    public List<Job> Removed { get; } = [];

    public int SaveCount { get; private set; }

    public CancellationToken LastToken { get; private set; }

    public Result SaveResult { get; set; } = Result.Success();

    public void Add(Job job) => Added.Add(job);

    public Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Added.FirstOrDefault(job => job.Id == id));

    public void Remove(Job job)
    {
        Added.Remove(job);
        Removed.Add(job);
    }

    public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
    {
        SaveCount++;
        LastToken = cancellationToken;
        return Task.FromResult(SaveResult);
    }
}
