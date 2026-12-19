using System.Net;
using System.Security.Cryptography;

namespace NuGetPackageRelease.Tests;

public sealed class GitHubClientTests : IDisposable
{
    private const string Api = "https://api.example.com/repos/example/widget";
    private const string Uploads = "https://uploads.example.com/repos/example/widget";

    private readonly TemporaryDirectory directory = new();
    private readonly FakeHandler handler = new();
    private readonly HttpClient http;
    private readonly GitHubClient client;

    public GitHubClientTests()
    {
        http = new HttpClient(handler);
        client = new GitHubClient(http, "example/widget", "secret", new Uri("https://api.example.com"), new Uri("https://uploads.example.com/"));
    }

    [Fact]
    public void ReadsRulesOfABranchWithSlashes()
    {
        handler.Respond = request => FakeHandler.Json("""[{"type":"pull_request","ruleset_id":4}]""");

        Assert.Equal([new GitHubRule("pull_request", 4)], client.BranchRules("release/1.0"));
        Assert.Equal("GET https://api.example.com/repos/example/widget/rules/branches/release/1.0?per_page=100&page=1", handler.Requests.Single().Line);
    }

    [Fact]
    public void ReadsARulesetWithoutConditions()
    {
        handler.Respond = request => FakeHandler.Json("""{"id":4,"name":"Tags","enforcement":"active"}""");

        var ruleset = client.Ruleset(4);

        Assert.Equal(("Tags", "active", (string?)null), (ruleset.Name, ruleset.Enforcement, ruleset.CurrentUserCanBypass));
        Assert.Empty(ruleset.Include);
        Assert.Empty(ruleset.RuleTypes);
        Assert.False(GitHubRules.Matches(ruleset, "refs/tags/v1.2.3"));
        Assert.Equal("GET https://api.example.com/repos/example/widget/rulesets/4?includes_parents=true", handler.Requests.Single().Line);
    }

    [Fact]
    public void ListsTagRulesetsWithTheirQuery()
    {
        handler.Respond = request => FakeHandler.Json("""[{"id":4},{"id":5}]""");

        Assert.Equal([4L, 5L], client.TagRulesets());
        Assert.Equal("GET https://api.example.com/repos/example/widget/rulesets?targets=tag&includes_parents=true&per_page=100&page=1", handler.Requests.Single().Line);
    }

    [Fact]
    public void RejectsUnexpectedJson()
    {
        handler.Respond = request => FakeHandler.Json("""{"name":"master"}""");
        Assert.False(client.IsProtected("master"));

        handler.Respond = request => FakeHandler.Json("""[]""");
        var error = Assert.Throws<ReleaseException>(() => client.Ruleset(4));
        Assert.Equal("https://api.example.com/repos/example/widget/rulesets/4?includes_parents=true did not return the expected JSON.", error.Message);
    }

    [Fact]
    public void UsesGitHubByDefault()
    {
        var github = new GitHubClient(http, "example/widget", "secret");
        Assert.Equal("https://api.github.com/", github.Api.AbsoluteUri);
        Assert.Equal("https://uploads.github.com/", github.Uploads.AbsoluteUri);
        Assert.Equal("https://api.example.com/", client.Api.AbsoluteUri);
        Assert.Equal("example/widget", client.Repository);
        Assert.Equal("https://ghe.example.com/api/v3/", new GitHubClient(http, "example/widget", "secret", new Uri("https://ghe.example.com/api/v3")).Api.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("widget")]
    [InlineData("example/widget/extra")]
    [InlineData("example/wid get")]
    public void RejectsAnInvalidRepository(string repository) =>
        Assert.Equal($"The GitHub repository \"{repository}\" must look like owner/name.", Assert.Throws<ReleaseException>(() => new GitHubClient(http, repository, "secret")).Message);

    [Theory]
    [InlineData("https://github.com/example/widget.git", "example/widget")]
    [InlineData("https://github.com/example/widget", "example/widget")]
    [InlineData("https://github.com/example/widget/", "example/widget")]
    [InlineData("git@github.com:example/my.widget.git", "example/my.widget")]
    [InlineData("ssh://git@github.com/example/widget.git", "example/widget")]
    [InlineData(" https://github.com/example/widget.git\n", "example/widget")]
    [InlineData("https://gitlab.com/example/widget.git", null)]
    [InlineData("https://github.com/example", null)]
    [InlineData("/tmp/remote.git", null)]
    public void ReadsTheRepositoryFromARemote(string url, string? repository) => Assert.Equal(repository, GitHubClient.RepositoryFromUrl(url));

    [Theory]
    [InlineData("from-gh", null, "from-gh")]
    [InlineData("", "from-github", "from-github")]
    [InlineData(null, "from-github", "from-github")]
    public void ResolvesATokenFromTheEnvironment(string? ghToken, string? githubToken, string expected)
    {
        var environment = new Dictionary<string, string?> { ["GH_TOKEN"] = ghToken, ["GITHUB_TOKEN"] = githubToken };
        Assert.Equal(expected, GitHubClient.ResolveToken(name => environment.GetValueOrDefault(name), new ProcessRunner(), directory.Path, ["git", "no-such-command"]));
    }

    [Fact]
    public void ResolvesATokenFromGh()
    {
        // Any command that prints one line stands in for gh auth token.
        var token = GitHubClient.ResolveToken(name => null, new ProcessRunner(), directory.Path, ["git", "--version"]);
        Assert.StartsWith("git version", token, StringComparison.Ordinal);
        Assert.Equal(["gh", "auth", "token", "--hostname", "github.com"], GitHubClient.GhAuthToken);
    }

    [Fact]
    public void ReportsAMissingToken()
    {
        var empty = Path.Combine(directory.Path, "empty");
        System.IO.File.WriteAllText(empty, string.Empty);
        foreach (var command in new[] { ["git", "no-such-command"], ["git", "config", "--file", empty, "--list"], new[] { "npr-no-such-gh" } })
        {
            Assert.Equal("GitHub authentication needs GH_TOKEN, GITHUB_TOKEN, or gh auth login.", Assert.Throws<ReleaseException>(() => GitHubClient.ResolveToken(name => null, new ProcessRunner(), directory.Path, command)).Message);
        }
    }

    [Fact]
    public void FindsARelease()
    {
        handler.Respond = request => FakeHandler.Json(Release(7, "Notes.", """{"id":9,"name":"Example.1.2.3.nupkg","digest":"sha256:abc"},{"id":10,"name":"old.zip","digest":null}"""));
        var release = client.FindRelease("v1.2.3")!;
        Assert.Equal(7, release.Id);
        Assert.Equal("v1.2.3", release.TagName);
        Assert.Equal("v1.2.3", release.Name);
        Assert.Equal("Notes.", release.Body);
        Assert.Equal([new GitHubAsset(9, "Example.1.2.3.nupkg", "sha256:abc"), new GitHubAsset(10, "old.zip", null)], release.Assets);
        var request = handler.Requests.Single();
        Assert.Equal($"GET {Api}/releases/tags/v1.2.3", request.Line);
        Assert.Equal("Bearer secret", request.Authorization);
        Assert.Equal("application/vnd.github+json", request.Accept);
        Assert.Equal("nuget-package-release", request.UserAgent);
    }

    [Fact]
    public void ReadsAReleaseWithoutTitleNotesOrDigests()
    {
        handler.Respond = request => FakeHandler.Json("""{"id":7,"tag_name":"v1.2.3","name":null,"body":null,"assets":[{"id":9,"name":"a.nupkg"}]}""");
        var release = client.FindRelease("v1.2.3")!;
        Assert.Equal(string.Empty, release.Name);
        Assert.Equal(string.Empty, release.Body);
        Assert.Null(release.Assets.Single().Digest);
    }

    [Fact]
    public void FindsNoRelease()
    {
        handler.Respond = request => FakeHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
        Assert.Null(client.FindRelease("v1.2.3"));
    }

    [Fact]
    public void ReportsAFailedLookup()
    {
        handler.Respond = request => FakeHandler.Json("""{"message":"Bad credentials"}""", HttpStatusCode.Unauthorized);
        Assert.Equal($"GET {Api}/releases/tags/v1.2.3 failed with 401 Unauthorized.\n{{\"message\":\"Bad credentials\"}}", Assert.Throws<ReleaseException>(() => client.FindRelease("v1.2.3")).Message);
    }

    [Fact]
    public void ReportsAFailureWithoutABody()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.Equal($"GET {Api}/releases/tags/v1.2.3 failed with 502 Bad Gateway.", Assert.Throws<ReleaseException>(() => client.FindRelease("v1.2.3")).Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"id":7}""")]
    [InlineData("""{"id":"7","tag_name":"v1","name":"","body":"","assets":[]}""")]
    [InlineData("""{"id":7,"tag_name":"v1","name":3,"body":"","assets":[]}""")]
    public void ReportsAnInvalidRelease(string body)
    {
        handler.Respond = request => FakeHandler.Json(body);
        Assert.Equal($"{Api}/releases/tags/v1.2.3 did not return a release.", Assert.Throws<ReleaseException>(() => client.FindRelease("v1.2.3")).Message);
    }

    [Fact]
    public void ReportsAnUnreachableApi()
    {
        handler.Respond = request => throw new HttpRequestException("Connection refused.");
        Assert.Equal($"GET {Api}/releases/tags/v1.2.3 failed: Connection refused.", Assert.Throws<ReleaseException>(() => client.FindRelease("v1.2.3")).Message);
    }

    [Fact]
    public void CreatesARelease()
    {
        handler.Respond = request => FakeHandler.Json(Release(7, "Notes.", string.Empty), HttpStatusCode.Created);
        Assert.Equal(7, client.CreateRelease("v1.2.3", "v1.2.3", "Notes.").Id);
        var request = handler.Requests.Single();
        Assert.Equal($"POST {Api}/releases", request.Line);
        Assert.Equal("""{"tag_name":"v1.2.3","name":"v1.2.3","body":"Notes.","draft":false,"prerelease":false}""", request.Body);
        Assert.Equal("application/json; charset=utf-8", request.ContentType);
    }

    [Fact]
    public void CreatesAReleaseThatIsNotTheLatest()
    {
        handler.Respond = request => FakeHandler.Json(Release(7, "Notes.", string.Empty), HttpStatusCode.Created);
        Assert.Equal(7, client.CreateRelease("v1.2.3", "v1.2.3", "Notes.", latest: false).Id);
        Assert.Equal("""{"tag_name":"v1.2.3","name":"v1.2.3","body":"Notes.","draft":false,"prerelease":false,"make_latest":"false"}""", handler.Requests.Single().Body);
    }

    [Fact]
    public void CreatesAPrereleaseThatIsNeverTheLatest()
    {
        handler.Respond = request => FakeHandler.Json(Release(7, "Notes.", string.Empty), HttpStatusCode.Created);
        Assert.Equal(7, client.CreateRelease("v1.2.3-rc.1", "v1.2.3-rc.1", "Notes.", latest: true, prerelease: true).Id);
        Assert.Equal("""{"tag_name":"v1.2.3-rc.1","name":"v1.2.3-rc.1","body":"Notes.","draft":false,"prerelease":true,"make_latest":"false"}""", handler.Requests.Single().Body);
    }

    [Fact]
    public void UpdatesARelease()
    {
        handler.Respond = request => FakeHandler.Json(Release(7, "New.", string.Empty));
        Assert.Equal("New.", client.UpdateRelease(7, "v1.2.3", "New.").Body);
        Assert.Equal($"PATCH {Api}/releases/7", handler.Requests.Single().Line);
        Assert.Equal("""{"name":"v1.2.3","body":"New."}""", handler.Requests.Single().Body);
    }

    [Fact]
    public void UploadsAnAsset()
    {
        handler.Respond = request => FakeHandler.Json("{}", HttpStatusCode.Created);
        client.UploadAsset(7, File("Example Widget.1.2.3.nupkg", "contents"));
        var request = handler.Requests.Single();
        Assert.Equal($"POST {Uploads}/releases/7/assets?name=Example%20Widget.1.2.3.nupkg", request.Line);
        Assert.Equal("application/octet-stream", request.ContentType);
        Assert.Equal("contents", request.Body);
    }

    [Fact]
    public void ReportsARefusedUpload()
    {
        handler.Respond = request => FakeHandler.Json("""{"message":"Validation Failed"}""", HttpStatusCode.UnprocessableEntity);
        var error = Assert.Throws<ReleaseException>(() => client.UploadAsset(7, File("a.nupkg", "a")));
        Assert.StartsWith($"POST {Uploads}/releases/7/assets?name=a.nupkg failed with 422 Unprocessable Entity.", error.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void DeletesAnAsset()
    {
        handler.Respond = request => new HttpResponseMessage(HttpStatusCode.NoContent);
        client.DeleteAsset(9);
        Assert.Equal($"DELETE {Api}/releases/assets/9", handler.Requests.Single().Line);
    }

    [Fact]
    public void PublishesANewRelease()
    {
        var files = new[] { File("a.nupkg", "a"), File("b.snupkg", "b") };
        handler.Respond = request => request.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : FakeHandler.Json(Release(7, "Notes.", string.Empty), HttpStatusCode.Created);
        var result = client.Publish("v1.2.3", "v1.2.3", "Notes.", files);
        Assert.True(result.Created);
        Assert.False(result.Updated);
        Assert.Equal(["a.nupkg", "b.snupkg"], result.Uploaded);
        Assert.Empty(result.Reused);
        Assert.Equal(
            [$"GET {Api}/releases/tags/v1.2.3", $"POST {Api}/releases", $"POST {Uploads}/releases/7/assets?name=a.nupkg", $"POST {Uploads}/releases/7/assets?name=b.snupkg"],
            handler.Requests.Select(request => request.Line));
    }

    [Fact]
    public void ReconcilesAnExistingRelease()
    {
        var same = File("same.nupkg", "same");
        var changed = File("changed.nupkg", "new");
        var missing = File("missing.nupkg", "missing");
        var assets = $$"""{"id":1,"name":"same.nupkg","digest":"{{Digest("same")}}"},{"id":2,"name":"changed.nupkg","digest":"{{Digest("old")}}"},{"id":3,"name":"other.zip","digest":null}""";
        handler.Respond = request => request.Method == HttpMethod.Get || request.Method == HttpMethod.Patch
            ? FakeHandler.Json(Release(7, request.Method == HttpMethod.Get ? "Old." : "Notes.", assets))
            : new HttpResponseMessage(HttpStatusCode.Created);
        var result = client.Publish("v1.2.3", "v1.2.3", "Notes.", [same, changed, missing]);
        Assert.False(result.Created);
        Assert.True(result.Updated);
        Assert.Equal("Notes.", result.Release.Body);
        Assert.Equal(["same.nupkg"], result.Reused);
        Assert.Equal(["changed.nupkg", "missing.nupkg"], result.Uploaded);
        Assert.Equal(
            [
                $"GET {Api}/releases/tags/v1.2.3",
                $"PATCH {Api}/releases/7",
                $"DELETE {Api}/releases/assets/2",
                $"POST {Uploads}/releases/7/assets?name=changed.nupkg",
                $"POST {Uploads}/releases/7/assets?name=missing.nupkg",
            ],
            handler.Requests.Select(request => request.Line));
    }

    [Fact]
    public void ReusesAnUpToDateRelease()
    {
        var file = File("a.nupkg", "a");
        handler.Respond = request => FakeHandler.Json(Release(7, "Notes.", $$"""{"id":1,"name":"a.nupkg","digest":"{{Digest("a")}}"}"""));
        var result = client.Publish("v1.2.3", "v1.2.3", "Notes.", [file]);
        Assert.False(result.Created);
        Assert.False(result.Updated);
        Assert.Empty(result.Uploaded);
        Assert.Equal(["a.nupkg"], result.Reused);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void UpdatesAChangedTitle()
    {
        handler.Respond = request => FakeHandler.Json(Release(7, "Notes.", string.Empty));
        Assert.True(client.Publish("v1.2.3", "Widget 1.2.3", "Notes.", []).Updated);
        Assert.Equal("""{"name":"Widget 1.2.3","body":"Notes."}""", handler.Requests[1].Body);
    }

    [Fact]
    public void ReplacesAnAssetWithoutADigest()
    {
        var file = File("a.nupkg", "a");
        handler.Respond = request => request.Method == HttpMethod.Get
            ? FakeHandler.Json(Release(7, "Notes.", """{"id":1,"name":"a.nupkg"}"""))
            : new HttpResponseMessage(HttpStatusCode.Created);
        Assert.Equal(["a.nupkg"], client.Publish("v1.2.3", "v1.2.3", "Notes.", [file]).Uploaded);
        Assert.Equal($"DELETE {Api}/releases/assets/1", handler.Requests[1].Line);
    }

    [Fact]
    public void StopsAtTheFirstFailedChangeWithoutRetrying()
    {
        var files = new[] { File("a.nupkg", "a"), File("b.nupkg", "b") };
        handler.Respond = request => request.Method == HttpMethod.Get
            ? FakeHandler.Json(Release(7, "Notes.", string.Empty))
            : new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Assert.Throws<ReleaseException>(() => client.Publish("v1.2.3", "v1.2.3", "Notes.", files));
        Assert.Equal([$"GET {Api}/releases/tags/v1.2.3", $"POST {Uploads}/releases/7/assets?name=a.nupkg"], handler.Requests.Select(request => request.Line));
    }

    [Fact]
    public void AttachesAssetsAfterThePackagesAndReusesMatchingOnes()
    {
        var package = File("a.nupkg", "a");
        var same = File("same.zip", "same");
        var added = File("added.zip", "added");
        var assets = $$"""{"id":1,"name":"same.zip","digest":"{{Digest("same")}}"}""";
        handler.Respond = request => request.Method == HttpMethod.Get
            ? FakeHandler.Json(Release(7, "Notes.", assets))
            : new HttpResponseMessage(HttpStatusCode.Created);
        var result = client.Publish("v1.2.3", "v1.2.3", "Notes.", [package], assets: [same, added]);
        Assert.Equal(["same.zip"], result.Reused);
        Assert.Equal(["a.nupkg", "added.zip"], result.Uploaded);
        Assert.Equal(
            [$"GET {Api}/releases/tags/v1.2.3", $"POST {Uploads}/releases/7/assets?name=a.nupkg", $"POST {Uploads}/releases/7/assets?name=added.zip"],
            handler.Requests.Select(request => request.Line));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NeverReplacesADifferentAsset(bool withDigest)
    {
        var package = File("a.nupkg", "a");
        var changed = File("changed.zip", "new");
        var value = withDigest ? $"\"{Digest("old")}\"" : "null";
        handler.Respond = request => FakeHandler.Json(Release(7, "Old.", $$"""{"id":1,"name":"changed.zip","digest":{{value}}}"""));
        var exception = Assert.Throws<ReleaseException>(() => client.Publish("v1.2.3", "v1.2.3", "Notes.", [package], assets: [changed]));
        Assert.Equal("The GitHub Release v1.2.3 already has an asset changed.zip with other contents, and npr never replaces a release asset. Build the same file again, or delete the asset on GitHub if it is wrong, and run the release again.", exception.Message);
        Assert.Equal([$"GET {Api}/releases/tags/v1.2.3"], handler.Requests.Select(request => request.Line));
    }

    public void Dispose()
    {
        http.Dispose();
        handler.Dispose();
        directory.Dispose();
    }

    private static string Release(long id, string body, string assets) => $$"""{"id":{{id}},"tag_name":"v1.2.3","name":"v1.2.3","body":"{{body}}","assets":[{{assets}}]}""";

    private static string Digest(string contents) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(contents)))}";

    private string File(string name, string contents)
    {
        var path = Path.Combine(directory.Path, name);
        System.IO.File.WriteAllText(path, contents);
        return path;
    }
}
