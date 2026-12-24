using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The calls of the OCI distribution API that publishing an image needs, for one repository.
/// </summary>
internal interface IContainerRegistry
{
    /// <summary>
    /// Every tag of the repository, or none when the registry doesn't have the repository.
    /// </summary>
    IReadOnlyList<string> Tags();

    bool HasBlob(string digest);

    void PutBlob(ContainerContent blob);

    /// <summary>
    /// The digest of the manifest under a tag or a digest, or null when there is none.
    /// </summary>
    string? ManifestDigest(string reference);

    /// <summary>
    /// The bytes of the manifest under a tag or a digest, or null when there is none.
    /// </summary>
    byte[]? Manifest(string reference);

    void PutManifest(string reference, ContainerContent manifest);
}

/// <summary>
/// What a login asks for. A registry can refuse an anonymous push although it allows an anonymous pull.
/// </summary>
internal enum ContainerAccess
{
    /// <summary>
    /// Only to read, which a public repository allows without a login.
    /// </summary>
    Pull,

    /// <summary>
    /// To read and write.
    /// </summary>
    Push,
}

internal sealed class RegistryCredentials(string username, string token)
{
    public string Basic => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{token}"));

    public override string ToString() => "RegistryCredentials([REDACTED])";
}

/// <summary>
/// A repository of a registry over HTTPS. Credentials go only to the registry and to the HTTPS token service that it names, and no error has a URL or a secret.
/// </summary>
/// <param name="http">A client that does not follow redirects.</param>
/// <param name="origin">The registry, over HTTPS, or over HTTP on a loopback address for tests.</param>
/// <param name="repository">The repository.</param>
/// <param name="credentials">The login, or null to ask anonymously.</param>
/// <param name="access">What the login asks for.</param>
internal sealed partial class ContainerRegistry(HttpClient http, Uri origin, string repository, RegistryCredentials? credentials, ContainerAccess access) : IContainerRegistry
{
    private const int MaximumPages = 100;

    // Tag pages, tokens, and manifests are small, so a larger body is not read into memory.
    private const int MaximumBody = 4 * 1024 * 1024;

    private static readonly string[] Accept =
    [
        ContainerImage.ManifestType,
        ContainerImage.IndexType,
        "application/vnd.docker.distribution.manifest.v2+json",
        "application/vnd.docker.distribution.manifest.list.v2+json",
    ];

    private readonly Uri origin = Secure(origin, origin) ? origin : throw new ReleaseException("The container registry must use HTTPS.");

    private AuthenticationHeaderValue? authorization;

    public IReadOnlyList<string> Tags()
    {
        var tags = new List<string>();
        var url = Url("tags/list?n=1000");
        for (var page = 0; page < MaximumPages; page++)
        {
            using var response = Send(HttpMethod.Get, url);
            if (response.StatusCode == HttpStatusCode.NotFound && page == 0)
            {
                return [];
            }

            Expect(response, HttpStatusCode.OK, "tag listing");
            // A listing that npr can't read must not count as empty, or latest could move back.
            tags.AddRange(Body(response, "tag listing", root =>
                root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tags", out var listed) ? null
                : listed.ValueKind == JsonValueKind.Null ? []
                : listed.ValueKind == JsonValueKind.Array && listed.EnumerateArray().All(tag => tag.ValueKind == JsonValueKind.String) ? listed.EnumerateArray().Select(tag => tag.GetString()!).ToList()
                : null)
                ?? throw new ReleaseException("The registry returned a tag listing without a list of tags."));

            if (!response.Headers.TryGetValues("Link", out var links) || links.Select(link => NextLink().Match(link)).FirstOrDefault(match => match.Success) is not { } next)
            {
                return tags;
            }

            url = SameOrigin(next.Groups[1].Value);
        }

        throw new ReleaseException("The registry's tag list has too many pages.");
    }

    public bool HasBlob(string digest)
    {
        using var response = Send(HttpMethod.Head, Url($"blobs/{digest}"));
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        Expect(response, HttpStatusCode.OK, "blob lookup");
        return true;
    }

    public void PutBlob(ContainerContent blob)
    {
        Uri upload;
        using (var started = Send(HttpMethod.Post, Url("blobs/uploads/")))
        {
            Expect(started, HttpStatusCode.Accepted, "blob upload start");
            upload = SameOrigin(started.Headers.Location?.OriginalString ?? throw new ReleaseException("The registry started a blob upload without a location."));
        }

        // The location may have a query of its own, which the upload keeps.
        var url = new Uri($"{upload.GetLeftPart(UriPartial.Query)}{(upload.Query.Length > 0 ? '&' : '?')}digest={Uri.EscapeDataString(blob.Digest)}");
        using (var stored = Send(HttpMethod.Put, url, () => Content(blob.Bytes, "application/octet-stream")))
        {
            Expect(stored, HttpStatusCode.Created, "blob upload");
        }

        if (!HasBlob(blob.Digest))
        {
            throw new ReleaseException($"The registry doesn't hold the blob {blob.Digest} after its upload.");
        }
    }

    public string? ManifestDigest(string reference)
    {
        using var response = Send(HttpMethod.Head, Url($"manifests/{reference}"), accept: Accept);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        Expect(response, HttpStatusCode.OK, "manifest lookup");
        return Digest(response) ?? throw new ReleaseException("The registry reports no manifest digest.");
    }

    public byte[]? Manifest(string reference)
    {
        using var response = Send(HttpMethod.Get, Url($"manifests/{reference}"), accept: Accept);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        Expect(response, HttpStatusCode.OK, "manifest download");
        return Bytes(response, "manifest download");
    }

    public void PutManifest(string reference, ContainerContent manifest)
    {
        using var response = Send(HttpMethod.Put, Url($"manifests/{reference}"), () => Content(manifest.Bytes, manifest.MediaType));
        Expect(response, HttpStatusCode.Created, "manifest upload");
        if (Digest(response) is { } reported && reported != manifest.Digest)
        {
            throw new ReleaseException($"The registry stored {reference} as {reported}, not {manifest.Digest}.");
        }
    }

    // The registry controls this header, and it goes into errors, so it must be a digest.
    private static string? Digest(HttpResponseMessage response) =>
        !response.Headers.TryGetValues("Docker-Content-Digest", out var values) ? null
        : values.FirstOrDefault() is { } digest && DigestFormat().IsMatch(digest) ? digest
        : throw new ReleaseException("The registry reports a digest that is not a SHA-256 digest.");

    private static ByteArrayContent Content(byte[] bytes, string type)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return content;
    }

    private static void Expect(HttpResponseMessage response, HttpStatusCode status, string operation)
    {
        if (response.StatusCode != status)
        {
            throw new ReleaseException($"The registry {operation} failed with HTTP {(int)response.StatusCode}.");
        }
    }

    private static T Body<T>(HttpResponseMessage response, string operation, Func<JsonElement, T> read)
    {
        var bytes = Bytes(response, operation);
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return read(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new ReleaseException($"The registry {operation} did not return JSON.", exception);
        }
    }

    private static byte[] Bytes(HttpResponseMessage response, string operation)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            response.Content.LoadIntoBufferAsync(MaximumBody, timeout.Token).GetAwaiter().GetResult();
            return response.Content.ReadAsByteArrayAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new ReleaseException($"The registry {operation} response could not be read, or is over {MaximumBody} bytes.");
        }
    }

    // HTTP is for a test server on this machine only, and only for a registry that is there too.
    private static bool Secure(Uri url, Uri registry) =>
        url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback && registry.Scheme == Uri.UriSchemeHttp && registry.IsLoopback);

    private Uri Url(string path) => new(origin, $"/v2/{repository}/{path}");

    private Uri SameOrigin(string location)
    {
        return Uri.TryCreate(origin, location, out var url) && url.Scheme == origin.Scheme && url.Host == origin.Host && url.Port == origin.Port && url.UserInfo.Length == 0
            ? url
            : throw new ReleaseException("The registry returned a location on another origin.");
    }

    // A refused request logs in as the challenge asks, and is sent once more.
    private HttpResponseMessage Send(HttpMethod method, Uri url, Func<HttpContent>? content = null, IReadOnlyList<string>? accept = null)
    {
        var response = SendOnce(method, url, authorization, content, accept);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response;
        }

        using (response)
        {
            authorization = Authenticate(response);
        }

        return SendOnce(method, url, authorization, content, accept);
    }

    private HttpResponseMessage SendOnce(HttpMethod method, Uri url, AuthenticationHeaderValue? authorization, Func<HttpContent>? content, IReadOnlyList<string>? accept)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = authorization;
        request.Headers.UserAgent.ParseAdd($"npr/{NprCli.Version}");
        foreach (var type in accept ?? [])
        {
            request.Headers.Accept.ParseAdd(type);
        }

        request.Content = content?.Invoke();
        try
        {
            return http.Send(request, HttpCompletionOption.ResponseHeadersRead);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            // The message of the cause can have the URL of an upload, so it stays out.
            throw new ReleaseException("The container registry request failed. Read the registry's state before retrying.");
        }
    }

    private AuthenticationHeaderValue Authenticate(HttpResponseMessage refused)
    {
        var challenge = refused.Headers.WwwAuthenticate.FirstOrDefault(header => header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            ?? refused.Headers.WwwAuthenticate.FirstOrDefault(header => header.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase))
            ?? throw new ReleaseException("The registry refused the request without a challenge.");
        if (challenge.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase))
        {
            return new AuthenticationHeaderValue("Basic", credentials?.Basic ?? throw new ReleaseException("The registry requires credentials."));
        }

        var parameters = ChallengeParameter().Matches(challenge.Parameter ?? string.Empty)
            .DistinctBy(match => match.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value, StringComparer.OrdinalIgnoreCase);
        if (!parameters.TryGetValue("realm", out var realm) || !Uri.TryCreate(realm, UriKind.Absolute, out var service) || !Secure(service, origin) || service.UserInfo.Length > 0)
        {
            throw new ReleaseException("The registry named no HTTPS token service.");
        }

        var query = (parameters.TryGetValue("service", out var name) ? $"service={Uri.EscapeDataString(name)}&" : string.Empty)
            + $"scope={Uri.EscapeDataString($"repository:{repository}:{(access == ContainerAccess.Pull ? "pull" : "pull,push")}")}";
        var url = new Uri($"{service.GetLeftPart(UriPartial.Query)}{(service.Query.Length > 0 ? '&' : '?')}{query}");
        using var response = SendOnce(HttpMethod.Get, url, credentials is null ? null : new AuthenticationHeaderValue("Basic", credentials.Basic), null, null);
        Expect(response, HttpStatusCode.OK, "token request");
        var token = Body(response, "token request", root =>
            ((string[])["token", "access_token"])
                .Select(property => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null)
                .FirstOrDefault(value => value is not null && TokenCharacters().IsMatch(value)));
        return token is null ? throw new ReleaseException("The registry token service returned no token.") : new AuthenticationHeaderValue("Bearer", token);
    }

    [GeneratedRegex("<([^>]*)>\\s*;[^,]*\\brel=\"?next\\b")]
    private static partial Regex NextLink();

    [GeneratedRegex("([A-Za-z_]+)=\"([^\"]*)\"")]
    private static partial Regex ChallengeParameter();

    [GeneratedRegex(@"\A[\x21-\x7e]+\z")]
    private static partial Regex TokenCharacters();

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z")]
    private static partial Regex DigestFormat();
}
