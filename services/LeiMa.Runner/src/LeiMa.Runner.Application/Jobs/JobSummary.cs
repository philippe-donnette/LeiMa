namespace LeiMa.Runner.Application.Jobs;

/// <summary>A job as one line of a list: no tasks and no parameters, only what is needed to find and follow it.</summary>
/// <param name="Id">The id of the job.</param>
/// <param name="Name">The name of the job.</param>
/// <param name="Description">The description, or <see langword="null"/>.</param>
/// <param name="Status">The job status, such as <c>Queued</c>.</param>
/// <param name="TaskCount">The number of tasks in the job.</param>
/// <param name="CreatedAt">When the job was first saved, in UTC.</param>
/// <param name="UpdatedAt">When the job was last saved, in UTC.</param>
/// <param name="StartedAt">When the current run started, or <see langword="null"/> if it has not started.</param>
/// <param name="FinishedAt">When the current run finished, or <see langword="null"/> if it has not.</param>
/// <param name="DeletedAt">When the job was soft deleted, or <see langword="null"/> for a live job.</param>
public sealed record JobSummary(
    Guid Id,
    string Name,
    string? Description,
    string Status,
    int TaskCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? DeletedAt);
