using System.Net;
using System.Text;

namespace NuGetPackageRelease.Tests;

public sealed class NuGetClientTests : IDisposable
{
    private readonly TemporaryDirectory directory = new();
    private readonly FakeHandler handler = new();
    private readonly HttpClient http;
    private readonly NuGetClient client;

    public NuGetClientTests()
    {
        http = new HttpClient(handler);
        client = new NuGetClient(http, new Uri("https://feed.example.com/push"), new Uri("https://feed.example.com/flat"));
    }

    [Fact]
    public void AddsTrailingSlashes()
    {
        Assert.Equal("https://feed.example.com/push/", client.Source.AbsoluteUri);
        Assert.Equal("https://feed.example.com/flat/", client.FlatContainer.AbsoluteUri);
        Assert.Equal("https://www.nuget.org/", NuGetClient.NuGetOrgSource.AbsoluteUri);
        Assert.Equal("https://api.nuget.org/v3-flatcontainer/", NuGetClient.NuGetOrgFlatContainer.AbsoluteUri);
        Assert.Equal("https://www.nuget.org/", new NuGetClient(http, NuGetClient.NuGetOrgSource, NuGetClient.NuGetOrgFlatContainer).Source.AbsoluteUri);
    }

    [Fact]
    public void ListsVersions()
    {
        handler.Respond = request => Json("""{"versions":["1.0.0","1.2.3-Beta"]}""");
        Assert.Equal(["1.0.0", "1.2.3-beta"], client.Versions("Example.Widget"));
        Assert.Equal("GET https://feed.example.com/flat/example.widget/index.json", handler.Requests.Single().Line);
        Assert.Equal("nuget-package-release", handler.Requests.Single().UserAgent);
    }

    [Fact]
    public void ListsNoVersionsForAnUnknownPackage()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Empty(client.Versions("Example"));
    }

    [Fact]
    public void ReportsAFailedVersionList()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.Equal("https://feed.example.com/flat/example/index.json failed with 503 Service Unavailable.", Assert.Throws<ReleaseException>(() => client.Versions("Example")).Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"other":[]}""")]
    [InlineData("""{"versions":{}}""")]
    public void ReportsAnInvalidVersionList(string body)
    {
        handler.Respond = request => Json(body);
        Assert.Equal("https://feed.example.com/flat/example/index.json did not return a list of versions.", Assert.Throws<ReleaseException>(() => client.Versions("Example")).Message);
    }

    [Fact]
    public void ReportsAnUnreachableFeed()
    {
        handler.Respond = request => throw new HttpRequestException("Connection refused.");
        Assert.Equal("GET https://feed.example.com/flat/example/index.json failed: Connection refused.", Assert.Throws<ReleaseException>(() => client.Versions("Example")).Message);
    }

    [Fact]
    public void DownloadsAPackage()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        var path = Path.Combine(directory.Path, "downloaded.nupkg");
        Assert.True(client.Download("Example.Widget", "1.2.3", path));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Equal("GET https://feed.example.com/flat/example.widget/1.2.3/example.widget.1.2.3.nupkg", handler.Requests.Single().Line);
    }

    [Fact]
    public void DownloadsNothingForAnUnknownVersion()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.NotFound);
        var path = Path.Combine(directory.Path, "downloaded.nupkg");
        Assert.False(client.Download("Example", "1.2.3", path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ReportsAFailedDownload()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        var error = Assert.Throws<ReleaseException>(() => client.Download("Example", "1.2.3", Path.Combine(directory.Path, "downloaded.nupkg")));
        Assert.Equal("https://feed.example.com/flat/example/1.2.3/example.1.2.3.nupkg failed with 500 Internal Server Error.", error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.Accepted)]
    public void PushesAPackage(HttpStatusCode status)
    {
        handler.Respond = request => new HttpResponseMessage(status);
        var package = Package("Example.1.2.3.nupkg");
        Assert.Equal(PushOutcome.Published, client.Push(package, "secret"));
        var request = handler.Requests.Single();
        Assert.Equal("PUT https://feed.example.com/push/api/v2/package", request.Line);
        Assert.Equal("secret", request.ApiKey);
        Assert.StartsWith("multipart/form-data", request.ContentType, StringComparison.Ordinal);
        Assert.Contains("name=package; filename=Example.1.2.3.nupkg", request.Body, StringComparison.Ordinal);
        Assert.Contains("Example.nuspec", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void PushesASymbolPackage()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.Created);
        Assert.Equal(PushOutcome.Published, client.Push(Package("Example.1.2.3.snupkg"), "secret"));
        Assert.Equal("PUT https://feed.example.com/push/api/v2/symbolpackage", handler.Requests.Single().Line);
    }

    [Fact]
    public void ReportsAnExistingVersion()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.Conflict);
        Assert.Equal(PushOutcome.AlreadyExists, client.Push(Package("Example.1.2.3.nupkg"), "secret"));
    }

    [Fact]
    public void ReportsARefusedApiKey()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("The API key is invalid.") };
        var error = Assert.Throws<ReleaseException>(() => client.Push(Package("Example.1.2.3.nupkg"), "secret"));
        Assert.Equal("Pushing Example.1.2.3.nupkg to https://feed.example.com/push/api/v2/package failed with 403 Forbidden. Check that the API key or trusted publishing policy covers this package.\nThe API key is invalid.", error.Message);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAFailedPush()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.BadRequest);
        var error = Assert.Throws<ReleaseException>(() => client.Push(Package("Example.1.2.3.nupkg"), "secret"));
        Assert.Equal("Pushing Example.1.2.3.nupkg to https://feed.example.com/push/api/v2/package failed with 400 Bad Request.", error.Message);
    }

    [Fact]
    public void ExchangesATokenForAnApiKey()
    {
        handler.Respond = request => Json("""{"apiKey":"short-lived"}""");
        Assert.Equal("short-lived", client.ExchangeToken("example", "oidc"));
        var request = handler.Requests.Single();
        Assert.Equal("POST https://feed.example.com/push/api/v2/token", request.Line);
        Assert.Equal("Bearer oidc", request.Authorization);
        Assert.Equal("""{"username":"example","tokenType":"ApiKey"}""", request.Body);
        Assert.StartsWith("application/json", request.ContentType, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAFailedExchange()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"error":"No matching policy."}""") };
        var error = Assert.Throws<ReleaseException>(() => client.ExchangeToken("example", "oidc"));
        Assert.Equal("Exchanging the GitHub token at https://feed.example.com/push/api/v2/token failed with 401 Unauthorized. Use the nuget.org username that created the trusted publishing policy.\n{\"error\":\"No matching policy.\"}", error.Message);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"apiKey":""}""")]
    [InlineData("""{"apiKey":1}""")]
    [InlineData("[]")]
    public void ReportsAnExchangeWithoutAKey(string body)
    {
        handler.Respond = request => Json(body);
        Assert.Equal("https://feed.example.com/push/api/v2/token did not return \"apiKey\".", Assert.Throws<ReleaseException>(() => client.ExchangeToken("example", "oidc")).Message);
    }

    [Fact]
    public void RequestsAGitHubToken()
    {
        handler.Respond = request => Json("""{"value":"oidc"}""");
        Assert.Equal("oidc", NuGetClient.RequestGitHubToken(http, "https://token.example.com/request?api-version=2.0", "runtime"));
        var request = handler.Requests.Single();
        Assert.Equal("GET https://token.example.com/request?api-version=2.0&audience=https%3A%2F%2Fwww.nuget.org", request.Line);
        Assert.Equal("Bearer runtime", request.Authorization);
    }

    [Theory]
    [InlineData(null, "runtime")]
    [InlineData("https://token.example.com/request?api-version=2.0", null)]
    [InlineData("", "")]
    public void RequiresTheGitHubTokenPermission(string? url, string? token)
    {
        var error = Assert.Throws<ReleaseException>(() => NuGetClient.RequestGitHubToken(http, url, token));
        Assert.Equal("Trusted publishing needs a GitHub OpenID Connect token. Give the release job the id-token: write permission, or set NUGET_API_KEY.", error.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void ReportsAFailedGitHubToken()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.Forbidden);
        Assert.Equal("Requesting a GitHub OpenID Connect token failed with 403 Forbidden.", Assert.Throws<ReleaseException>(() => NuGetClient.RequestGitHubToken(http, "https://token.example.com/request?a=1", "runtime")).Message);
        handler.Respond = request => Json("{}");
        Assert.Equal("https://token.example.com/request did not return \"value\".", Assert.Throws<ReleaseException>(() => NuGetClient.RequestGitHubToken(http, "https://token.example.com/request?a=1", "runtime")).Message);
    }

    [Fact]
    public void WaitsUntilAVersionIsVisible()
    {
        var calls = 0;
        handler.Respond = request => ++calls < 3 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json("""{"versions":["1.2.3"]}""");
        var sleeps = new List<TimeSpan>();
        Assert.True(client.WaitForVersion("Example", "1.2.3", 5, TimeSpan.FromSeconds(2), sleeps.Add));
        Assert.Equal(3, calls);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)], sleeps);
    }

    [Fact]
    public void StopsWaitingAfterTheLastAttempt()
    {
        handler.Respond = request => Json("""{"versions":["1.2.2"]}""");
        var sleeps = new List<TimeSpan>();
        Assert.False(client.WaitForVersion("Example", "1.2.3", 3, TimeSpan.FromSeconds(1), sleeps.Add));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(2, sleeps.Count);
    }

    [Fact]
    public void WaitsWithTheRealClock()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.False(client.WaitForVersion("Example", "1.2.3", 2, TimeSpan.Zero));
        Assert.Equal(2, handler.Requests.Count);
    }

    public void Dispose()
    {
        http.Dispose();
        handler.Dispose();
        directory.Dispose();
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private PackageFile Package(string fileName) => PackageFile.Read(PackageFixture.WritePackage(directory.Path, fileName, "Example", "1.2.3"));

    private sealed record Recorded(string Line, string? UserAgent, string? ApiKey, string? Authorization, string? ContentType, string Body);

    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = request => new HttpResponseMessage(HttpStatusCode.NotFound);

        public List<Recorded> Requests { get; } = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Recorded(
                $"{request.Method} {request.RequestUri}",
                request.Headers.UserAgent.ToString(),
                request.Headers.TryGetValues("X-NuGet-ApiKey", out var keys) ? keys.Single() : null,
                request.Headers.Authorization?.ToString(),
                request.Content?.Headers.ContentType?.ToString(),
                request.Content is null ? string.Empty : Encoding.UTF8.GetString(request.Content.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult())));
            var response = Respond(request);
            response.RequestMessage = request;
            return response;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));
    }
}
