using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace NuGetPackageRelease;

/// <summary>
/// What happened to a pushed package.
/// </summary>
public enum PushOutcome
{
    /// <summary>
    /// The feed accepted the package.
    /// </summary>
    Published,

    /// <summary>
    /// The feed already has this version, and kept it.
    /// </summary>
    AlreadyExists,
}

/// <summary>
/// Talks to nuget.org, or to a feed with the same API: pushes packages, reads published versions, and exchanges trusted publishing tokens.
/// </summary>
/// <param name="http">The HTTP client.</param>
/// <param name="source">The push source, such as <c>https://www.nuget.org/</c>.</param>
/// <param name="flatContainer">The flat container, such as <c>https://api.nuget.org/v3-flatcontainer/</c>.</param>
public sealed class NuGetClient(HttpClient http, Uri source, Uri flatContainer)
{
    /// <summary>
    /// The nuget.org push source.
    /// </summary>
    public static Uri NuGetOrgSource { get; } = new("https://www.nuget.org/");

    /// <summary>
    /// The nuget.org flat container.
    /// </summary>
    public static Uri NuGetOrgFlatContainer { get; } = new("https://api.nuget.org/v3-flatcontainer/");

    /// <summary>
    /// The audience nuget.org expects in GitHub OpenID Connect tokens.
    /// </summary>
    public const string Audience = "https://www.nuget.org";

    private const string UserAgent = "nuget-package-release";

    /// <summary>
    /// The push source.
    /// </summary>
    public Uri Source { get; } = WithSlash(source);

    /// <summary>
    /// The flat container.
    /// </summary>
    public Uri FlatContainer { get; } = WithSlash(flatContainer);

    /// <summary>
    /// Lists the versions the flat container serves for a package.
    /// </summary>
    /// <param name="id">The package ID.</param>
    /// <returns>The versions in lowercase, empty for an unknown package.</returns>
    /// <exception cref="ReleaseException">The feed failed or answered with something else.</exception>
    public IReadOnlyList<string> Versions(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var url = new Uri(FlatContainer, $"{Uri.EscapeDataString(id.ToLowerInvariant())}/index.json");
        using var response = Send(new HttpRequestMessage(HttpMethod.Get, url));
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        if (!response.IsSuccessStatusCode)
        {
            throw Failed(response, url);
        }

        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        try
        {
            using var document = JsonDocument.Parse(body);
            return [.. document.RootElement.GetProperty("versions").EnumerateArray().Select(version => version.GetString()!.ToLowerInvariant())];
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ReleaseException($"{url} did not return a list of versions.", exception);
        }
    }

    /// <summary>
    /// Downloads a published package.
    /// </summary>
    /// <param name="id">The package ID.</param>
    /// <param name="version">The version.</param>
    /// <param name="path">Where to write the package.</param>
    /// <returns>Whether the feed serves the package.</returns>
    /// <exception cref="ReleaseException">The feed failed.</exception>
    public bool Download(string id, string version, string path)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(version);
        var lower = (Id: Uri.EscapeDataString(id.ToLowerInvariant()), Version: Uri.EscapeDataString(version.ToLowerInvariant()));
        var url = new Uri(FlatContainer, $"{lower.Id}/{lower.Version}/{lower.Id}.{lower.Version}.nupkg");
        using var response = Send(new HttpRequestMessage(HttpMethod.Get, url));
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw Failed(response, url);
        }

        using var file = File.Create(path);
        response.Content.ReadAsStream().CopyTo(file);
        return true;
    }

    /// <summary>
    /// Pushes a package or symbol package. Never retries, because a push may have succeeded even when the response was lost.
    /// </summary>
    /// <param name="package">The package.</param>
    /// <param name="apiKey">The API key.</param>
    /// <returns>Whether the feed published the package or already had it.</returns>
    /// <exception cref="ReleaseException">The feed refused the package.</exception>
    public PushOutcome Push(PackageFile package, string apiKey)
    {
        ArgumentNullException.ThrowIfNull(package);
        var url = new Uri(Source, package.IsSymbols ? "api/v2/symbolpackage" : "api/v2/package");
        using var content = new MultipartFormDataContent();
        var file = new StreamContent(File.OpenRead(package.Path));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "package", package.FileName);
        using var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = content };
        request.Headers.Add("X-NuGet-ApiKey", apiKey);
        request.Headers.Add("X-NuGet-Client-Version", "4.1.0");
        using var response = Send(request);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return PushOutcome.AlreadyExists;
        }

        if (!response.IsSuccessStatusCode)
        {
            var hint = response.StatusCode == HttpStatusCode.Forbidden ? " Check that the API key or trusted publishing policy covers this package." : string.Empty;
            throw new ReleaseException($"Pushing {package.FileName} to {url} failed with {Status(response)}.{hint}{Body(response)}");
        }

        return PushOutcome.Published;
    }

    /// <summary>
    /// Exchanges a GitHub OpenID Connect token for a short-lived nuget.org API key.
    /// </summary>
    /// <param name="username">The nuget.org user who created the trusted publishing policy.</param>
    /// <param name="token">The OpenID Connect token.</param>
    /// <returns>The API key.</returns>
    /// <exception cref="ReleaseException">The exchange failed.</exception>
    public string ExchangeToken(string username, string token)
    {
        var url = new Uri(Source, "api/v2/token");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["username"] = username, ["tokenType"] = "ApiKey" }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = Send(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReleaseException($"Exchanging the GitHub token at {url} failed with {Status(response)}. Use the nuget.org username that created the trusted publishing policy.{Body(response)}");
        }

        return Property(response, url, "apiKey");
    }

    /// <summary>
    /// Requests a GitHub Actions OpenID Connect token for nuget.org.
    /// </summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="requestUrl">The value of <c>ACTIONS_ID_TOKEN_REQUEST_URL</c>.</param>
    /// <param name="requestToken">The value of <c>ACTIONS_ID_TOKEN_REQUEST_TOKEN</c>.</param>
    /// <param name="audience">The audience, <see cref="Audience"/> for nuget.org.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ReleaseException">The token is not available.</exception>
    public static string RequestGitHubToken(HttpClient http, string? requestUrl, string? requestToken, string audience = Audience)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (string.IsNullOrEmpty(requestUrl) || string.IsNullOrEmpty(requestToken))
        {
            throw new ReleaseException("Trusted publishing needs a GitHub OpenID Connect token. Give the release job the id-token: write permission, or set NUGET_API_KEY.");
        }

        var url = new Uri($"{requestUrl}&audience={Uri.EscapeDataString(audience)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", requestToken);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = http.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReleaseException($"Requesting a GitHub OpenID Connect token failed with {Status(response)}.");
        }

        return Property(response, new Uri(url.GetLeftPart(UriPartial.Path)), "value");
    }

    /// <summary>
    /// Waits until the flat container serves a version, a bounded number of times.
    /// </summary>
    /// <param name="id">The package ID.</param>
    /// <param name="version">The version.</param>
    /// <param name="attempts">How many times to look.</param>
    /// <param name="delay">How long to wait between looks.</param>
    /// <param name="sleep">Waits, replaced in tests.</param>
    /// <returns>Whether the version became visible.</returns>
    public bool WaitForVersion(string id, string version, int attempts, TimeSpan delay, Action<TimeSpan>? sleep = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            if (Versions(id).Contains(version.ToLowerInvariant()))
            {
                return true;
            }

            if (attempt < attempts)
            {
                (sleep ?? Thread.Sleep)(delay);
            }
        }

        return false;
    }

    private HttpResponseMessage Send(HttpRequestMessage request)
    {
        request.Headers.UserAgent.ParseAdd(UserAgent);
        try
        {
            return http.Send(request);
        }
        catch (HttpRequestException exception)
        {
            throw new ReleaseException($"{request.Method} {request.RequestUri} failed: {exception.Message}", exception);
        }
    }

    private static ReleaseException Failed(HttpResponseMessage response, Uri url) => new($"{url} failed with {Status(response)}.");

    private static string Property(HttpResponseMessage response, Uri url, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var value = document.RootElement.GetProperty(name).GetString();
            return string.IsNullOrEmpty(value) ? throw new KeyNotFoundException() : value;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ReleaseException($"{url} did not return \"{name}\".", exception);
        }
    }

    private static string Status(HttpResponseMessage response) => $"{(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();

    private static string Body(HttpResponseMessage response)
    {
        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult().Trim();
        return body.Length > 0 ? $"\n{body}" : string.Empty;
    }

    private static Uri WithSlash(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.AbsoluteUri.EndsWith('/') ? uri : new Uri($"{uri.AbsoluteUri}/");
    }
}
