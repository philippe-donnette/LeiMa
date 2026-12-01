namespace LeiMa.Runner.Application.ReadStore;

/// <summary>A validated request to list jobs, newest first. Filters are added to it one by one.</summary>
/// <param name="Page">The 1-based page number.</param>
/// <param name="PageSize">The number of jobs a page holds at most.</param>
/// <param name="IncludeDeleted">Whether soft-deleted jobs are listed too; false lists live jobs only.</param>
public sealed record JobListQuery(int Page, int PageSize, bool IncludeDeleted);
