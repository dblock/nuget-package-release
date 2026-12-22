using System.Net;

namespace NuGetPackageRelease.Tests;

public sealed class SimulatedServicesTests : IDisposable
{
    private readonly TemporaryDirectory directory = new();
    private readonly SimulatedServices services = new(new SimulatedRegistry(), new SimulatedReleaseHost());
    private readonly HttpClient http;

    public SimulatedServicesTests()
    {
        http = new HttpClient(services);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("4.0.0")]
    [InlineData("not a version")]
    public void RefusesAPushFromAnOldOrUnknownClient(string? clientVersion)
    {
        using var content = new MultipartFormDataContent { { new ByteArrayContent([1]), "package", "Example.1.0.0.nupkg" } };
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(SimulatedRegistry.Source, "api/v2/package")) { Content = content };
        request.Headers.Add("X-NuGet-ApiKey", "key");
        if (clientVersion is not null)
        {
            request.Headers.Add("X-NuGet-Client-Version", clientVersion);
        }

        using var response = http.Send(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("4.1.0", response.ReasonPhrase, StringComparison.Ordinal);
        Assert.Empty(services.Feed.ApiKeys);
    }

    [Fact]
    public void UpdatesReleasesAndReplacesAssets()
    {
        var client = services.GitHub.Client(http);
        var release = client.CreateRelease("v1.0.0", "v1.0.0", "Notes.");
        client.UploadAsset(release.Id, directory.Write("Widget.1.0.0.nupkg", "package"));
        var asset = client.FindRelease("v1.0.0")!.Assets.Single();

        client.UpdateRelease(release.Id, "Widget 1.0.0", "New notes.");
        client.DeleteAsset(asset.Id);

        var found = services.GitHub.Releases["v1.0.0"];
        Assert.Equal(("Widget 1.0.0", "New notes."), (found.Name, found.Body));
        Assert.Empty(found.Assets);
        Assert.Equal(["POST releases", "POST releases/1/assets", "GET releases/tags/v1.0.0", "PATCH releases/1", "DELETE releases/assets/2"], services.GitHub.Requests);
    }

    [Fact]
    public void RecordsWhetherAReleaseMayBeTheLatest()
    {
        var client = services.GitHub.Client(http);

        client.CreateRelease("v1.0.0", "v1.0.0", "Notes.");
        client.CreateRelease("v0.9.1", "v0.9.1", "A patch.", latest: false);

        Assert.True(services.GitHub.Releases["v1.0.0"].Latest);
        Assert.False(services.GitHub.Releases["v0.9.1"].Latest);
    }

    [Fact]
    public void FailsGitHubRequests()
    {
        using var unknown = http.Send(new HttpRequestMessage(HttpMethod.Get, new Uri(SimulatedReleaseHost.Api, "repos/example/widget/issues")), TestContext.Current.CancellationToken);
        services.GitHub.Fail = request => HttpStatusCode.BadGateway;

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Throws<ReleaseException>(() => services.GitHub.Client(http).FindRelease("v1.0.0"));
    }

    [Fact]
    public async Task AnswersAsynchronously()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var feedHttp = new HttpClient(services.Feed, disposeHandler: false);
        using var gitHubHttp = new HttpClient(services.GitHub, disposeHandler: false);

        using var feed = await feedHttp.GetAsync(new Uri(SimulatedRegistry.FlatContainer, "example.widget/index.json"), cancellation);
        using var gitHub = await gitHubHttp.GetAsync(new Uri(SimulatedReleaseHost.Api, "repos/example/widget/releases/tags/v1.0.0"), cancellation);
        using var token = await http.GetAsync(SimulatedServices.TokenRequestUrl, cancellation);
        using var routed = await http.GetAsync(new Uri(SimulatedRegistry.FlatContainer, "example.widget/index.json"), cancellation);

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.OK, HttpStatusCode.NotFound], [feed.StatusCode, gitHub.StatusCode, token.StatusCode, routed.StatusCode]);
        Assert.Equal(["GET /flat/example.widget/index.json", "GET /flat/example.widget/index.json"], services.Feed.Requests);
        Assert.Equal(["GET releases/tags/v1.0.0"], services.GitHub.Requests);
        Assert.Equal(["/token "], services.TokenRequests);
    }

    public void Dispose()
    {
        http.Dispose();
        services.Dispose();
        directory.Dispose();
    }
}
