namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>The outcome of one call to a provider's task API: a value, or a <see cref="TaskCallFailure"/>.</summary>
/// <typeparam name="T">The type of the value of a successful call.</typeparam>
public sealed class TaskCallResult<T>
{
    /// <summary>The value of a successful call.</summary>
    private readonly T? _value;

    /// <summary>Initializes a new instance of the <see cref="TaskCallResult{T}"/> class.</summary>
    /// <param name="value">The value, for a success.</param>
    /// <param name="failure">The failure, for a failed call.</param>
    private TaskCallResult(T? value, TaskCallFailure? failure)
    {
        _value = value;
        Failure = failure;
    }

    /// <summary>Gets a value indicating whether the call succeeded.</summary>
    public bool IsSuccess => Failure is null;

    /// <summary>Gets the value of a successful call.</summary>
    /// <exception cref="InvalidOperationException">The call failed.</exception>
    public T Value => Failure is null ? _value! : throw new InvalidOperationException("The call failed, so it has no value.");

    /// <summary>Gets the failure, or <see langword="null"/> if the call succeeded.</summary>
    public TaskCallFailure? Failure { get; }

    /// <summary>Creates the result of a successful call.</summary>
    /// <param name="value">What the call returned.</param>
    /// <returns>The result.</returns>
    public static TaskCallResult<T> Success(T value) => new(value, null);

    /// <summary>Creates the result of a failed call.</summary>
    /// <param name="failure">What went wrong.</param>
    /// <returns>The result.</returns>
    public static TaskCallResult<T> Fail(TaskCallFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new TaskCallResult<T>(default, failure);
    }
}
