namespace LeiMa.Runner.Domain;

/// <summary>The error codes the Runner itself gives to a failed task (ADR 0004); a failure the provider reports keeps the code the provider sent.</summary>
public static class TaskFailureCodes
{
    /// <summary>The task did not finish within its timeout.</summary>
    public const string TimedOut = "TimedOut";

    /// <summary>The provider does not know the execution any more (its status call gave 404).</summary>
    public const string ExecutionNotFound = "ExecutionNotFound";

    /// <summary>A placeholder in the parameters could not be resolved from the outputs of the earlier tasks.</summary>
    public const string ParameterResolutionFailed = "ParameterResolutionFailed";

    /// <summary>The provider reported success, but its output is larger than the Runner stores.</summary>
    public const string OutputTooLarge = "OutputTooLarge";

    /// <summary>The task failed, but no code was given for the reason.</summary>
    public const string Unknown = "Unknown";
}
