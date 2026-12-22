using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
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
    /// <summary>How a value that is not a string is written into text: compact, without escaping characters a provider can read as they are.</summary>
    private static readonly JsonSerializerOptions EmbeddedJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Resolves the placeholders in every string of the parameters of a task, at any depth of objects and lists.</summary>
    /// <param name="parameters">The parameters as stored.</param>
    /// <param name="outputOf">Gives the output of the task at a position, or <see langword="null"/> when that task has no output.</param>
    /// <returns>
    /// A copy of the parameters with the placeholders replaced; property names and values that are not strings are unchanged.
    /// The first placeholder that cannot be resolved is the failure, as is a result nested deeper than JSON allows here (64 levels).
    /// </returns>
    public static Result<JsonElement> Resolve(JsonElement parameters, Func<int, JsonElement?> outputOf)
    {
        ArgumentNullException.ThrowIfNull(outputOf);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            if (Write(writer, parameters, outputOf) is { } error)
            {
                return error;
            }
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Outputs put into the parameters can add up to more levels than a request may have.
            return Failed("The resolved parameters are nested too deeply.");
        }
    }

    /// <summary>Resolves the placeholders of one parameter string.</summary>
    /// <param name="text">The parameter string.</param>
    /// <param name="outputOf">Gives the output of the task at a position, or <see langword="null"/> when that task has no output.</param>
    /// <returns>
    /// When the whole string is one placeholder, the referenced value with its JSON type. Otherwise a string, with each value inserted as text:
    /// a string as it is, any other value as compact JSON. A failure when a placeholder cannot be resolved.
    /// </returns>
    public static Result<JsonElement> ResolveText(string text, Func<int, JsonElement?> outputOf)
    {
        ArgumentNullException.ThrowIfNull(outputOf);

        var parsed = PlaceholderParser.Parse(text);
        if (parsed.IsFailure)
        {
            // The parser quotes the text in its message, which must not be repeated here.
            return Failed("A placeholder is not well formed.");
        }

        if (parsed.Value is [ReferencePart whole])
        {
            return ReadReference(whole, outputOf);
        }

        var result = new StringBuilder();
        foreach (var part in parsed.Value)
        {
            if (part is LiteralPart literal)
            {
                result.Append(literal.Text);
                continue;
            }

            var value = ReadReference((ReferencePart)part, outputOf);
            if (value.IsFailure)
            {
                return value.Error;
            }

            result.Append(value.Value.ValueKind == JsonValueKind.String ? value.Value.GetString() : JsonSerializer.Serialize(value.Value, EmbeddedJson));
        }

        return JsonSerializer.SerializeToElement(result.ToString());
    }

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

    /// <summary>Writes a value of the parameters, with the placeholders of its strings replaced.</summary>
    /// <param name="writer">Where the value is written.</param>
    /// <param name="value">The value.</param>
    /// <param name="outputOf">Gives the output of the task at a position, or <see langword="null"/> when that task has no output.</param>
    /// <returns>The first error found, or <see langword="null"/> if the value was written.</returns>
    private static Error? Write(Utf8JsonWriter writer, JsonElement value, Func<int, JsonElement?> outputOf)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var resolved = ResolveText(value.GetString()!, outputOf);
                if (resolved.IsFailure)
                {
                    return resolved.Error;
                }

                resolved.Value.WriteTo(writer);
                return null;
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (Write(writer, property.Value, outputOf) is { } error)
                    {
                        return error;
                    }
                }

                writer.WriteEndObject();
                return null;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    if (Write(writer, item, outputOf) is { } error)
                    {
                        return error;
                    }
                }

                writer.WriteEndArray();
                return null;
            default:
                value.WriteTo(writer);
                return null;
        }
    }

    /// <summary>Reads the value one reference points at.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="outputOf">Gives the output of the task at a position, or <see langword="null"/> when that task has no output.</param>
    /// <returns>The value, or a failure when the task has no output or the path does not exist in it.</returns>
    private static Result<JsonElement> ReadReference(ReferencePart reference, Func<int, JsonElement?> outputOf) =>
        outputOf(reference.TaskPosition) is { } output
            ? ReadValue(output, reference.Path)
            : Failed($"A placeholder refers to task {reference.TaskPosition}, which has no output.");

    /// <summary>Creates the failure of a placeholder that cannot be resolved.</summary>
    /// <param name="message">What is wrong, without a path or a value.</param>
    /// <returns>The error.</returns>
    private static Error Failed(string message) => Error.Validation(TaskFailureCodes.ParameterResolutionFailed, message);
}
