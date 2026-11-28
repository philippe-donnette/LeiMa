using System.Text.Json;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>A job with its tasks as a client sees it; the same shape is used to create and to read a job.</summary>
/// <param name="Id">The id of the job.</param>
/// <param name="Name">The name of the job.</param>
/// <param name="Description">The description, or <see langword="null"/>.</param>
/// <param name="Status">The job status, such as <c>Queued</c>.</param>
/// <param name="Tasks">The tasks, in the order they run.</param>
public sealed record JobDetails(Guid Id, string Name, string? Description, string Status, IReadOnlyList<TaskDetails> Tasks)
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
            job.Tasks.Select(task => new TaskDetails(
                task.Position,
                task.TaskType,
                task.Parameters,
                task.Timeout?.TotalSeconds,
                task.Status.ToString())).ToList());
    }
}

/// <summary>One task of a job as a client sees it.</summary>
/// <param name="Position">The 1-based position in the job.</param>
/// <param name="TaskType">The kind of task.</param>
/// <param name="Parameters">The parameters as stored, placeholders included.</param>
/// <param name="TimeoutSeconds">The task timeout in seconds, or <see langword="null"/> for the default of the task type.</param>
/// <param name="Status">The task status, such as <c>Pending</c>.</param>
public sealed record TaskDetails(int Position, string TaskType, JsonElement Parameters, double? TimeoutSeconds, string Status);
