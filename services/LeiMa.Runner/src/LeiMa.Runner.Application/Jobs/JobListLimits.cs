namespace LeiMa.Runner.Application.Jobs;

/// <summary>The paging limits for listing jobs; the maximum comes from configuration (<c>Runner:Limits:MaxPageSize</c> in the Api).</summary>
public sealed record JobListLimits
{
    /// <summary>The page size used when the client does not ask for one.</summary>
    public const int DefaultPageSize = 20;

    /// <summary>Initializes a new instance of the <see cref="JobListLimits"/> class.</summary>
    /// <param name="maxPageSize">The largest page size a client may ask for; at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">The maximum is zero or negative.</exception>
    public JobListLimits(int maxPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPageSize, 1);
        MaxPageSize = maxPageSize;
    }

    /// <summary>Gets the limits used when none are configured: at most 100 jobs per page.</summary>
    public static JobListLimits Default { get; } = new(100);

    /// <summary>Gets the largest page size a client may ask for.</summary>
    public int MaxPageSize { get; }
}
