using System.Text.Json;
using LeiMa.Common;

namespace LeiMa.Runner.Domain;

/// <summary>One step of a <see cref="Job"/>: a call to a provider task API with JSON parameters.</summary>
public sealed class JobTask
{
    /// <summary>The error code for a move the status of the task does not allow, such as succeeding a task that is pending.</summary>
    public const string InvalidStateCode = "task.invalid_state";

    /// <summary>The error code for an execution id that is blank or too long.</summary>
    public const string ExecutionIdInvalidCode = "task.execution_id_invalid";

    /// <summary>The error code for an output that is larger than the limit.</summary>
    public const string OutputTooLargeCode = "task.output_too_large";

    /// <summary>The longest execution id the Runner stores, in characters.</summary>
    public const int ExecutionIdMaxLength = 200;

    /// <summary>The longest failure code the Runner stores, in characters; a longer one is cut.</summary>
    public const int ErrorCodeMaxLength = 100;

    /// <summary>The longest failure message the Runner stores, in characters; a longer one is cut and ends with <c>...</c>.</summary>
    public const int ErrorMessageMaxLength = 2000;

    /// <summary>The default for the largest output the Runner stores, in bytes of JSON text (1 MB).</summary>
    public const int DefaultMaxOutputBytes = 1_048_576;

    /// <summary>Initializes a new instance of the <see cref="JobTask"/> class; used by the ORM only.</summary>
    private JobTask()
    {
    }

    /// <summary>Initializes a new, pending task at <paramref name="position"/> in its job.</summary>
    /// <param name="position">The 1-based position in the job.</param>
    /// <param name="taskType">The trimmed task type.</param>
    /// <param name="parameters">The parameters, detached from any parsed document.</param>
    /// <param name="timeout">The timeout, or <c>null</c> for the task type default.</param>
    internal JobTask(int position, string taskType, JsonElement parameters, TimeSpan? timeout)
    {
        Id = Ids.NewId();
        Position = position;
        TaskType = taskType;
        Parameters = parameters;
        Timeout = timeout;
        Status = JobTaskStatus.Pending;
        Run = 1;
    }

    /// <summary>Gets the id of the task.</summary>
    public Guid Id { get; private set; }

    /// <summary>Gets the 1-based position of the task in its job; tasks run in this order. It is the number used by <c>{{tasks.&lt;n&gt;...}}</c> placeholders and in error messages.</summary>
    public int Position { get; private set; }

    /// <summary>Gets the kind of task, resolved to endpoints by the task provider.</summary>
    public string TaskType { get; private set; } = string.Empty;

    /// <summary>Gets the parameters as a JSON object. Placeholders are kept as written and resolved just before the task runs.</summary>
    public JsonElement Parameters { get; private set; }

    /// <summary>Gets the task timeout, or <c>null</c> to use the default of the task type.</summary>
    public TimeSpan? Timeout { get; private set; }

    /// <summary>Gets the status of the task.</summary>
    public JobTaskStatus Status { get; private set; }

    /// <summary>Gets the output the provider reported on success; <c>null</c> until then.</summary>
    public JsonElement? Output { get; private set; }

    /// <summary>Gets the run number, which starts at 1 and increases when a restart resets the task; part of the idempotency key.</summary>
    public int Run { get; private set; }

    /// <summary>Gets the execution id the provider returned when the task was started; <c>null</c> until then.</summary>
    public string? ExecutionId { get; private set; }

    /// <summary>Gets the code of the failure, if the task failed.</summary>
    public string? ErrorCode { get; private set; }

    /// <summary>Gets the message of the failure, if the task failed.</summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>
    /// Gets the time the current run of the task started, in UTC, or <c>null</c> if it has not started.
    /// <see cref="Start"/> sets it, or <see cref="Fail"/> for a task that failed before it was started, so a finished task always has both times; a restart clears it (not built yet).
    /// </summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>
    /// Gets the time the current run of the task reached <c>Succeeded</c>, <c>Failed</c> or <c>Cancelled</c>, in UTC, or <c>null</c> otherwise.
    /// <see cref="Succeed"/> and <see cref="Fail"/> set it; a restart clears it (not built yet).
    /// </summary>
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Gets the time the task was first saved, in UTC. It is <c>default</c> until then: the persistence layer fills it when the task is saved.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Gets the time the task was last saved, in UTC. It is <c>default</c> until the first save: the persistence layer fills it on every save.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Starts the task: it was sent to the provider, or is about to be.</summary>
    /// <param name="now">The time the task starts.</param>
    /// <returns>Success, or a conflict error with the code <see cref="InvalidStateCode"/> if the task is not pending.</returns>
    public Result Start(DateTimeOffset now)
    {
        if (Status != JobTaskStatus.Pending)
        {
            return InvalidState("started", "only a pending task can be started");
        }

        Status = JobTaskStatus.Running;
        StartedAt = now;
        return Result.Success();
    }

    /// <summary>Stores the execution id the provider returned for the start call, so that a restarted worker polls the same execution instead of starting it again.</summary>
    /// <param name="executionId">The execution id; at most <see cref="ExecutionIdMaxLength"/> characters, kept as the provider sent it.</param>
    /// <returns>
    /// Success, which is also given if the same id is already stored; a validation error with the code <see cref="ExecutionIdInvalidCode"/> for a blank or too long id;
    /// or a conflict error with the code <see cref="InvalidStateCode"/> if the task is not running or has another execution id.
    /// </returns>
    public Result SetExecutionId(string executionId)
    {
        if (string.IsNullOrWhiteSpace(executionId) || executionId.Length > ExecutionIdMaxLength)
        {
            return Error.Validation(ExecutionIdInvalidCode, $"Task {Position}: the execution id must have 1 to {ExecutionIdMaxLength} characters.");
        }

        if (Status != JobTaskStatus.Running)
        {
            return InvalidState("given an execution id", "only a running task has an execution");
        }

        if (ExecutionId is not null)
        {
            return string.Equals(ExecutionId, executionId, StringComparison.Ordinal)
                ? Result.Success()
                : InvalidState("given another execution id", "it already has an execution");
        }

        ExecutionId = executionId;
        return Result.Success();
    }

    /// <summary>Finishes the task with the output the provider reported.</summary>
    /// <param name="output">The output; kept as a copy, so it may come from a document that is disposed later.</param>
    /// <param name="maxOutputBytes">The largest output to store, in bytes of JSON text; <see cref="DefaultMaxOutputBytes"/> is the usual value.</param>
    /// <param name="now">The time the task finished.</param>
    /// <returns>
    /// Success, or a conflict error with the code <see cref="InvalidStateCode"/> if the task is not running (the task is unchanged).
    /// If the output is larger than <paramref name="maxOutputBytes"/>, the task is <b>failed</b> with <see cref="TaskFailureCodes.OutputTooLarge"/>
    /// and a validation error with the code <see cref="OutputTooLargeCode"/> is returned, so that the caller knows the task did not succeed.
    /// The output is not stored, and the task is not left running.
    /// </returns>
    public Result Succeed(JsonElement output, int maxOutputBytes, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOutputBytes, 1);
        if (output.ValueKind == JsonValueKind.Undefined)
        {
            throw new ArgumentException("The output must be a JSON value.", nameof(output));
        }

        if (Status != JobTaskStatus.Running)
        {
            return InvalidState("succeeded", "only a running task can succeed");
        }

        if (System.Text.Encoding.UTF8.GetByteCount(output.GetRawText()) > maxOutputBytes)
        {
            Fail(TaskFailureCodes.OutputTooLarge, $"The output is larger than {maxOutputBytes} bytes.", now);
            return Error.Validation(OutputTooLargeCode, $"Task {Position}: the output is larger than {maxOutputBytes} bytes.");
        }

        Output = output.Clone();
        Status = JobTaskStatus.Succeeded;
        FinishedAt = now;
        return Result.Success();
    }

    /// <summary>Fails the task, because the provider reported a failure or the Runner gave up (a timeout, for instance).</summary>
    /// <param name="code">The failure code, such as one of <see cref="TaskFailureCodes"/> or the code the provider sent; cut at <see cref="ErrorCodeMaxLength"/> characters. A missing code becomes <see cref="TaskFailureCodes.Unknown"/>, so that a bad report from a provider never keeps the task from failing.</param>
    /// <param name="message">What went wrong, for people; cut at <see cref="ErrorMessageMaxLength"/> characters, with <c>...</c> at the end.</param>
    /// <param name="now">The time the task failed; it is also the start time of a pending task, which fails without having been started.</param>
    /// <returns>
    /// Success, or a conflict error with the code <see cref="InvalidStateCode"/> if the task is not pending or running; the task keeps the result it has.
    /// </returns>
    public Result Fail(string? code, string? message, DateTimeOffset now)
    {
        if (Status is not (JobTaskStatus.Pending or JobTaskStatus.Running))
        {
            return InvalidState("failed", "only a pending or running task can fail");
        }

        var trimmedCode = string.IsNullOrWhiteSpace(code) ? TaskFailureCodes.Unknown : code.Trim();
        ErrorCode = trimmedCode.Length <= ErrorCodeMaxLength ? trimmedCode : trimmedCode[..ErrorCodeMaxLength];
        ErrorMessage = message is null || message.Length <= ErrorMessageMaxLength ? message : message[..ErrorMessageMaxLength] + "...";
        Status = JobTaskStatus.Failed;
        StartedAt ??= now;
        FinishedAt = now;
        return Result.Success();
    }

    /// <summary>Builds the error for a move the status of the task does not allow.</summary>
    /// <param name="action">What was attempted, as in "Task 2 cannot be <paramref name="action"/>".</param>
    /// <param name="rule">The rule that was broken, without a final period.</param>
    /// <returns>The conflict error.</returns>
    private Error InvalidState(string action, string rule) =>
        Error.Conflict(InvalidStateCode, $"Task {Position} is {Status} and cannot be {action}: {rule}.");
}
