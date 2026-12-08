namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>What the executor should do about a call to a provider that failed.</summary>
public enum TaskCallFailureKind
{
    /// <summary>The call failed in a way that may pass (network error, timeout of the call, 408, 429, 5xx) and the client has used up its retries; the executor decides whether to try later.</summary>
    Transient = 0,

    /// <summary>The call can never succeed as it is (a 4xx other than 408, 429 and 404, or an answer that breaks the task API contract); it is not retried.</summary>
    Permanent,

    /// <summary>The provider does not know the execution (the status call gave 404); the task fails with <c>ExecutionNotFound</c>.</summary>
    NotFound,
}
