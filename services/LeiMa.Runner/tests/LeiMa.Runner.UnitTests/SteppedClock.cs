using Microsoft.Extensions.Time.Testing;

namespace LeiMa.Runner.UnitTests;

/// <summary>
/// A fake clock that knows when the code under test starts to wait, so that a test can advance it exactly once per wait.
/// Advancing it in a loop instead can move the time on before the code has reacted to the last step, and past a deadline.
/// </summary>
internal sealed class SteppedClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    /// <summary>Counts the timers that were created and not yet advanced over.</summary>
    private readonly SemaphoreSlim _waits = new(0);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        _waits.Release();
        return timer;
    }

    /// <summary>Advances the clock by <paramref name="step"/> each time a wait starts, until <paramref name="running"/> is completed.</summary>
    public async Task AdvanceUntilCompletedAsync(Task running, TimeSpan step)
    {
        while (true)
        {
            using var stop = new CancellationTokenSource();
            var wait = _waits.WaitAsync(stop.Token);
            if (await Task.WhenAny(running, wait).WaitAsync(TimeSpan.FromSeconds(10)) == running)
            {
                await stop.CancelAsync();
                return;
            }

            Advance(step);
        }
    }
}
