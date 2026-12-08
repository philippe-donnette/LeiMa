using LeiMa.Runner.Application.TaskExecution;

namespace LeiMa.Runner.Infrastructure.Tokens;

/// <summary>The development <see cref="ITokenProvider"/>: gives no token, so calls to providers are sent without an <c>Authorization</c> header. LeiMa.Identity.Api replaces it (story #47).</summary>
public sealed class NoTokenProvider : ITokenProvider
{
    /// <inheritdoc/>
    public ValueTask<string?> GetTokenAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
}
