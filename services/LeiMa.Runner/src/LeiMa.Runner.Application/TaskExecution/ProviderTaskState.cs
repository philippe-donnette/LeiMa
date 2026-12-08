namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>The state of an execution, as the provider's status endpoint reports it (ADR 0004).</summary>
public enum ProviderTaskState
{
    /// <summary>The execution is not finished; poll again.</summary>
    Running = 0,

    /// <summary>The execution finished and has an output.</summary>
    Succeeded,

    /// <summary>The execution finished with an error.</summary>
    Failed,
}
