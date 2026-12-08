using System.Text.Json;

namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>The answer of a provider's status endpoint: still running, succeeded with an output, or failed with an error.</summary>
public sealed record TaskStatusReport
{
    /// <summary>Initializes a new instance of the <see cref="TaskStatusReport"/> class.</summary>
    /// <param name="state">The state of the execution.</param>
    /// <param name="output">The output, for a success; undefined otherwise.</param>
    /// <param name="errorCode">The provider's error code, for a failure.</param>
    /// <param name="errorMessage">The provider's error message, for a failure.</param>
    private TaskStatusReport(ProviderTaskState state, JsonElement output, string? errorCode, string? errorMessage)
    {
        State = state;
        Output = output;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    /// <summary>Gets the state of the execution.</summary>
    public ProviderTaskState State { get; }

    /// <summary>Gets the output of a <see cref="ProviderTaskState.Succeeded"/> execution; its <see cref="JsonElement.ValueKind"/> is <see cref="JsonValueKind.Undefined"/> in any other state.</summary>
    public JsonElement Output { get; }

    /// <summary>Gets the error code of a <see cref="ProviderTaskState.Failed"/> execution, as the provider sent it; <see langword="null"/> if it sent none.</summary>
    public string? ErrorCode { get; }

    /// <summary>Gets the error message of a <see cref="ProviderTaskState.Failed"/> execution, as the provider sent it; <see langword="null"/> if it sent none.</summary>
    public string? ErrorMessage { get; }

    /// <summary>Creates the report of an execution that is not finished.</summary>
    /// <returns>The report.</returns>
    public static TaskStatusReport Running() => new(ProviderTaskState.Running, default, null, null);

    /// <summary>Creates the report of an execution that succeeded.</summary>
    /// <param name="output">The output; any JSON value, including <c>null</c>.</param>
    /// <returns>The report.</returns>
    /// <exception cref="ArgumentException">The output is not a JSON value (<see cref="JsonValueKind.Undefined"/>).</exception>
    public static TaskStatusReport Succeeded(JsonElement output)
    {
        if (output.ValueKind == JsonValueKind.Undefined)
        {
            throw new ArgumentException("The output must be a JSON value.", nameof(output));
        }

        return new TaskStatusReport(ProviderTaskState.Succeeded, output, null, null);
    }

    /// <summary>Creates the report of an execution that failed.</summary>
    /// <param name="errorCode">The error code the provider sent, if any.</param>
    /// <param name="errorMessage">The error message the provider sent, if any.</param>
    /// <returns>The report.</returns>
    public static TaskStatusReport Failed(string? errorCode, string? errorMessage) =>
        new(ProviderTaskState.Failed, default, errorCode, errorMessage);
}
