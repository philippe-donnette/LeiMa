using LeiMa.Common;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.Application.TaskTypes;

/// <summary>
/// The task types that are configured, checked and ready to use. <see cref="Create"/> refuses a wrong configuration with a message that
/// names the entry, so that the service can stop at startup instead of failing later when a task runs.
/// </summary>
public sealed class TaskTypeCatalog : ITaskProvider
{
    /// <summary>The configuration section the entries are read from; the messages name entries by their position in it.</summary>
    public const string ConfigurationPath = "Runner:TaskTypes";

    /// <summary>The error code for a task type entry that is wrong.</summary>
    public const string InvalidCode = "task_types.invalid";

    /// <summary>The polling interval, in seconds, of an entry that does not give one.</summary>
    public const int DefaultPollingIntervalSeconds = 5;

    /// <summary>The default timeout, in seconds, of an entry that does not give one (one hour), unless the maximum timeout is lower.</summary>
    public const int DefaultTimeoutSeconds = 3600;

    /// <summary>The definitions by task type name; the names are compared exactly, so <c>Provider.List</c> is another type than <c>provider.list</c>.</summary>
    private readonly Dictionary<string, TaskTypeDefinition> _definitions;

    /// <summary>Initializes a new instance of the <see cref="TaskTypeCatalog"/> class.</summary>
    /// <param name="definitions">The checked definitions, with unique names.</param>
    private TaskTypeCatalog(List<TaskTypeDefinition> definitions)
    {
        _definitions = definitions.ToDictionary(definition => definition.TaskType, StringComparer.Ordinal);
        Definitions = definitions;
    }

    /// <summary>Gets the definitions in the order they were configured.</summary>
    public IReadOnlyList<TaskTypeDefinition> Definitions { get; }

    /// <inheritdoc/>
    public ValueTask<Result<TaskTypeDefinition>> GetAsync(string taskType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskType);

        Result<TaskTypeDefinition> result = _definitions.TryGetValue(taskType, out var definition)
            ? definition
            : ITaskProvider.Unknown(taskType);
        return ValueTask.FromResult(result);
    }

    /// <summary>Checks the configured entries and builds the catalog from them.</summary>
    /// <param name="entries">The entries, as configured; none at all is valid and gives an empty catalog.</param>
    /// <param name="maxTimeout">The longest timeout a task may have (<c>Runner:Limits:MaxTaskTimeoutSeconds</c>); a default timeout can not exceed it.</param>
    /// <returns>The catalog, or a validation error with the code <see cref="InvalidCode"/> naming the first entry that is wrong.</returns>
    public static Result<TaskTypeCatalog> Create(IReadOnlyList<TaskTypeEntry> entries, TimeSpan maxTimeout)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var definitions = new List<TaskTypeDefinition>(entries.Count);
        var firstPosition = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < entries.Count; index++)
        {
            var built = Build(index, entries[index], maxTimeout);
            if (built.IsFailure)
            {
                return built.Error;
            }

            var definition = built.Value;
            if (!firstPosition.TryAdd(definition.TaskType, index))
            {
                return Invalid(index, definition.TaskType, $"the task type is already configured at {ConfigurationPath}:{firstPosition[definition.TaskType]}.");
            }

            definitions.Add(definition);
        }

        return new TaskTypeCatalog(definitions);
    }

    /// <summary>Checks one entry and builds its definition.</summary>
    /// <param name="index">The 0-based position of the entry in the configuration.</param>
    /// <param name="entry">The entry; <see langword="null"/> when the configuration holds an empty item.</param>
    /// <param name="maxTimeout">The longest timeout a task may have.</param>
    /// <returns>The definition, or the error for the first rule the entry breaks.</returns>
    private static Result<TaskTypeDefinition> Build(int index, TaskTypeEntry? entry, TimeSpan maxTimeout)
    {
        if (entry is null)
        {
            return Invalid(index, null, "the entry is empty.");
        }

        var type = entry.Type;
        if (string.IsNullOrWhiteSpace(type))
        {
            return Invalid(index, null, "Type is required.");
        }

        if (type != type.Trim())
        {
            return Invalid(index, type, "Type must not start or end with spaces.");
        }

        if (type.Length > Job.TaskTypeMaxLength)
        {
            return Invalid(index, null, $"Type can have at most {Job.TaskTypeMaxLength} characters.");
        }

        var action = ParseHttpUrl(entry.ActionUrl, nameof(entry.ActionUrl));
        if (action.IsFailure)
        {
            return Invalid(index, type, action.Error.Message);
        }

        var statusTemplate = entry.StatusUrl?.Trim();
        var statusProblem = CheckStatusUrl(statusTemplate);
        if (statusProblem is not null)
        {
            return Invalid(index, type, statusProblem);
        }

        var polling = entry.PollingIntervalSeconds ?? DefaultPollingIntervalSeconds;
        if (polling < 1)
        {
            return Invalid(index, type, "PollingIntervalSeconds must be at least 1.");
        }

        var timeout = entry.DefaultTimeoutSeconds is { } seconds
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.FromSeconds(Math.Min(DefaultTimeoutSeconds, maxTimeout.TotalSeconds));
        if (timeout <= TimeSpan.Zero || timeout > maxTimeout)
        {
            return Invalid(index, type, $"DefaultTimeoutSeconds must be from 1 to {maxTimeout.TotalSeconds:0} (the maximum task timeout).");
        }

        return new TaskTypeDefinition(type, action.Value, statusTemplate!, TimeSpan.FromSeconds(polling), timeout);
    }

    /// <summary>Checks that a text is an absolute http or https URL without credentials in it.</summary>
    /// <param name="text">The configured text.</param>
    /// <param name="name">The name of the setting, for the message.</param>
    /// <returns>The URL, or an error whose message says what is wrong.</returns>
    private static Result<Uri> ParseHttpUrl(string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Error.Validation(InvalidCode, $"{name} is required.");
        }

        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            return Error.Validation(InvalidCode, $"{name} must be an absolute http or https URL.");
        }

        if (url.UserInfo.Length > 0)
        {
            return Error.Validation(InvalidCode, $"{name} must not contain credentials; tokens are added by the Runner.");
        }

        return url;
    }

    /// <summary>Checks the status URL template: an http or https URL, without credentials, that has a place for the execution id.</summary>
    /// <param name="template">The configured template, trimmed.</param>
    /// <returns>What is wrong, or <see langword="null"/> if the template is fine.</returns>
    private static string? CheckStatusUrl(string? template)
    {
        if (string.IsNullOrEmpty(template))
        {
            return "StatusUrl is required.";
        }

        if (!template.Contains(TaskTypeDefinition.ExecutionIdPlaceholder, StringComparison.Ordinal))
        {
            return $"StatusUrl must contain {TaskTypeDefinition.ExecutionIdPlaceholder}.";
        }

        var sample = ParseHttpUrl(template.Replace(TaskTypeDefinition.ExecutionIdPlaceholder, "x", StringComparison.Ordinal), nameof(TaskTypeEntry.StatusUrl));
        return sample.IsFailure ? sample.Error.Message : null;
    }

    /// <summary>Builds the error for a wrong entry; the message names its position in the configuration and, when there is one, its type.</summary>
    /// <param name="index">The 0-based position of the entry.</param>
    /// <param name="type">The type of the entry, or <see langword="null"/> if it has none.</param>
    /// <param name="problem">What is wrong, without the entry name.</param>
    /// <returns>The validation error.</returns>
    private static Error Invalid(int index, string? type, string problem) =>
        Error.Validation(InvalidCode, type is null ? $"{ConfigurationPath}:{index}: {problem}" : $"{ConfigurationPath}:{index} ('{type}'): {problem}");
}
