using System.Text.Json;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>A job with its tasks as a client sees it; the same shape is used to create and to read a job.</summary>
/// <param name="Id">The id of the job.</param>
/// <param name="Name">The name of the job.</param>
/// <param name="Description">The description, or <see langword="null"/>.</param>
/// <param name="Status">The job status, such as <c>Queued</c>.</param>
/// <param name="CreatedAt">When the job was first saved, in UTC.</param>
/// <param name="UpdatedAt">When the job was last saved, in UTC.</param>
/// <param name="StartedAt">When the current run started, or <see langword="null"/> if it has not started.</param>
/// <param name="FinishedAt">When the current run finished, or <see langword="null"/> if it has not.</param>
/// <param name="DeletedAt">When the job was soft deleted, or <see langword="null"/> for a live job.</param>
/// <param name="Tasks">The tasks, in the order they run.</param>
public sealed record JobDetails(
    Guid Id,
    string Name,
    string? Description,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? DeletedAt,
    IReadOnlyList<TaskDetails> Tasks)
{
    /// <summary>Describes a job for a client.</summary>
    /// <param name="job">The job.</param>
    /// <returns>The details of the job and its tasks.</returns>
    public static JobDetails From(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return new JobDetails(
            job.Id,
            job.Name,
            job.Description,
            job.Status.ToString(),
            job.CreatedAt,
            job.UpdatedAt,
            job.StartedAt,
            job.FinishedAt,
            job.DeletedAt,
            job.Tasks.Select(task => new TaskDetails(
                task.Position,
                task.TaskType,
                task.Parameters,
                task.Timeout?.TotalSeconds,
                task.Status.ToString(),
                task.StartedAt,
                task.FinishedAt)).ToList());
    }
}

/// <summary>One task of a job as a client sees it.</summary>
/// <param name="Position">The 1-based position in the job.</param>
/// <param name="TaskType">The kind of task.</param>
/// <param name="Parameters">The parameters as stored, placeholders included.</param>
/// <param name="TimeoutSeconds">The task timeout in seconds, or <see langword="null"/> for the default of the task type.</param>
/// <param name="Status">The task status, such as <c>Pending</c>.</param>
/// <param name="StartedAt">When the current run of the task started, or <see langword="null"/> if it has not started.</param>
/// <param name="FinishedAt">When the current run of the task finished, or <see langword="null"/> if it has not.</param>
public sealed record TaskDetails(
    int Position,
    string TaskType,
    JsonElement Parameters,
    double? TimeoutSeconds,
    string Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt);
