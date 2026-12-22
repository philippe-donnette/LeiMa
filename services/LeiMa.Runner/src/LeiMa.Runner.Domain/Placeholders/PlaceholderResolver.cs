using System.Text.Json;
using LeiMa.Common;

namespace LeiMa.Runner.Domain.Placeholders;

/// <summary>
/// Replaces the placeholders in task parameters with values from the outputs of earlier tasks (ADR 0004), at the time the task runs.
/// Failures have the code <see cref="TaskFailureCodes.ParameterResolutionFailed"/>. Their messages never contain a path or an output value,
/// because both can hold sensitive data.
/// </summary>
public static class PlaceholderResolver
{
    /// <summary>Follows the path of a reference into a task output.</summary>
    /// <param name="output">The output of the referenced task.</param>
    /// <param name="path">The steps from the output to the value.</param>
    /// <returns>
    /// The value, with its JSON type (it can be <c>null</c>); or a failure when a property or an index does not exist,
    /// or a step does not fit the kind of value it is applied to.
    /// </returns>
    public static Result<JsonElement> ReadValue(JsonElement output, IReadOnlyList<PathStep> path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var current = output;
        foreach (var step in path)
        {
            switch (step)
            {
                case PropertyStep property:
                    if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(property.Name, out var value))
                    {
                        return Failed("The output has no property that the placeholder refers to.");
                    }

                    current = value;
                    break;
                case IndexStep index:
                    if (current.ValueKind != JsonValueKind.Array || index.Index >= current.GetArrayLength())
                    {
                        return Failed("The output has no list element that the placeholder refers to.");
                    }

                    current = current[index.Index];
                    break;
                default:
                    throw new InvalidOperationException($"Unknown path step {step.GetType().Name}.");
            }
        }

        return current;
    }

    /// <summary>Creates the failure of a placeholder that cannot be resolved.</summary>
    /// <param name="message">What is wrong, without a path or a value.</param>
    /// <returns>The error.</returns>
    private static Error Failed(string message) => Error.Validation(TaskFailureCodes.ParameterResolutionFailed, message);
}
