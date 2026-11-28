using System.Text.Json;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>What a client sends to create a job. Every field may be missing or wrong: the domain validates it.</summary>
/// <param name="Name">The job name.</param>
/// <param name="Description">An optional description.</param>
/// <param name="Tasks">The tasks, in the order they must run; their positions are numbered 1 to n from this order.</param>
public sealed record CreateJobCommand(string? Name, string? Description, IReadOnlyList<CreateTaskCommand?>? Tasks);

/// <summary>What a client sends for one task of a new job.</summary>
/// <param name="TaskType">The kind of task, resolved to endpoints by the task provider.</param>
/// <param name="Parameters">The optional parameters: a JSON object whose string values may contain placeholders such as <c>{{tasks.1.output.id}}</c>. Left out, it means no parameters (stored as <c>{}</c>).</param>
/// <param name="TimeoutSeconds">The task timeout in seconds, or <see langword="null"/> to use the default of the task type.</param>
public sealed record CreateTaskCommand(string? TaskType, JsonElement Parameters, int? TimeoutSeconds = null);
