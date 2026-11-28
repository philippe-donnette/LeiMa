using LeiMa.Common;
using LeiMa.Runner.Application.Repository;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>Creates a queued job from a client's request: the domain validates it, then the job is stored.</summary>
public sealed class CreateJob
{
    /// <summary>Where the new job is stored.</summary>
    private readonly IJobRepository _jobs;

    /// <summary>The size limits a new job must respect, from the configuration.</summary>
    private readonly JobLimits _limits;

    /// <summary>Initializes a new instance of the <see cref="CreateJob"/> class.</summary>
    /// <param name="jobs">Where the new job is stored.</param>
    /// <param name="limits">The size limits a new job must respect.</param>
    public CreateJob(IJobRepository jobs, JobLimits limits)
    {
        _jobs = jobs;
        _limits = limits;
    }

    /// <summary>Validates the request, then stores the job so it is queued. Nothing is stored when the request is refused.</summary>
    /// <param name="command">What the client sent.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>The created job, or the validation error of the first rule that failed, or the error of the save.</returns>
    public async Task<Result<JobDetails>> ExecuteAsync(CreateJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var definitions = ToDefinitions(command.Tasks);
        if (definitions.IsFailure)
        {
            return definitions.Error;
        }

        var created = Job.Create(command.Name, command.Description, definitions.Value, _limits);
        if (created.IsFailure)
        {
            return created.Error;
        }

        _jobs.Add(created.Value);
        var saved = await _jobs.SaveChangesAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        return JobDetails.From(created.Value);
    }

    /// <summary>Turns what the client sent into the domain's task definitions.</summary>
    /// <param name="tasks">The tasks of the request; <see langword="null"/> and empty lists are left for the domain to refuse.</param>
    /// <returns>The definitions, or an error for a task that is missing from the list (<c>null</c>).</returns>
    private static Result<IReadOnlyList<TaskDefinition>?> ToDefinitions(IReadOnlyList<CreateTaskCommand?>? tasks)
    {
        if (tasks is null)
        {
            return Result.Success<IReadOnlyList<TaskDefinition>?>(null);
        }

        var definitions = new List<TaskDefinition>(tasks.Count);
        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            if (task is null)
            {
                return Error.Validation("task.required", $"Task {index + 1}: the task is missing (null).");
            }

            TimeSpan? timeout = task.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
            definitions.Add(new TaskDefinition(task.TaskType ?? string.Empty, task.Parameters, timeout));
        }

        return Result.Success<IReadOnlyList<TaskDefinition>?>(definitions);
    }
}
