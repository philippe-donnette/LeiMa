using System.Diagnostics.CodeAnalysis;
using System.Net;
using LeiMa.Runner.Application.TaskExecution;
using Polly.Timeout;

namespace LeiMa.Runner.Infrastructure.Http;

/// <summary>
/// Turns what went wrong with one call to a provider's task API into a <see cref="TaskCallFailure"/> (ADR 0004): HTTP 408, 429 and 5xx and network errors are
/// transient, a 404 on the status call is an unknown execution, every other status that is not a success is permanent.
/// The messages hold the status number only: never a URL, a body or the text of an exception, because they are stored and logged.
/// </summary>
public static class TaskApiFailures
{
    /// <summary>Checks the status code of the answer to the action call.</summary>
    /// <param name="status">The status code of the response.</param>
    /// <param name="failure">The failure, when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="false"/> for <c>200</c> and <c>202</c>, which the contract allows; otherwise <see langword="true"/>.</returns>
    public static bool TryGetStartFailure(HttpStatusCode status, [NotNullWhen(true)] out TaskCallFailure? failure)
    {
        failure = status is HttpStatusCode.OK or HttpStatusCode.Accepted ? null : FromError(status, unknownExecution: false);
        return failure is not null;
    }

    /// <summary>Checks the status code of the answer to the status call.</summary>
    /// <param name="status">The status code of the response.</param>
    /// <param name="failure">The failure, when this method returns <see langword="true"/>; a <c>404</c> means the provider does not know the execution.</param>
    /// <returns><see langword="false"/> for <c>200</c>, which is the only success of the contract; otherwise <see langword="true"/>.</returns>
    public static bool TryGetStatusFailure(HttpStatusCode status, [NotNullWhen(true)] out TaskCallFailure? failure)
    {
        failure = status == HttpStatusCode.OK ? null : FromError(status, unknownExecution: true);
        return failure is not null;
    }

    /// <summary>
    /// Tells whether an exception of a call is a transient failure of the provider, which the executor retries at its next poll: a network error
    /// (<see cref="HttpRequestException"/>) or a timeout (<see cref="TimeoutRejectedException"/>, which the timeouts of the retry pipeline throw, or <see cref="TaskCanceledException"/>
    /// with a <see cref="TimeoutException"/> inside, which is what a plain <see cref="HttpClient"/> throws).
    /// Any other exception is not recognised: a cancellation the caller asked for, an unexpected cancellation or a bug must go on to the caller as they are.
    /// </summary>
    /// <param name="exception">What the call threw.</param>
    /// <param name="failure">The transient failure, when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> for a network error or a timeout; <see langword="false"/> for any other exception.</returns>
    public static bool TryGetTransientFailure(Exception exception, [NotNullWhen(true)] out TaskCallFailure? failure)
    {
        if (exception is HttpRequestException or TimeoutRejectedException or TaskCanceledException { InnerException: TimeoutException })
        {
            failure = new TaskCallFailure(TaskCallFailureKind.Transient, TaskCallFailure.UnavailableCode, "The provider could not be reached or did not answer in time.");
            return true;
        }

        failure = null;
        return false;
    }

    /// <summary>
    /// Tells whether an answer with this status is worth asking again: <c>408</c>, <c>429</c> and every <c>5xx</c>. This is the one rule for it: the classification of a failure
    /// and the retries of the pipeline (<see cref="TaskClientRegistration"/>) both use it.
    /// </summary>
    /// <param name="status">The status code of the response.</param>
    /// <returns><see langword="true"/> for a transient status.</returns>
    public static bool IsTransientStatus(HttpStatusCode status) => (int)status is 408 or 429 or (>= 500 and <= 599);

    /// <summary>Classifies a status code that is not a success.</summary>
    /// <param name="status">The status code of the response.</param>
    /// <param name="unknownExecution">Whether a <c>404</c> means that the provider does not know the execution (the status call), not that the URL is wrong.</param>
    /// <returns>The failure.</returns>
    private static TaskCallFailure FromError(HttpStatusCode status, bool unknownExecution)
    {
        var number = (int)status;
        var message = $"The provider answered with status {number}.";
        if (number == (int)HttpStatusCode.NotFound && unknownExecution)
        {
            return new TaskCallFailure(TaskCallFailureKind.NotFound, TaskCallFailure.NotFoundCode, "The provider does not know the execution.");
        }

        return IsTransientStatus(status)
            ? new TaskCallFailure(TaskCallFailureKind.Transient, TaskCallFailure.UnavailableCode, message)
            : new TaskCallFailure(TaskCallFailureKind.Permanent, TaskCallFailure.RejectedCode, message);
    }
}
