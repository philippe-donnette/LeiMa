using Microsoft.AspNetCore.Http.Metadata;

namespace LeiMa.Runner.Api;

/// <summary>
/// Endpoint metadata that limits the request body to a size read from configuration. It does what
/// <c>[RequestSizeLimit]</c> does, but the attribute only accepts a value fixed at compile time.
/// </summary>
/// <param name="MaxRequestBodySize">The largest body accepted, in bytes.</param>
internal sealed record RequestBodyLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;
