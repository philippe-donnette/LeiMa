using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.ReadStore;

/// <summary>A range of times for a filter: <see cref="From"/> is included, <see cref="To"/> is not, and a missing end is open.</summary>
/// <param name="From">The start of the range (inclusive), or <see langword="null"/> for no lower bound.</param>
/// <param name="To">The end of the range (exclusive), or <see langword="null"/> for no upper bound.</param>
public readonly record struct DateRange(DateTimeOffset? From, DateTimeOffset? To)
{
    /// <summary>Gets a value indicating whether the range has no bound at all, so it filters nothing.</summary>
    public bool IsEmpty => From is null && To is null;
}

/// <summary>A validated request to list jobs, newest first. Every filter that is set must match (AND).</summary>
/// <param name="Page">The 1-based page number.</param>
/// <param name="PageSize">The number of jobs a page holds at most.</param>
/// <param name="IncludeDeleted">Whether soft-deleted jobs are listed too; false lists live jobs only.</param>
/// <param name="Name">Text the job name must contain (case-insensitive), or <see langword="null"/>.</param>
/// <param name="Description">Text the job description must contain (case-insensitive), or <see langword="null"/>.</param>
/// <param name="Statuses">The job statuses to keep; empty keeps every status.</param>
/// <param name="TaskType">A task type at least one task of the job must have, or <see langword="null"/>.</param>
/// <param name="TaskStatus">A status at least one task of the job must have, or <see langword="null"/>.</param>
/// <param name="Created">The range the creation time must be in.</param>
/// <param name="Updated">The range the time of the last update must be in.</param>
/// <param name="Started">The range the start time must be in; a job that has not started never matches.</param>
/// <param name="Finished">The range the finish time must be in; a job that has not finished never matches.</param>
/// <param name="Deleted">The range the deletion time must be in; a bound selects deleted jobs only.</param>
public sealed record JobListQuery(
    int Page,
    int PageSize,
    bool IncludeDeleted,
    string? Name,
    string? Description,
    IReadOnlyList<JobStatus> Statuses,
    string? TaskType,
    JobTaskStatus? TaskStatus,
    DateRange Created,
    DateRange Updated,
    DateRange Started,
    DateRange Finished,
    DateRange Deleted);
