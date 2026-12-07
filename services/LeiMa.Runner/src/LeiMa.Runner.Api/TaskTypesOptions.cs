using LeiMa.Common;
using LeiMa.Runner.Application.TaskTypes;
using Microsoft.Extensions.Options;

namespace LeiMa.Runner.Api;

/// <summary>
/// The task types a provider runs, read from the <c>Runner:TaskTypes</c> configuration list. The list is written as a list of objects
/// so that it can also be set through environment variables (<c>Runner__TaskTypes__0__Type</c>).
/// </summary>
public sealed class TaskTypesOptions
{
    /// <summary>The configuration section whose <see cref="TaskTypes"/> child holds the entries.</summary>
    public const string SectionName = "Runner";

    /// <summary>Gets or sets the configured entries, in order; none is valid and means that no task type is known.</summary>
    public List<TaskTypeEntry?> TaskTypes { get; set; } = [];

    /// <summary>Checks the entries and builds the catalog of task types from them.</summary>
    /// <param name="maxTimeout">The longest timeout a task may have; a default timeout can not exceed it.</param>
    /// <returns>The catalog, or an error that names the first wrong entry.</returns>
    public Result<TaskTypeCatalog> ToCatalog(TimeSpan maxTimeout) => TaskTypeCatalog.Create(TaskTypes!, maxTimeout);

    /// <summary>Stops the service at startup when an entry is wrong, with a message that names the entry.</summary>
    /// <param name="limits">The job limits, for the longest allowed timeout.</param>
    internal sealed class Validator(IOptions<RunnerLimitsOptions> limits) : IValidateOptions<TaskTypesOptions>
    {
        /// <inheritdoc/>
        public ValidateOptionsResult Validate(string? name, TaskTypesOptions options)
        {
            var catalog = options.ToCatalog(TimeSpan.FromSeconds(limits.Value.MaxTaskTimeoutSeconds));
            return catalog.IsSuccess ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(catalog.Error.Message);
        }
    }
}
