using LeiMa.Runner.Infrastructure.Http;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests the retry options of the task client, which need no database.</summary>
public class TaskClientOptionsTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    [Fact]
    public void Default_IsWhatAdr0004AsksFor()
    {
        var options = TaskClientOptions.Default;

        Assert.Equal(2, options.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(1), options.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), options.AttemptTimeout);
    }

    [Theory]
    [InlineData(0, 1, 30, 30)]
    [InlineData(2, 1, 30, 96)]
    [InlineData(3, 2, 10, 40 + 28)]
    public void TotalTimeout_IsEveryAttemptPlusTwiceTheBackoff(int retries, int delaySeconds, int attemptSeconds, int expectedSeconds)
    {
        var options = new TaskClientOptions(retries, TimeSpan.FromSeconds(delaySeconds), TimeSpan.FromSeconds(attemptSeconds));

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), options.TotalTimeout);
    }

    [Fact]
    public void Constructor_LimitsAreAllowed()
    {
        var options = new TaskClientOptions(TaskClientOptions.MaxRetriesLimit, TaskClientOptions.LongestTime, TaskClientOptions.LongestTime);

        Assert.True(options.TotalTimeout > TimeSpan.Zero);
    }

    [Theory]
    [InlineData(-1, 1, 30)]
    [InlineData(TaskClientOptions.MaxRetriesLimit + 1, 1, 30)]
    [InlineData(2, 0, 30)]
    [InlineData(2, -1, 30)]
    [InlineData(2, 601, 30)]
    [InlineData(2, 1, 0)]
    [InlineData(2, 1, -1)]
    [InlineData(2, 1, 601)]
    public void Constructor_ValueOutOfRange_IsRefused(int retries, int delaySeconds, int attemptSeconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new TaskClientOptions(retries, TimeSpan.FromSeconds(delaySeconds), TimeSpan.FromSeconds(attemptSeconds)));
    }
}
