namespace LeiMa.Runner.Infrastructure.Queue;

/// <summary>How an instance takes jobs from the queue and runs them (ADR 0004).</summary>
/// <param name="RunJobs">Whether this instance runs jobs at all.</param>
/// <param name="MaxConcurrentJobs">How many jobs the instance runs at once.</param>
/// <param name="PollInterval">How long to wait before looking again at an empty queue.</param>
/// <param name="LeaseDuration">How long a claim on a job holds without being renewed.</param>
public sealed record JobQueueOptions(bool RunJobs, int MaxConcurrentJobs, TimeSpan PollInterval, TimeSpan LeaseDuration);
