using System.Text.Json;
using LeiMa.Runner.Domain;
using LeiMa.Runner.Domain.Placeholders;

namespace LeiMa.Runner.UnitTests;

public class PlaceholderResolverTests
{
    private static readonly JsonElement Output = JsonDocument.Parse(
        """{"total":2,"none":null,"items":[{"id":"c-101"},{"id":"c-102"}]}""").RootElement;

    private static IReadOnlyList<PathStep> Path(string path) =>
        ((ReferencePart)PlaceholderParser.Parse($"{{{{tasks.1.output.{path}}}}}").Value[0]).Path;

    [Theory]
    [InlineData("total", "2")]
    [InlineData("none", "null")]
    [InlineData("items[1].id", "\"c-102\"")]
    [InlineData("items[0]", """{"id":"c-101"}""")]
    public void ReadValue_ExistingPath_GivesTheValueWithItsType(string path, string expected)
    {
        var result = PlaceholderResolver.ReadValue(Output, Path(path));

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value.GetRawText());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("Total")]
    [InlineData("items[2]")]
    [InlineData("items.id")]
    [InlineData("total[0]")]
    [InlineData("none.id")]
    public void ReadValue_PathThatDoesNotExist_FailsWithoutNamingThePathOrTheOutput(string path)
    {
        var result = PlaceholderResolver.ReadValue(Output, Path(path));

        Assert.True(result.IsFailure);
        Assert.Equal(TaskFailureCodes.ParameterResolutionFailed, result.Error.Code);
        Assert.DoesNotContain(path, result.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("c-10", result.Error.Message, StringComparison.Ordinal);
    }
}
