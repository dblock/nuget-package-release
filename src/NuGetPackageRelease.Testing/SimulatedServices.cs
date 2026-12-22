using System.Net;
using System.Text;

namespace NuGetPackageRelease.Testing;

/// <summary>
/// Sends nuget.org, GitHub, and GitHub Actions token requests to simulations. It refuses every other host, so a test never reaches a real service.
/// </summary>
/// <param name="feed">The simulated nuget.org.</param>
/// <param name="gitHub">The simulated GitHub.</param>
public sealed class SimulatedServices(SimulatedRegistry feed, SimulatedReleaseHost gitHub) : HttpMessageHandler
{
    /// <summary>
    /// The URL that GitHub Actions gives for OpenID Connect token requests. Set <c>ACTIONS_ID_TOKEN_REQUEST_URL</c> to it to simulate trusted publishing.
    /// </summary>
    public static Uri TokenRequestUrl { get; } = new("https://token.example.com/token");

    /// <summary>
    /// The web server of the simulation, for <c>url</c> downloads.
    /// </summary>
    public static Uri Web { get; } = new("https://files.example.com/");

    /// <summary>
    /// The files that <see cref="Web"/> serves, by path, such as <c>/tools/tool.zip</c>.
    /// </summary>
    public Dictionary<string, byte[]> WebFiles { get; } = [];

    /// <summary>
    /// The redirects that <see cref="Web"/> answers, from a path to a relative or absolute URL, or to an empty string for a redirect without a location.
    /// </summary>
    public Dictionary<string, string> WebRedirects { get; } = [];

    /// <summary>
    /// The path of each request to <see cref="Web"/>, followed by <c>with a token</c> when it had an authorization header.
    /// </summary>
    public List<string> WebRequests { get; } = [];

    /// <summary>
    /// The simulated nuget.org.
    /// </summary>
    public SimulatedRegistry Feed { get; } = feed;

    /// <summary>
    /// The simulated GitHub.
    /// </summary>
    public SimulatedReleaseHost GitHub { get; } = gitHub;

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

        if (host == Web.Host)
        {
            var path = request.RequestUri.AbsolutePath;
            WebRequests.Add(path + (request.Headers.Authorization is null ? string.Empty : " with a token"));
            if (WebRedirects.TryGetValue(path, out var location))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = location.Length > 0 ? new Uri(location, UriKind.RelativeOrAbsolute) : null;
                return redirect;
            }

            return WebFiles.TryGetValue(path, out var bytes) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) } : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        HttpMessageHandler target = host == SimulatedRegistry.Source.Host ? Feed
            : host == SimulatedReleaseHost.Api.Host || host == SimulatedReleaseHost.Uploads.Host || host == SimulatedReleaseHost.Storage.Host ? GitHub
            : throw new InvalidOperationException($"The simulated services do not answer {request.RequestUri.GetLeftPart(UriPartial.Authority)}.");
        using var invoker = new HttpMessageInvoker(target, disposeHandler: false);
        return invoker.Send(request, cancellationToken);
    }

    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));
}
