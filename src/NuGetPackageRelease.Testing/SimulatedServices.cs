using System.Net;
using System.Text;

namespace NuGetPackageRelease.Testing;

/// <summary>
/// Sends nuget.org, GitHub, and GitHub Actions token requests to simulations. It refuses every other host, so a test never reaches a real service.
/// </summary>
/// <param name="feed">The simulated nuget.org.</param>
/// <param name="gitHub">The simulated GitHub.</param>
public sealed class SimulatedServices(SimulatedNuGetFeed feed, SimulatedGitHub gitHub) : HttpMessageHandler
{
    /// <summary>
    /// The URL that GitHub Actions gives for OpenID Connect token requests. Set <c>ACTIONS_ID_TOKEN_REQUEST_URL</c> to it to simulate trusted publishing.
    /// </summary>
    public static Uri TokenRequestUrl { get; } = new("https://token.example.com/token");

    /// <summary>
    /// The simulated nuget.org.
    /// </summary>
    public SimulatedNuGetFeed Feed { get; } = feed;

    /// <summary>
    /// The simulated GitHub.
    /// </summary>
    public SimulatedGitHub GitHub { get; } = gitHub;

    /// <summary>
    /// The path, query, and authorization of each OpenID Connect token request.
    /// </summary>
    public List<string> TokenRequests { get; } = [];

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The request is for a host outside the simulations.</exception>
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var host = request.RequestUri!.Host;
        if (host == TokenRequestUrl.Host)
        {
            TokenRequests.Add($"{request.RequestUri.PathAndQuery} {request.Headers.Authorization}");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"value":"oidc-token"}""", Encoding.UTF8, "application/json") };
        }

        HttpMessageHandler target = host == SimulatedNuGetFeed.Source.Host ? Feed
            : host == SimulatedGitHub.Api.Host || host == SimulatedGitHub.Uploads.Host ? GitHub
            : throw new InvalidOperationException($"The simulated services do not answer {request.RequestUri.GetLeftPart(UriPartial.Authority)}.");
        using var invoker = new HttpMessageInvoker(target, disposeHandler: false);
        return invoker.Send(request, cancellationToken);
    }

    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));
}
