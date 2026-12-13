namespace LeiMa.Runner.Infrastructure.Http;

/// <summary>How the task client retries a call (ADR 0004). The Api reads the values from configuration (#150); <see cref="Default"/> is what ADR 0004 asks for.</summary>
public sealed record TaskClientOptions
{
    /// <summary>The most retries a call may have.</summary>
    public const int MaxRetriesLimit = 10;

    /// <summary>The longest delay or attempt timeout allowed.</summary>
    public static readonly TimeSpan LongestTime = TimeSpan.FromMinutes(10);

    /// <summary>Initializes a new instance of the <see cref="TaskClientOptions"/> class.</summary>
    /// <param name="maxRetries">How many times a call is retried after the first attempt, from 0 to <see cref="MaxRetriesLimit"/>.</param>
    /// <param name="retryDelay">The delay before the first retry; each further retry waits twice as long, with jitter. More than zero, at most <see cref="LongestTime"/>.</param>
    /// <param name="attemptTimeout">How long one attempt may take. More than zero, at most <see cref="LongestTime"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public TaskClientOptions(int maxRetries, TimeSpan retryDelay, TimeSpan attemptTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRetries, MaxRetriesLimit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retryDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(retryDelay, LongestTime);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(attemptTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(attemptTimeout, LongestTime);
        MaxRetries = maxRetries;
        RetryDelay = retryDelay;
        AttemptTimeout = attemptTimeout;
    }

    /// <summary>Gets the options to use when nothing is configured: 2 retries (3 attempts), a first delay of 1 second and 30 seconds for an attempt.</summary>
    public static TaskClientOptions Default { get; } = new(2, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));

    /// <summary>Gets how many times a call is retried after the first attempt.</summary>
    public int MaxRetries { get; }

    /// <summary>Gets the delay before the first retry.</summary>
    public TimeSpan RetryDelay { get; }

    /// <summary>Gets how long one attempt may take; a provider that takes longer is treated like one that is not reachable.</summary>
    public TimeSpan AttemptTimeout { get; }

    /// <summary>
    /// Gets how long a call may take with all its attempts and the waits between them: every attempt at its timeout, plus twice the backoff
    /// (the second time is the room for jitter). It also ends a wait that a <c>Retry-After</c> header of the provider makes too long.
    /// </summary>
    public TimeSpan TotalTimeout => (AttemptTimeout * (MaxRetries + 1)) + (RetryDelay * ((1L << MaxRetries) - 1) * 2);
}
