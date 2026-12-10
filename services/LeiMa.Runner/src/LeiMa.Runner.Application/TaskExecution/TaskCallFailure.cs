namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>A call to a provider's task API that failed, in the terms the executor needs: how bad it is, a stable code and a message without request data.</summary>
public sealed record TaskCallFailure
{
    /// <summary>The code for a provider that could not be reached or kept answering with errors that may pass.</summary>
    public const string UnavailableCode = "provider.unavailable";

    /// <summary>The code for a provider that refused the call (a 4xx other than 404, 408 and 429).</summary>
    public const string RejectedCode = "provider.rejected";

    /// <summary>The code for an execution that the provider does not know (a 404 on the status call).</summary>
    public const string NotFoundCode = "provider.not_found";

    /// <summary>The code for an answer that does not follow the task API contract (not JSON, a missing <c>executionId</c> or <c>status</c>, an unknown status).</summary>
    public const string InvalidResponseCode = "provider.invalid_response";

    /// <summary>Initializes a new instance of the <see cref="TaskCallFailure"/> class.</summary>
    /// <param name="kind">How bad the failure is.</param>
    /// <param name="code">A stable code, such as <see cref="UnavailableCode"/>; stored on the task if the call makes it fail.</param>
    /// <param name="message">What went wrong, for people; it must not contain URLs, tokens, parameters or the provider's answer, because it is stored and logged.</param>
    /// <exception cref="ArgumentException">The code or the message is blank.</exception>
    public TaskCallFailure(TaskCallFailureKind kind, string code, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Kind = kind;
        Code = code;
        Message = message;
    }

    /// <summary>Gets how bad the failure is.</summary>
    public TaskCallFailureKind Kind { get; }

    /// <summary>Gets the stable code of the failure.</summary>
    public string Code { get; }

    /// <summary>Gets the message of the failure, without request data.</summary>
    public string Message { get; }
}
