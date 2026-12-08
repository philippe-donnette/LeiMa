using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Tokens;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests the development token provider, which needs no database.</summary>
public class NoTokenProviderTests
{
    [Fact]
    public async Task GetTokenAsync_GivesNoTokenSoCallsGoWithoutAnAuthorizationHeader()
    {
        ITokenProvider provider = new NoTokenProvider();

        var token = await provider.GetTokenAsync(CancellationToken.None);

        Assert.Null(token);
    }
}
