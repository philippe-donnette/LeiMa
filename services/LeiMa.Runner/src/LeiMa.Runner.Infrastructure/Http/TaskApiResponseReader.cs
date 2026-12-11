using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.Infrastructure.Http;

/// <summary>
/// Turns the response of a provider's task API into the result of the call: the status code first (<see cref="TaskApiFailures"/>), and only for a success
/// the body (<see cref="TaskApiResponseParser"/>). Both calls go through here, so they cannot drift apart. A failure to read the body is thrown as it is.
/// </summary>
public static class TaskApiResponseReader
{
    /// <summary>Reads the response to the action call.</summary>
    /// <param name="response">The response of the provider.</param>
    /// <param name="cancellationToken">Cancels the reading of the body.</param>
    /// <returns>The execution id, or the failure.</returns>
    public static async ValueTask<TaskCallResult<string>> ReadStartAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (TaskApiFailures.TryGetStartFailure(response.StatusCode, out var failure))
        {
            return TaskCallResult<string>.Fail(failure);
        }

        return TaskApiResponseParser.ParseStart(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    /// <summary>Reads the response to the status call.</summary>
    /// <param name="response">The response of the provider.</param>
    /// <param name="cancellationToken">Cancels the reading of the body.</param>
    /// <returns>The report of the execution, or the failure.</returns>
    public static async ValueTask<TaskCallResult<TaskStatusReport>> ReadStatusAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (TaskApiFailures.TryGetStatusFailure(response.StatusCode, out var failure))
        {
            return TaskCallResult<TaskStatusReport>.Fail(failure);
        }

        return TaskApiResponseParser.ParseStatus(await response.Content.ReadAsStringAsync(cancellationToken));
    }
}
