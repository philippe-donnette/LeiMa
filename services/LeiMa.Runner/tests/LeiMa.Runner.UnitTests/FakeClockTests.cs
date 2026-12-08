using Microsoft.Extensions.Time.Testing;

namespace LeiMa.Runner.UnitTests;

/// <summary>Checks that the fake clock the executor tests rely on makes a delay finish when the test moves time, not when real time passes.</summary>
public class FakeClockTests
{
    [Fact]
    public async Task Delay_FinishesWhenTheFakeClockIsAdvancedPastIt()
    {
        var clock = new FakeTimeProvider();
        var delay = Task.Delay(TimeSpan.FromHours(1), clock);
        Assert.False(delay.IsCompleted);

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.False(delay.IsCompleted);

        clock.Advance(TimeSpan.FromMinutes(1));
        await delay.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(delay.IsCompletedSuccessfully);
    }
}
