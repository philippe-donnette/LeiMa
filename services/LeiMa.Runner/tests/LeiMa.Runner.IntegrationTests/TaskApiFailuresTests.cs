using System.Net;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests how a failed call to a provider's task API is classified, which needs no database.</summary>
public class TaskApiFailuresTests
{
    /// <summary>The statuses that are transient, written out as the rule says: 408, 429 and every 5xx.</summary>
    private static readonly int[] TransientStatuses = [408, 429, .. Enumerable.Range(500, 100)];

    private static TaskCallFailure?[] BothCalls(int status) =>
        [StartFailure((HttpStatusCode)status), StatusFailure((HttpStatusCode)status)];

    private static TaskCallFailure? StartFailure(HttpStatusCode status) =>
        TaskApiFailures.TryGetStartFailure(status, out var failure) ? failure : null;

    private static TaskCallFailure? StatusFailure(HttpStatusCode status) =>
        TaskApiFailures.TryGetStatusFailure(status, out var failure) ? failure : null;

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Accepted)]
    public void TryGetStartFailure_OkAndAccepted_AreNotFailures(HttpStatusCode status)
    {
        Assert.Null(StartFailure(status));
    }

    [Fact]
    public void TryGetStatusFailure_Ok_IsNotAFailure()
    {
        Assert.Null(StatusFailure(HttpStatusCode.OK));
    }

    [Fact]
    public void BothCalls_RequestTimeoutTooManyRequestsAndEveryServerError_AreTransient()
    {
        foreach (var status in TransientStatuses)
        {
            foreach (var failure in BothCalls(status))
            {
                Assert.True(
                    failure is { Kind: TaskCallFailureKind.Transient, Code: TaskCallFailure.UnavailableCode },
                    $"Status {status} should be a transient failure.");
                Assert.Equal($"The provider answered with status {status}.", failure.Message);
            }
        }
    }

    [Fact]
    public void BothCalls_EveryOtherStatusThatIsNotASuccess_IsPermanent()
    {
        // Everything from 1xx to 5xx that is not transient, not a success of one of the calls and not the 404 of the status call, plus numbers outside the HTTP range.
        var permanent = Enumerable.Range(100, 500)
            .Except(TransientStatuses)
            .Except([200, 202, 404])
            .Concat([0, 99, 600, 999]);

        foreach (var status in permanent)
        {
            foreach (var failure in BothCalls(status))
            {
                Assert.True(
                    failure is { Kind: TaskCallFailureKind.Permanent, Code: TaskCallFailure.RejectedCode },
                    $"Status {status} should be a permanent failure.");
            }
        }
    }

    [Theory]
    [InlineData(201)]
    [InlineData(204)]
    public void TryGetStartFailure_SuccessStatusesTheContractDoesNotAllow_ArePermanent(int status)
    {
        var failure = StartFailure((HttpStatusCode)status);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
    }

    [Fact]
    public void TryGetStatusFailure_AcceptedIsNotInTheContractForTheStatusCall_SoItIsPermanent()
    {
        var failure = StatusFailure(HttpStatusCode.Accepted);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
    }

    [Fact]
    public void TryGetStatusFailure_NotFound_MeansTheProviderDoesNotKnowTheExecution()
    {
        var failure = StatusFailure(HttpStatusCode.NotFound);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.NotFound, failure.Kind);
        Assert.Equal(TaskCallFailure.NotFoundCode, failure.Code);
    }

    [Fact]
    public void TryGetStartFailure_NotFound_MeansTheActionUrlIsWrongSoItIsPermanent()
    {
        var failure = StartFailure(HttpStatusCode.NotFound);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
        Assert.Equal(TaskCallFailure.RejectedCode, failure.Code);
    }

    [Fact]
    public void TryGetTransientFailure_NetworkError_IsTransientAndKeepsTheExceptionTextOut()
    {
        var found = TaskApiFailures.TryGetTransientFailure(new HttpRequestException("connect to https://secret.example.com failed"), out var failure);

        Assert.True(found);
        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Transient, failure.Kind);
        Assert.Equal(TaskCallFailure.UnavailableCode, failure.Code);
        Assert.DoesNotContain("secret", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryGetTransientFailure_TimeoutShapedLikeTheOneOfHttpClient_IsTransient()
    {
        var found = TaskApiFailures.TryGetTransientFailure(new TaskCanceledException("timed out", new TimeoutException()), out var failure);

        Assert.True(found);
        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Transient, failure.Kind);
    }

    [Fact]
    public async Task TryGetTransientFailure_RealHttpClientThatTimesOut_IsTransient()
    {
        using var client = new HttpClient(new NeverAnswersHandler()) { Timeout = TimeSpan.FromMilliseconds(50) };

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync(new Uri("https://provider.example.com/tasks/e-1")));

        Assert.True(TaskApiFailures.TryGetTransientFailure(thrown, out var failure));
        Assert.Equal(TaskCallFailureKind.Transient, failure.Kind);
    }

    [Fact]
    public void TryGetTransientFailure_CancellationWithoutATimeout_IsNotRecognised()
    {
        Assert.False(TaskApiFailures.TryGetTransientFailure(new TaskCanceledException(), out var failure));
        Assert.Null(failure);
        Assert.False(TaskApiFailures.TryGetTransientFailure(new OperationCanceledException(), out _));
    }

    [Fact]
    public void TryGetTransientFailure_AnyOtherException_IsLeftToTheCaller()
    {
        var found = TaskApiFailures.TryGetTransientFailure(new InvalidOperationException("a bug"), out var failure);

        Assert.False(found);
        Assert.Null(failure);
    }

    /// <summary>A handler that never answers, so that the timeout of the <see cref="HttpClient"/> is what ends the call.</summary>
    private sealed class NeverAnswersHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Waits forever on purpose: the test ends it, because HttpClient cancels this token when its own Timeout (50 ms in the test) is over.
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }
}
