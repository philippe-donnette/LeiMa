using LeiMa.Common;
using LeiMa.Runner.Application.TaskTypes;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the error <see cref="ITaskProvider"/> gives for a task type that is not configured.</summary>
public class TaskProviderErrorTests
{
    [Fact]
    public void Unknown_IsANotFoundErrorWithTheCodeAndNamesTheType()
    {
        var error = ITaskProvider.Unknown("provider.list");

        Assert.Equal("task.type_unknown", error.Code);
        Assert.Equal(ITaskProvider.UnknownTypeCode, error.Code);
        Assert.Equal(ErrorType.NotFound, error.Type);
        Assert.Equal("No task type 'provider.list' is configured.", error.Message);
    }

    [Fact]
    public void Unknown_TypeAtTheMaximumLength_IsShownInFull()
    {
        var taskType = new string('a', Job.TaskTypeMaxLength);

        var error = ITaskProvider.Unknown(taskType);

        Assert.Contains($"'{taskType}'", error.Message);
    }

    [Fact]
    public void Unknown_TypeLongerThanTheMaximum_IsCutSoTheMessageStaysShort()
    {
        var error = ITaskProvider.Unknown(new string('a', 5000));

        Assert.Contains($"'{new string('a', Job.TaskTypeMaxLength)}...'", error.Message);
        Assert.True(error.Message.Length < 200, "The message should not repeat a long value.");
    }

    [Fact]
    public void Unknown_EmptyType_StillBuildsAMessage()
    {
        var error = ITaskProvider.Unknown(string.Empty);

        Assert.Equal("No task type '' is configured.", error.Message);
    }
}
