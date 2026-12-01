using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.ReadStore;

/// <summary>A validated request to list jobs, newest first. Every filter that is set must match (AND).</summary>
/// <param name="Page">The 1-based page number.</param>
/// <param name="PageSize">The number of jobs a page holds at most.</param>
/// <param name="IncludeDeleted">Whether soft-deleted jobs are listed too; false lists live jobs only.</param>
/// <param name="Name">Text the job name must contain (case-insensitive), or <see langword="null"/>.</param>
/// <param name="Description">Text the job description must contain (case-insensitive), or <see langword="null"/>.</param>
/// <param name="Statuses">The job statuses to keep; empty keeps every status.</param>
/// <param name="TaskType">A task type at least one task of the job must have, or <see langword="null"/>.</param>
/// <param name="TaskStatus">A status at least one task of the job must have, or <see langword="null"/>.</param>
public sealed record JobListQuery(
    int Page,
    int PageSize,
    bool IncludeDeleted,
    string? Name,
    string? Description,
    IReadOnlyList<JobStatus> Statuses,
    string? TaskType,
    JobTaskStatus? TaskStatus);
