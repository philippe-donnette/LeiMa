using System.Net;
using System.Text;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>What the stub handler received: the method, the URL, the headers, the content type and the body of a request.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Uri">The URL.</param>
/// <param name="Headers">The request headers, by name ignoring case.</param>
/// <param name="ContentType">The media type of the body, or <see langword="null"/> without a body.</param>
/// <param name="Body">The body, or <see langword="null"/> without one.</param>
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? ContentType, string? Body);

/// <summary>An HTTP handler for tests: it records every request and answers as the test says.</summary>
internal sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

    /// <summary>Initializes a new instance of the <see cref="StubHttpHandler"/> class that answers with a function.</summary>
    /// <param name="respond">Makes the answer, or throws, for a request.</param>
    public StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) => _respond = respond;

    /// <summary>Gets the requests received, in order.</summary>
    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Creates a handler that always answers with the same status and JSON body.</summary>
    /// <param name="status">The status code.</param>
    /// <param name="body">The JSON body, or <see langword="null"/> for none.</param>
    /// <returns>The handler.</returns>
    public static StubHttpHandler Answering(HttpStatusCode status, string? body = null) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body ?? string.Empty, Encoding.UTF8, "application/json") }));

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, headers, request.Content?.Headers.ContentType?.MediaType, body));
        return await _respond(request, cancellationToken);
    }
}
