namespace LeiMa.Runner.Application.TaskExecution;

/// <summary>
/// Gives the bearer token the Runner sends to the providers' task APIs (ADR 0004). The Runner does not own credentials:
/// the real implementation gets and refreshes a JWT from LeiMa.Identity.Api (story #47); until then a development implementation gives no token.
/// </summary>
public interface ITokenProvider
{
    /// <summary>Gets the token to send as <c>Authorization: Bearer</c> with a call to a provider.</summary>
    /// <param name="cancellationToken">Cancels the request for the token.</param>
    /// <returns>The token, or <see langword="null"/> if calls are sent without an <c>Authorization</c> header.</returns>
    ValueTask<string?> GetTokenAsync(CancellationToken cancellationToken);
}
