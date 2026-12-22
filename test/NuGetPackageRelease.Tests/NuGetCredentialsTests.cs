namespace NuGetPackageRelease.Tests;

public sealed class NuGetCredentialsTests : IDisposable
{
    private readonly FakeHandler handler = new();
    private readonly HttpClient http;

    public NuGetCredentialsTests()
    {
        http = new HttpClient(handler);
    }

    private NuGetClient NuGet => new(http, new Uri("https://feed.example.com/"), new Uri("https://feed.example.com/flat/"));

    [Fact]
    public void PrefersTheApiKey()
    {
        var environment = new Dictionary<string, string?> { ["NUGET_API_KEY"] = "api-key", ["NUGET_USER"] = "example" };

        Assert.Equal("api-key", NuGetCredentials.ApiKey(name => environment.GetValueOrDefault(name), http, NuGet));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void ExchangesTheGitHubTokenWhenTheApiKeyIsEmpty()
    {
        var environment = new Dictionary<string, string?>
        {
            ["NUGET_API_KEY"] = string.Empty,
            ["NUGET_USER"] = "example",
            ["ACTIONS_ID_TOKEN_REQUEST_URL"] = "https://token.example.com/token?run=1",
            ["ACTIONS_ID_TOKEN_REQUEST_TOKEN"] = "request-token",
        };
        handler.Respond = request => request.RequestUri!.Host == "token.example.com"
            ? FakeHandler.Json("""{"value":"oidc-token"}""")
            : FakeHandler.Json("""{"apiKey":"short-lived"}""");

        var masked = new List<string>();
        Assert.Equal("short-lived", NuGetCredentials.ApiKey(name => environment.GetValueOrDefault(name), http, NuGet, masked.Add));
        Assert.Equal(["short-lived"], masked);
        Assert.Equal(["GET https://token.example.com/token?run=1&audience=https%3A%2F%2Fwww.nuget.org", "POST https://feed.example.com/api/v2/token"], handler.Requests.Select(request => request.Line));
    }

    [Fact]
    public void ChecksAnApiKeyOnlyByItsPresence()
    {
        var environment = new Dictionary<string, string?> { ["NUGET_API_KEY"] = "api-key" };

        Assert.Equal("NUGET_API_KEY is set. nuget.org checks an API key only when a release publishes with it.", NuGetCredentials.Check(name => environment.GetValueOrDefault(name), http, NuGet));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void ChecksTrustedPublishingByExchangingTheToken()
    {
        var environment = new Dictionary<string, string?>
        {
            ["NUGET_USER"] = "example",
            ["ACTIONS_ID_TOKEN_REQUEST_URL"] = "https://token.example.com/token",
            ["ACTIONS_ID_TOKEN_REQUEST_TOKEN"] = "request-token",
        };
        handler.Respond = request => request.RequestUri!.Host == "token.example.com"
            ? FakeHandler.Json("""{"value":"oidc-token"}""")
            : FakeHandler.Json("""{"apiKey":"short-lived"}""");

        var found = NuGetCredentials.Check(name => environment.GetValueOrDefault(name), http, NuGet);

        Assert.Equal("nuget.org exchanged the GitHub OpenID Connect token for an API key of example.", found);
        Assert.DoesNotContain("short-lived", found, StringComparison.Ordinal);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void RequiresAUser(string? user)
    {
        var error = Assert.Throws<ReleaseException>(() => NuGetCredentials.ApiKey(name => name == "NUGET_USER" ? user : null, http, NuGet));

        Assert.Equal("Publishing needs NUGET_USER for trusted publishing, or NUGET_API_KEY.", error.Message);
    }

    [Fact]
    public void RequiresTheGitHubTokenRequest()
    {
        var error = Assert.Throws<ReleaseException>(() => NuGetCredentials.ApiKey(name => name == "NUGET_USER" ? "example" : null, http, NuGet));

        Assert.StartsWith("Trusted publishing needs a GitHub OpenID Connect token.", error.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void RequiresArguments()
    {
        Assert.Throws<ArgumentNullException>(() => NuGetCredentials.ApiKey(null!, http, NuGet));
        Assert.Throws<ArgumentNullException>(() => NuGetCredentials.ApiKey(name => null, http, null!));
    }

    public void Dispose()
    {
        http.Dispose();
        handler.Dispose();
    }
}
