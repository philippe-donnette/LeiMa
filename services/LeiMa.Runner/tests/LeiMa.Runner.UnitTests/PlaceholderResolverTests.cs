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

    private static JsonElement? OutputOf(int position) => position == 1 ? Output : null;

    [Theory]
    [InlineData("{{tasks.1.output.total}}", "2")]
    [InlineData("{{tasks.1.output.none}}", "null")]
    [InlineData("{{tasks.1.output.items[0]}}", """{"id":"c-101"}""")]
    [InlineData("{{tasks.1.output.items[0].id}}", "\"c-101\"")]
    public void ResolveText_OnlyAPlaceholder_GivesTheValueWithItsType(string text, string expected)
    {
        var result = PlaceholderResolver.ResolveText(text, OutputOf);

        Assert.Equal(expected, result.Value.GetRawText());
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("plain text", "plain text")]
    [InlineData(@"\{{tasks.1.output.total}}", "{{tasks.1.output.total}}")]
    [InlineData("id {{tasks.1.output.items[0].id}}!", "id c-101!")]
    [InlineData("{{tasks.1.output.total}} of {{tasks.1.output.total}}", "2 of 2")]
    [InlineData("none: {{tasks.1.output.none}}", "none: null")]
    [InlineData("first: {{tasks.1.output.items[0]}}", """first: {"id":"c-101"}""")]
    public void ResolveText_TextAroundOrWithoutPlaceholders_GivesAString(string text, string expected)
    {
        var result = PlaceholderResolver.ResolveText(text, OutputOf);

        Assert.Equal(expected, result.Value.GetString());
    }

    [Fact]
    public void ResolveText_EmbeddedObject_KeepsCharactersAsTheyAre()
    {
        var output = JsonDocument.Parse("""{"company":{"name":"Müller & <Söhne>"}}""").RootElement;

        var result = PlaceholderResolver.ResolveText("c={{tasks.1.output.company}}", _ => output);

        Assert.Equal("""c={"name":"Müller & <Söhne>"}""", result.Value.GetString());
    }

    [Theory]
    [InlineData("{{tasks.2.output.id}}", "task 2")]
    [InlineData("id {{tasks.2.output.id}}", "task 2")]
    [InlineData("{{tasks.1.output.total}} {{tasks.1.output.secret}}", "no property")]
    [InlineData("{{secret", "not well formed")]
    public void ResolveText_ThatCannotBeResolved_FailsWithoutQuotingTheText(string text, string expectedInMessage)
    {
        var result = PlaceholderResolver.ResolveText(text, OutputOf);

        Assert.True(result.IsFailure);
        Assert.Equal(TaskFailureCodes.ParameterResolutionFailed, result.Error.Code);
        Assert.Contains(expectedInMessage, result.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.Error.Message, StringComparison.Ordinal);
    }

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
