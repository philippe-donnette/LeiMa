using System.Net;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests that a response is judged by its status code first and its body second, which needs no database.</summary>
public class TaskApiResponseReaderTests
{
    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Accepted)]
    public async Task ReadStartAsync_SuccessWithAnExecutionId_GivesTheId(HttpStatusCode status)
    {
        using var response = Response(status, """{ "executionId": "e-1" }""");

        var result = await TaskApiResponseReader.ReadStartAsync(response, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("e-1", result.Value);
    }

    [Fact]
    public async Task ReadStartAsync_SuccessWithAnInvalidBody_IsAnInvalidResponse()
    {
        using var response = Response(HttpStatusCode.OK, "not json");

        var result = await TaskApiResponseReader.ReadStartAsync(response, CancellationToken.None);

        Assert.Equal(TaskCallFailure.InvalidResponseCode, result.Failure?.Code);
    }

    [Fact]
    public async Task ReadStartAsync_ErrorStatus_IsClassifiedByItsStatusAndTheBodyIsIgnored()
    {
        using var response = Response(HttpStatusCode.ServiceUnavailable, """{ "executionId": "e-1" }""");

        var result = await TaskApiResponseReader.ReadStartAsync(response, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(TaskCallFailureKind.Transient, result.Failure?.Kind);
    }

    [Fact]
    public async Task ReadStatusAsync_Ok_GivesTheReport()
    {
        using var response = Response(HttpStatusCode.OK, """{ "status": "Running" }""");

        var result = await TaskApiResponseReader.ReadStatusAsync(response, CancellationToken.None);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task ReadStatusAsync_NotFound_MeansTheExecutionIsUnknown()
    {
        using var response = Response(HttpStatusCode.NotFound, "");

        var result = await TaskApiResponseReader.ReadStatusAsync(response, CancellationToken.None);

        Assert.Equal(TaskCallFailureKind.NotFound, result.Failure?.Kind);
    }

    [Fact]
    public async Task ReadStatusAsync_OkWithAnInvalidBody_IsAnInvalidResponse()
    {
        using var response = Response(HttpStatusCode.OK, """{ "status": "Done" }""");

        var result = await TaskApiResponseReader.ReadStatusAsync(response, CancellationToken.None);

        Assert.Equal(TaskCallFailure.InvalidResponseCode, result.Failure?.Code);
    }
}
