using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Application.Jobs;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the use case that reads one job.</summary>
public class GetJobTests
{
    private static JobDetails SomeJob(Guid id) => new(
        id,
        "Nightly sync",
        null,
        "Queued",
        new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
        null,
        null,
        new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero),
        [new TaskDetails(1, "provider.sync", JsonDocument.Parse("{}").RootElement, null, "Pending", null, null)]);

    [Fact]
    public async Task Execute_ExistingJob_ReturnsItIncludingASoftDeletedOne()
    {
        var id = Guid.NewGuid();
        var store = new FakeJobReadStore { Job = SomeJob(id) };

        var result = await new GetJob(store).ExecuteAsync(id, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(id, store.LastId);
        Assert.Equal(id, result.Value.Id);
        Assert.NotNull(result.Value.DeletedAt);
        Assert.Single(result.Value.Tasks);
    }

    [Fact]
    public async Task Execute_UnknownJob_ReturnsNotFound()
    {
        var store = new FakeJobReadStore { Job = null };

        var result = await new GetJob(store).ExecuteAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(GetJob.NotFoundCode, result.Error.Code);
        Assert.Equal("job.not_found", result.Error.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
    }

    [Fact]
    public async Task Execute_TheCancellationToken_ReachesTheStore()
    {
        using var source = new CancellationTokenSource();
        var store = new FakeJobReadStore();

        await new GetJob(store).ExecuteAsync(Guid.NewGuid(), source.Token);

        Assert.Equal(source.Token, store.LastToken);
    }
}
