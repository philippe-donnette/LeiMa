using System.Net;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests how a failed call to a provider's task API is classified, which needs no database.</summary>
public class TaskApiFailuresTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Accepted)]
    public void ForStart_OkAndAccepted_AreNotFailures(HttpStatusCode status)
    {
        Assert.Null(TaskApiFailures.ForStart(status));
    }

    [Fact]
    public void ForStatus_Ok_IsNotAFailure()
    {
        Assert.Null(TaskApiFailures.ForStatus(HttpStatusCode.OK));
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    [InlineData(599)]
    public void BothCalls_RequestTimeoutTooManyRequestsAndServerErrors_AreTransient(int status)
    {
        foreach (var failure in new[] { TaskApiFailures.ForStart((HttpStatusCode)status), TaskApiFailures.ForStatus((HttpStatusCode)status) })
        {
            Assert.NotNull(failure);
            Assert.Equal(TaskCallFailureKind.Transient, failure.Kind);
            Assert.Equal(TaskCallFailure.UnavailableCode, failure.Code);
            Assert.Equal($"The provider answered with status {status}.", failure.Message);
        }
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(409)]
    [InlineData(422)]
    [InlineData(301)]
    [InlineData(600)]
    public void BothCalls_OtherStatusesThatAreNotASuccess_ArePermanent(int status)
    {
        foreach (var failure in new[] { TaskApiFailures.ForStart((HttpStatusCode)status), TaskApiFailures.ForStatus((HttpStatusCode)status) })
        {
            Assert.NotNull(failure);
            Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
            Assert.Equal(TaskCallFailure.RejectedCode, failure.Code);
        }
    }

    [Theory]
    [InlineData(201)]
    [InlineData(204)]
    public void ForStart_SuccessStatusesTheContractDoesNotAllow_ArePermanent(int status)
    {
        var failure = TaskApiFailures.ForStart((HttpStatusCode)status);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
    }

    [Fact]
    public void ForStatus_AcceptedIsNotInTheContractForTheStatusCall_SoItIsPermanent()
    {
        var failure = TaskApiFailures.ForStatus(HttpStatusCode.Accepted);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
    }

    [Fact]
    public void ForStatus_NotFound_MeansTheProviderDoesNotKnowTheExecution()
    {
        var failure = TaskApiFailures.ForStatus(HttpStatusCode.NotFound);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.NotFound, failure.Kind);
        Assert.Equal(TaskCallFailure.NotFoundCode, failure.Code);
    }

    [Fact]
    public void ForStart_NotFound_MeansTheActionUrlIsWrongSoItIsPermanent()
    {
        var failure = TaskApiFailures.ForStart(HttpStatusCode.NotFound);

        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Permanent, failure.Kind);
        Assert.Equal(TaskCallFailure.RejectedCode, failure.Code);
    }

    [Fact]
    public void TryFromException_NetworkError_IsTransientAndKeepsTheExceptionTextOut()
    {
        var found = TaskApiFailures.TryFromException(new HttpRequestException("connect to https://secret.example.com failed"), CancellationToken.None, out var failure);

        Assert.True(found);
        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Transient, failure.Kind);
        Assert.Equal(TaskCallFailure.UnavailableCode, failure.Code);
        Assert.DoesNotContain("secret", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryFromException_AttemptThatTimedOut_IsTransient()
    {
        var found = TaskApiFailures.TryFromException(new TaskCanceledException(), CancellationToken.None, out var failure);

        Assert.True(found);
        Assert.NotNull(failure);
        Assert.Equal(TaskCallFailureKind.Transient, failure.Kind);
    }

    [Fact]
    public void TryFromException_CancellationTheCallerAskedFor_IsNotAFailure()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var found = TaskApiFailures.TryFromException(new TaskCanceledException(), source.Token, out var failure);

        Assert.False(found);
        Assert.Null(failure);
    }

    [Fact]
    public void TryFromException_AnyOtherException_IsLeftToTheCaller()
    {
        var found = TaskApiFailures.TryFromException(new InvalidOperationException("a bug"), CancellationToken.None, out var failure);

        Assert.False(found);
        Assert.Null(failure);
    }
}
