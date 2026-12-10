using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Infrastructure.Http;

/// <summary>
/// Reads the JSON answers of a provider's task API (ADR 0004). An answer that does not follow the contract is a permanent failure with the code
/// <see cref="TaskCallFailure.InvalidResponseCode"/>: asking again would give the same answer. The messages never contain the answer itself,
/// because it comes from outside and is stored and logged.
/// </summary>
public static class TaskApiResponseParser
{
    /// <summary>The output of a task whose provider sent none: JSON <c>null</c>, so that a task that only reports success (a ping) is a valid task.</summary>
    private static readonly JsonElement NoOutput = JsonDocument.Parse("null").RootElement.Clone();

    /// <summary>Reads the answer of the action call: <c>{ "executionId": "..." }</c>.</summary>
    /// <param name="body">The body of the response.</param>
    /// <returns>The execution id, or a permanent failure when the body is not a JSON object with an <c>executionId</c> of 1 to <see cref="JobTask.ExecutionIdMaxLength"/> characters.</returns>
    public static TaskCallResult<string> ParseStart(string body)
    {
        using var document = Open(body);
        if (document is null)
        {
            return TaskCallResult<string>.Fail(Invalid("The start answer is not a JSON object."));
        }

        var found = document.RootElement.TryGetProperty("executionId", out var property) && property.ValueKind == JsonValueKind.String;
        var executionId = found ? property.GetString() : null;
        return string.IsNullOrWhiteSpace(executionId) || executionId.Length > JobTask.ExecutionIdMaxLength
            ? TaskCallResult<string>.Fail(Invalid($"The start answer has no valid executionId of 1 to {JobTask.ExecutionIdMaxLength} characters."))
            : TaskCallResult<string>.Success(executionId);
    }

    /// <summary>
    /// Reads the answer of the status call: <c>{ "status": "Running" | "Succeeded" | "Failed", "output": ..., "error": { "code": "...", "message": "..." } }</c>.
    /// The <c>status</c> is required and compared exactly; <c>output</c> is optional (a missing one is JSON <c>null</c>), and so are <c>error</c> and its two fields.
    /// </summary>
    /// <param name="body">The body of the response.</param>
    /// <returns>The report, or a permanent failure when the body is not a JSON object with a known <c>status</c>.</returns>
    public static TaskCallResult<TaskStatusReport> ParseStatus(string body)
    {
        using var document = Open(body);
        if (document is null)
        {
            return TaskCallResult<TaskStatusReport>.Fail(Invalid("The status answer is not a JSON object."));
        }

        var root = document.RootElement;
        var status = root.TryGetProperty("status", out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
        switch (status)
        {
            case "Running":
                return TaskCallResult<TaskStatusReport>.Success(TaskStatusReport.Running());
            case "Succeeded":
                var output = root.TryGetProperty("output", out var found) ? found.Clone() : NoOutput;
                return TaskCallResult<TaskStatusReport>.Success(TaskStatusReport.Succeeded(output));
            case "Failed":
                var error = root.TryGetProperty("error", out var details) && details.ValueKind == JsonValueKind.Object ? details : default;
                return TaskCallResult<TaskStatusReport>.Success(TaskStatusReport.Failed(ReadText(error, "code"), ReadText(error, "message")));
            default:
                return TaskCallResult<TaskStatusReport>.Fail(Invalid("The status answer has no valid status (Running, Succeeded or Failed)."));
        }
    }

    /// <summary>Parses the body and checks that it is a JSON object.</summary>
    /// <param name="body">The body of the response.</param>
    /// <returns>The document, which the caller disposes; or <see langword="null"/> when the body is empty, not JSON, or not an object.</returns>
    private static JsonDocument? Open(string body)
    {
        try
        {
            var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a text field of an object.</summary>
    /// <param name="element">The object, or an undefined element when there is none.</param>
    /// <param name="name">The name of the field.</param>
    /// <returns>The text, or <see langword="null"/> when there is no object, no such field or the field is not text.</returns>
    private static string? ReadText(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Creates the failure for an answer that breaks the contract.</summary>
    /// <param name="message">What is wrong, without the answer itself.</param>
    /// <returns>A permanent failure.</returns>
    private static TaskCallFailure Invalid(string message) =>
        new(TaskCallFailureKind.Permanent, TaskCallFailure.InvalidResponseCode, message);
}
