using System.Text.Json;
using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.UnitTests;

/// <summary>A provider task client for tests: it records the calls and gives the results the test sets.</summary>
internal sealed class FakeTaskClient : ITaskClient
{
    /// <summary>Gets the start calls received, in order.</summary>
    public List<StartTaskRequest> StartRequests { get; } = [];

    /// <summary>Gets the status calls received, in order.</summary>
    public List<TaskStatusRequest> StatusRequests { get; } = [];

    /// <summary>Gets the token of the last start call.</summary>
    public CancellationToken LastStartToken { get; private set; }

    /// <summary>Gets or sets the result every start call gives.</summary>
    public TaskCallResult<string> StartResult { get; set; } = TaskCallResult<string>.Success("e-1");

    /// <summary>Gets the results the next status calls give, one per call, in order.</summary>
    public Queue<TaskCallResult<TaskStatusReport>> StatusResults { get; } = new();

    /// <summary>Gets or sets the result a status call gives when <see cref="StatusResults"/> is empty: success with an empty output, so that a task that is polled finishes.</summary>
    public TaskCallResult<TaskStatusReport> DefaultStatusResult { get; set; } =
        TaskCallResult<TaskStatusReport>.Success(TaskStatusReport.Succeeded(JsonDocument.Parse("{}").RootElement));

    /// <summary>Gets or sets what runs when a start call arrives, to look at the state of the executor at that moment.</summary>
    public Action<StartTaskRequest>? OnStart { get; set; }

    /// <inheritdoc/>
    public ValueTask<TaskCallResult<string>> StartAsync(StartTaskRequest request, CancellationToken cancellationToken)
    {
        StartRequests.Add(request);
        LastStartToken = cancellationToken;
        OnStart?.Invoke(request);
        return ValueTask.FromResult(StartResult);
    }

    /// <inheritdoc/>
    public ValueTask<TaskCallResult<TaskStatusReport>> GetStatusAsync(TaskStatusRequest request, CancellationToken cancellationToken)
    {
        StatusRequests.Add(request);
        return ValueTask.FromResult(StatusResults.Count > 0 ? StatusResults.Dequeue() : DefaultStatusResult);
    }
}
