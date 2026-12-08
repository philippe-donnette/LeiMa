using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.UnitTests;

/// <summary>A provider task client for tests: it records the calls and gives the results the test sets.</summary>
internal sealed class FakeTaskClient : ITaskClient
{
    /// <summary>Gets the start calls received, in order.</summary>
    public List<StartTaskRequest> StartRequests { get; } = [];

    /// <summary>Gets or sets the token of the last start call.</summary>
    public CancellationToken LastStartToken { get; private set; }

    /// <summary>Gets or sets the result every start call gives.</summary>
    public TaskCallResult<string> StartResult { get; set; } = TaskCallResult<string>.Success("e-1");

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
    public ValueTask<TaskCallResult<TaskStatusReport>> GetStatusAsync(TaskStatusRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(TaskCallResult<TaskStatusReport>.Success(TaskStatusReport.Running()));
}
