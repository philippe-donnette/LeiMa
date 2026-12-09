using LeiMa.Common;
using LeiMa.Runner.Application.TaskTypes;

namespace LeiMa.Runner.UnitTests;

/// <summary>A task provider for tests: it knows the given task types, or every type when created without any.</summary>
internal sealed class FakeTaskProvider : ITaskProvider
{
    private readonly HashSet<string>? _known;

    /// <summary>Initializes a new instance of the <see cref="FakeTaskProvider"/> class.</summary>
    /// <param name="known">The task types that exist, and no others.</param>
    public FakeTaskProvider(params string[] known) => _known = [.. known];

    /// <summary>Initializes a new instance of the <see cref="FakeTaskProvider"/> class that knows every task type.</summary>
    public FakeTaskProvider()
    {
    }

    /// <summary>Gets or sets the default timeout of every task type; one hour unless a test changes it.</summary>
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Gets the task types that were looked up, in order.</summary>
    public List<string> Lookups { get; } = [];

    /// <inheritdoc/>
    public ValueTask<Result<TaskTypeDefinition>> GetAsync(string taskType, CancellationToken cancellationToken)
    {
        Lookups.Add(taskType);
        Result<TaskTypeDefinition> result = _known is null || _known.Contains(taskType)
            ? new TaskTypeDefinition(
                taskType,
                new Uri("https://provider.example.com/tasks"),
                "https://provider.example.com/tasks/{executionId}",
                TimeSpan.FromSeconds(5),
                DefaultTimeout)
            : ITaskProvider.Unknown(taskType);
        return ValueTask.FromResult(result);
    }
}
