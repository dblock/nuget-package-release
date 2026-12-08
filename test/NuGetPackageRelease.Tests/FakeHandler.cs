using System.Net;
using System.Text;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// A request that <see cref="FakeHandler"/> received.
/// </summary>
public sealed record Recorded(string Line, string? UserAgent, string? ApiKey, string? Authorization, string? Accept, string? ContentType, string Body);

/// <summary>
/// Answers HTTP requests in tests and records them, so clients never reach a real service.
/// </summary>
public sealed class FakeHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = request => new HttpResponseMessage(HttpStatusCode.NotFound);

    public List<Recorded> Requests { get; } = [];

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(new Recorded(
            $"{request.Method} {request.RequestUri!.AbsoluteUri}",
            request.Headers.UserAgent.ToString(),
            request.Headers.TryGetValues("X-NuGet-ApiKey", out var keys) ? keys.Single() : null,
            request.Headers.Authorization?.ToString(),
            request.Headers.Accept.ToString(),
            request.Content?.Headers.ContentType?.ToString(),
            request.Content is null ? string.Empty : Encoding.UTF8.GetString(request.Content.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult())));
        var response = Respond(request);
        response.RequestMessage = request;
        return response;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));
}
