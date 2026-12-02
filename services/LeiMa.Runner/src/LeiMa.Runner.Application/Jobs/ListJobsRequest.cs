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
/// <param name="Status">Job statuses to keep (a job needs one of them); repeat the parameter for several.</param>
/// <param name="TaskType">A task type at least one task of the job must have.</param>
/// <param name="TaskStatus">A status at least one task of the job must have.</param>
/// <param name="CreatedFrom">Creation time from (inclusive), ISO 8601.</param>
/// <param name="CreatedTo">Creation time until (exclusive), ISO 8601.</param>
/// <param name="UpdatedFrom">Time of the last update from (inclusive), ISO 8601.</param>
/// <param name="UpdatedTo">Time of the last update until (exclusive), ISO 8601.</param>
/// <param name="StartedFrom">Start time from (inclusive), ISO 8601.</param>
/// <param name="StartedTo">Start time until (exclusive), ISO 8601.</param>
/// <param name="FinishedFrom">Finish time from (inclusive), ISO 8601.</param>
/// <param name="FinishedTo">Finish time until (exclusive), ISO 8601.</param>
/// <param name="DeletedFrom">Deletion time from (inclusive), ISO 8601; selects deleted jobs.</param>
/// <param name="DeletedTo">Deletion time until (exclusive), ISO 8601; selects deleted jobs.</param>
public sealed record ListJobsRequest(
    string? Page = null,
    string? PageSize = null,
    string? IncludeDeleted = null,
    string? Name = null,
    string? Description = null,
    IReadOnlyList<string>? Status = null,
    string? TaskType = null,
    string? TaskStatus = null,
    string? CreatedFrom = null,
    string? CreatedTo = null,
    string? UpdatedFrom = null,
    string? UpdatedTo = null,
    string? StartedFrom = null,
    string? StartedTo = null,
    string? FinishedFrom = null,
    string? FinishedTo = null,
    string? DeletedFrom = null,
    string? DeletedTo = null);
