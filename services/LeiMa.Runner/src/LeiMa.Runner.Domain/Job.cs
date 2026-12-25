using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Domain.Placeholders;

namespace LeiMa.Runner.Domain;

/// <summary>A job: an ordered list of tasks that run one after another against provider APIs.</summary>
public sealed class Job
{
    /// <summary>The longest allowed job name.</summary>
    public const int NameMaxLength = 200;

    /// <summary>The longest allowed job description.</summary>
    public const int DescriptionMaxLength = 2000;

    /// <summary>The longest allowed task type.</summary>
    public const int TaskTypeMaxLength = 100;

    /// <summary>The error code for a placeholder that refers to a task that does not run before the task that uses it.</summary>
    public const string PlaceholderReferenceInvalidCode = "task.placeholder_reference_invalid";

    /// <summary>The error code for deleting a job that is queued or running.</summary>
    public const string NotDeletableCode = "job.not_deletable";

    /// <summary>The error code for a move the status of the job or of its tasks does not allow.</summary>
    public const string InvalidStateCode = "job.invalid_state";

    /// <summary>The parameters of a task that was given none: an empty JSON object.</summary>
    private static readonly JsonElement NoParameters = ParseNoParameters();

    /// <summary>The tasks of the job, in position order; the ORM maps this field.</summary>
    private readonly List<JobTask> _tasks = [];

    /// <summary>Initializes a new instance of the <see cref="Job"/> class; used by the ORM and <see cref="Create"/> only.</summary>
    private Job()
    {
    }

    /// <summary>Gets the id of the job.</summary>
    public Guid Id { get; private set; }

    /// <summary>Gets the name of the job.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Gets the optional description of the job.</summary>
    public string? Description { get; private set; }

    /// <summary>Gets the status of the job.</summary>
    public JobStatus Status { get; private set; }

    /// <summary>Gets the time the job was soft deleted, or <c>null</c> if it was not.</summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>Gets the time the job was first saved, in UTC. It is <c>default</c> until then: the persistence layer fills it when the job is saved.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Gets the time the job was last saved, in UTC. It is <c>default</c> until the first save: the persistence layer fills it on every save.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Gets the time the current run of the job started, in UTC, or <c>null</c> if it has not started.
    /// <see cref="Start"/> sets it; a restart clears it (not built yet).
    /// </summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>
    /// Gets the time the current run of the job reached <c>Succeeded</c>, <c>Failed</c> or <c>Cancelled</c>, in UTC, or <c>null</c> otherwise.
    /// <see cref="Succeed"/> and <see cref="Fail"/> set it; a restart clears it (not built yet).
    /// </summary>
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Gets the tasks of the job, in the order they run.</summary>
    public IReadOnlyList<JobTask> Tasks => _tasks;

    /// <summary>Creates a queued job whose tasks are numbered 1 to n in the order given.</summary>
    /// <param name="name">The job name; required, trimmed, at most <see cref="NameMaxLength"/> characters.</param>
    /// <param name="description">An optional description of at most <see cref="DescriptionMaxLength"/> characters; blank becomes <c>null</c>.</param>
    /// <param name="tasks">The tasks, in the order they must run; at least one.</param>
    /// <param name="limits">The size limits to apply; <see cref="JobLimits.Default"/> if omitted. Services pass the configured limits.</param>
    /// <returns>The job, or a validation error naming the first rule that failed.</returns>
    public static Result<Job> Create(string? name, string? description, IReadOnlyList<TaskDefinition>? tasks, JobLimits? limits = null)
    {
        limits ??= JobLimits.Default;

        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName))
        {
            return Error.Validation("job.name_required", "The job name is required.");
        }

        if (trimmedName.Length > NameMaxLength)
        {
            return Error.Validation("job.name_too_long", $"The job name can have at most {NameMaxLength} characters.");
        }

        var trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is { Length: > DescriptionMaxLength })
        {
            return Error.Validation("job.description_too_long", $"The job description can have at most {DescriptionMaxLength} characters.");
        }

        if (tasks is null || tasks.Count == 0)
        {
            return Error.Validation("job.tasks_required", "A job needs at least one task.");
        }

        if (tasks.Count > limits.MaxTasksPerJob)
        {
            return Error.Validation("job.too_many_tasks", $"A job can have at most {limits.MaxTasksPerJob} tasks.");
        }

        var job = new Job
        {
            Id = Ids.NewId(),
            Name = trimmedName,
            Description = trimmedDescription,
            Status = JobStatus.Queued,
        };

        for (var index = 0; index < tasks.Count; index++)
        {
            var position = index + 1;
            var task = BuildTask(position, tasks[index], limits);
            if (task.IsFailure)
            {
                return task.Error;
            }

            job._tasks.Add(task.Value);
        }

        return job;
    }

    /// <summary>Starts the job: a worker takes it from the queue and runs its tasks.</summary>
    /// <param name="now">The time the job starts.</param>
    /// <returns>Success, or a conflict error with the code <see cref="InvalidStateCode"/> if the job is not queued (the job is unchanged).</returns>
    public Result Start(DateTimeOffset now)
    {
        if (Status != JobStatus.Queued)
        {
            return InvalidState("started", "only a queued job can be started");
        }

        Status = JobStatus.Running;
        StartedAt = now;
        return Result.Success();
    }

    /// <summary>Finishes the job after all of its tasks succeeded.</summary>
    /// <param name="now">The time the job finished.</param>
    /// <returns>
    /// Success, or a conflict error with the code <see cref="InvalidStateCode"/> if the job is not running or a task has not succeeded (the job is unchanged).
    /// </returns>
    public Result Succeed(DateTimeOffset now)
    {
        if (Status != JobStatus.Running)
        {
            return InvalidState("succeeded", "only a running job can succeed");
        }

        if (_tasks.Any(task => task.Status != JobTaskStatus.Succeeded))
        {
            return InvalidState("succeeded", "not every task has succeeded");
        }

        Status = JobStatus.Succeeded;
        FinishedAt = now;
        return Result.Success();
    }

    /// <summary>Fails the job after one of its tasks failed; the tasks that did not run stay pending.</summary>
    /// <param name="now">The time the job failed.</param>
    /// <returns>
    /// Success, or a conflict error with the code <see cref="InvalidStateCode"/> if the job is not running or no task has failed (the job is unchanged).
    /// </returns>
    public Result Fail(DateTimeOffset now)
    {
        if (Status != JobStatus.Running)
        {
            return InvalidState("failed", "only a running job can fail");
        }

        if (!_tasks.Any(task => task.Status == JobTaskStatus.Failed))
        {
            return InvalidState("failed", "no task has failed");
        }

        Status = JobStatus.Failed;
        FinishedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Soft deletes the job: it stays in the database, marked with the deletion time, and is hidden from normal queries.
    /// A <c>Queued</c> or <c>Running</c> job cannot be deleted (ADR 0004); it has to be stopped or cancelled first.
    /// </summary>
    /// <param name="now">The deletion time, in UTC.</param>
    /// <returns>
    /// Success, or a conflict error with the code <see cref="NotDeletableCode"/> if the job is queued or running.
    /// Deleting a job that is already deleted is a success that changes nothing, so the first deletion time is kept and a retry is safe.
    /// </returns>
    public Result Delete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
        {
            return Result.Success();
        }

        if (Status is JobStatus.Queued or JobStatus.Running)
        {
            return Error.Conflict(NotDeletableCode, $"A {Status} job cannot be deleted. Stop or cancel it first.");
        }

        DeletedAt = now;
        return Result.Success();
    }

    /// <summary>Builds the error for a move the job does not allow.</summary>
    /// <param name="action">What was attempted, as in "The job cannot be <paramref name="action"/>".</param>
    /// <param name="rule">The rule that was broken, without a final period.</param>
    /// <returns>The conflict error.</returns>
    private Error InvalidState(string action, string rule) =>
        Error.Conflict(InvalidStateCode, $"The job is {Status} and cannot be {action}: {rule}.");

    /// <summary>Validates a task definition and builds the pending task at <paramref name="position"/>.</summary>
    /// <param name="position">The 1-based position of the task.</param>
    /// <param name="definition">What the caller asked for.</param>
    /// <param name="limits">The size limits to apply.</param>
    /// <returns>The task, or a validation error.</returns>
    private static Result<JobTask> BuildTask(int position, TaskDefinition definition, JobLimits limits)
    {
        var taskType = definition.TaskType?.Trim();
        if (string.IsNullOrEmpty(taskType))
        {
            return Error.Validation("task.type_required", $"Task {position}: the task type is required.");
        }

        if (taskType.Length > TaskTypeMaxLength)
        {
            return Error.Validation("task.type_too_long", $"Task {position}: the task type can have at most {TaskTypeMaxLength} characters.");
        }

        var parameters = definition.Parameters.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? NoParameters
            : definition.Parameters;
        if (parameters.ValueKind != JsonValueKind.Object)
        {
            return Error.Validation("task.parameters_invalid", $"Task {position}: the parameters must be a JSON object.");
        }

        if (definition.Timeout is { } timeout && timeout <= TimeSpan.Zero)
        {
            return Error.Validation("task.timeout_invalid", $"Task {position}: the timeout must be greater than zero.");
        }

        if (definition.Timeout is { } requested && requested > limits.MaxTaskTimeout)
        {
            return Error.Validation(
                "task.timeout_too_long",
                $"Task {position}: the timeout can be at most {limits.MaxTaskTimeout.TotalSeconds:0.##} seconds.");
        }

        var placeholderError = FindPlaceholderError(position, parameters);
        if (placeholderError is not null)
        {
            return placeholderError;
        }

        return new JobTask(position, taskType, parameters.Clone(), definition.Timeout);
    }

    /// <summary>Builds the empty JSON object used for a task without parameters; the element stays valid after its parser is gone.</summary>
    /// <returns>The element <c>{}</c>.</returns>
    private static JsonElement ParseNoParameters()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    /// <summary>Looks through every string value of the parameters for a placeholder that is wrong (ADR 0004).</summary>
    /// <param name="position">The 1-based position of the task the parameters belong to.</param>
    /// <param name="value">The JSON value to check, including everything nested in it.</param>
    /// <returns>The first error found, or <see langword="null"/> if all placeholders are valid.</returns>
    private static Error? FindPlaceholderError(int position, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return CheckPlaceholders(position, value.GetString() ?? string.Empty);
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    if (FindPlaceholderError(position, property.Value) is { } error)
                    {
                        return error;
                    }
                }

                return null;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    if (FindPlaceholderError(position, item) is { } error)
                    {
                        return error;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>Checks the placeholders of one string: well formed, and only referring to earlier tasks.</summary>
    /// <param name="position">The 1-based position of the task the string belongs to.</param>
    /// <param name="text">The string value.</param>
    /// <returns>The error, or <see langword="null"/> if the string is valid.</returns>
    private static Error? CheckPlaceholders(int position, string text)
    {
        var parsed = PlaceholderParser.Parse(text);
        if (parsed.IsFailure)
        {
            return Error.Validation(parsed.Error.Code, $"Task {position}: {parsed.Error.Message}");
        }

        foreach (var part in parsed.Value)
        {
            if (part is ReferencePart reference && reference.TaskPosition >= position)
            {
                return Error.Validation(
                    PlaceholderReferenceInvalidCode,
                    $"Task {position}: a placeholder refers to task {reference.TaskPosition}, but a task can only use the output of an earlier task.");
            }
        }

        return null;
    }
}
