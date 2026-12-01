namespace LeiMa.Runner.Application.Jobs;

/// <summary>
/// What a client sends to list jobs, exactly as it arrived: every value is text, so that a wrong value gets a clear error code
/// and the list of valid values instead of a generic binding failure. <see cref="ListJobs"/> checks and converts it.
/// </summary>
/// <param name="Page">The page number, 1 or more; default 1.</param>
/// <param name="PageSize">The page size, 1 up to the configured maximum; default 20.</param>
/// <param name="IncludeDeleted"><c>true</c> to list soft-deleted jobs too; default <c>false</c>.</param>
/// <param name="Name">Text the job name must contain, case-insensitive.</param>
/// <param name="Description">Text the job description must contain, case-insensitive.</param>
public sealed record ListJobsRequest(string? Page = null, string? PageSize = null, string? IncludeDeleted = null, string? Name = null, string? Description = null);
