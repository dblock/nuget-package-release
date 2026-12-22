using System.Net;
using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// <c>changelog-format</c> <c>github-release-notes</c>: notes generated once by GitHub when a release is prepared, kept in the tag, and reused.
/// </summary>
public sealed class GitHubReleaseNotesTests : IDisposable
{
    private const string Settings = """{ "validation": [], "changelog-format": "github-release-notes" }""";

    private readonly ReleaseFixture fixture = new();

    public GitHubReleaseNotesTests()
    {
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = SimulatedReleaseHost.DefaultRepository;
        fixture.Environment["RUNNER_TEMP"] = fixture.Git.Temporary;
    }

    [Fact]
    public void ReadsTheSetting()
    {
        var config = Configuration.Parse("""{ "changelog-format": "github-release-notes" }""");
        Assert.Equal(ChangelogFormat.GitHubReleaseNotes, config.ChangelogFormat);

        // The changelog is never read, even when the file exists.
        Assert.Null(config.ChangelogFor(fixture.Git.Path));
    }

    [Theory]
    [InlineData("""{ "changelog-format": "github-release-notes", "placeholder": "- Your change." }""", "npr.json sets \"placeholder\", which only applies to Intridea changelogs.")]
    [InlineData("""{ "changelog-format": "github-release-notes", "destinations": ["nuget"] }""", "npr.json sets \"changelog-format\" to \"github-release-notes\", which needs \"github\" in \"destinations\".")]
    public void RejectsSettingsThatDoNotApply(string json, string message) =>
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Configuration.Parse(json)).Message);

    [Fact]
    public void AsksGitHubForNotesBoundedByTheSourceAndThePreviousTag()
    {
        using var http = new HttpClient(fixture.GitHub);
        var github = fixture.GitHub.Client(http);

        var notes = new GitHubReleaseNotes(github).Generate(new ReleaseNotesRequest(ReleaseFixture.Version, "v1.2.3", "abc123", "v1.2.2"));
        var first = new GitHubReleaseNotes(github).Generate(new ReleaseNotesRequest(ReleaseFixture.Version, "v1.2.3", "abc123", null));

        Assert.Equal("## What's Changed\n* Add a widget by @example in https://github.com/example/widget/pull/1\n\n\n**Full Changelog**: https://github.com/example/widget/compare/v1.2.2...v1.2.3", notes);
        Assert.EndsWith("**Full Changelog**: https://github.com/example/widget/commits/v1.2.3", first, StringComparison.Ordinal);
        Assert.Equal(["POST releases/generate-notes", "POST releases/generate-notes"], fixture.GitHub.Requests);
        Assert.Equal("""{"tag_name":"v1.2.3","target_commitish":"abc123","previous_tag_name":"v1.2.2"}""", fixture.GitHub.GeneratedNotesRequests[0].ToJsonString());
        Assert.Equal("""{"tag_name":"v1.2.3","target_commitish":"abc123"}""", fixture.GitHub.GeneratedNotesRequests[1].ToJsonString());
        Assert.Empty(fixture.GitHub.Releases);
    }

    [Theory]
    [InlineData("")]
    [InlineData("## What's Changed\n")]
    public void RejectsNotesWithOnlyTheFullChangelogLink(string merged)
    {
        using var http = new HttpClient(fixture.GitHub);
        fixture.GitHub.PullRequestNotes = merged;

        var error = Assert.Throws<ReleaseException>(() => new GitHubReleaseNotes(fixture.GitHub.Client(http)).Generate(new ReleaseNotesRequest(ReleaseFixture.Version, "v1.2.3", "abc123", "v1.2.2")));

        Assert.Equal("GitHub generated empty release notes for v1.2.3. Merge a pull request before releasing.", error.Message);
    }

    [Theory]
    [InlineData("""{"name":"v1.2.3"}""")]
    [InlineData("""{"body":null}""")]
    [InlineData("""{"body":7}""")]
    [InlineData("not json")]
    public void RejectsAResponseWithoutNotes(string body)
    {
        using var handler = new FakeHandler { Respond = request => FakeHandler.Json(body) };
        using var http = new HttpClient(handler);
        var github = new GitHubClient(http, "example/widget", "secret", new Uri("https://api.example.com/"));

        var error = Assert.Throws<ReleaseException>(() => github.GenerateNotes("v1.2.3", "abc123", null));

        Assert.Equal("https://api.example.com/repos/example/widget/releases/generate-notes did not return release notes.", error.Message);
        Assert.Equal("Bearer secret", handler.Requests.Single().Authorization);
    }

    [Fact]
    public void PreparesPublishesAndRetriesWithTheNotesGeneratedOnce()
    {
        // The previous release is the highest stable tag reachable from the source, not a later, unreachable, or unstable one.
        var widget = fixture.Git.Git.Commit("HEAD")!;
        var unreachable = fixture.Git.Run("commit-tree", "-m", "Elsewhere.", "-p", widget, $"{widget}^{{tree}}");
        fixture.Git.Run("tag", "v1.2.1", "HEAD~1");
        fixture.Git.Run("tag", "--annotate", "--message", "Release 1.2.2.", "v1.2.2", widget);
        fixture.Git.Run("tag", "v1.3.0-beta", widget);
        fixture.Git.Run("tag", "v2.0.0", unreachable);
        fixture.Commit("npr.json", Settings);
        var source = fixture.Git.Git.Commit("HEAD")!;
        var changelog = fixture.Read("CHANGELOG.md");

        var prepare = fixture.Cli("prepare");

        Assert.True(prepare.Code == 0, prepare.Error);
        Assert.Contains("Generated the release notes of v1.2.3.", prepare.Error, StringComparison.Ordinal);
        var request = Assert.Single(fixture.GitHub.GeneratedNotesRequests);
        Assert.Equal($$"""{"tag_name":"v1.2.3","target_commitish":"{{source}}","previous_tag_name":"v1.2.2"}""", request.ToJsonString());
        var notes = "## What's Changed\n* Add a widget by @example in https://github.com/example/widget/pull/1\n\n\n**Full Changelog**: https://github.com/example/widget/compare/v1.2.2...v1.2.3";
        Assert.Equal($"Release 1.2.3.\n\n{notes}\n", fixture.Git.Git.TagMessage("v1.2.3"));
        Assert.Equal(changelog, fixture.Read("CHANGELOG.md"));

        // A failed release after the push keeps the tag, and the rerun reuses its notes.
        fixture.GitHub.PullRequestNotes = "## What's Changed\n* A later change by @example in https://github.com/example/widget/pull/2\n";
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal) ? HttpStatusCode.InternalServerError : null;
        var failed = fixture.Cli("release");
        Assert.Equal(1, failed.Code);
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));

        fixture.GitHub.Fail = request => null;
        var release = fixture.Cli("release");

        Assert.True(release.Code == 0, release.Error);
        Assert.Single(fixture.GitHub.GeneratedNotesRequests);
        Assert.Equal(1, fixture.GitHub.Requests.Count(line => line == "POST releases/generate-notes"));
        Assert.Equal(notes, fixture.GitHub.Releases["v1.2.3"].Body);
        Assert.Equal(changelog.TrimEnd(), fixture.Remote("master", "CHANGELOG.md"));
        Assert.Equal(changelog.TrimEnd(), fixture.Remote("v1.2.3", "CHANGELOG.md"));
        using var json = JsonDocument.Parse(release.Output);
        Assert.Equal("1.2.4", json.RootElement.GetProperty("next-version").GetString());
        Assert.Contains("<Version>1.2.4</Version>", fixture.Remote("master", "Directory.Build.props"), StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsNotesExactly()
    {
        fixture.Commit("npr.json", Settings);
        fixture.GitHub.PullRequestNotes = "## What's Changed\n* Añadir un widget ✓ by @example in https://github.com/example/widget/pull/1  \n\n# Not a comment\n\n";

        Assert.True(fixture.Cli("prepare").Code == 0);
        var release = fixture.Cli("release");

        Assert.True(release.Code == 0, release.Error);
        Assert.Equal("## What's Changed\n* Añadir un widget ✓ by @example in https://github.com/example/widget/pull/1  \n\n# Not a comment\n\n\n\n**Full Changelog**: https://github.com/example/widget/commits/v1.2.3", fixture.GitHub.Releases["v1.2.3"].Body);
        Assert.Single(fixture.GitHub.GeneratedNotesRequests);
    }

    [Theory]
    [InlineData("", HttpStatusCode.OK, "GitHub generated empty release notes for v1.2.3. Merge a pull request before releasing.")]
    [InlineData("## What's Changed\n", HttpStatusCode.OK, "GitHub generated empty release notes for v1.2.3. Merge a pull request before releasing.")]
    [InlineData("- A change.\n", HttpStatusCode.Forbidden, "POST https://api.example.com/repos/example/widget/releases/generate-notes failed with 403 Forbidden.")]
    public void StopsPreparationWhenGitHubHasNoNotes(string merged, HttpStatusCode status, string message)
    {
        fixture.Commit("npr.json", Settings);
        var source = fixture.Git.Git.Commit("HEAD");
        fixture.GitHub.PullRequestNotes = merged;
        fixture.GitHub.Fail = request => status == HttpStatusCode.OK ? null : status;

        var (code, output, error) = fixture.Cli("prepare");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal(message, error.Trim());
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Equal(source, fixture.Git.Git.Commit("HEAD"));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void RefusesATagPreparedWithoutNotes()
    {
        fixture.Commit("npr.json", Settings);
        fixture.Commit("changelog.json", """{ "validation": [] }""");
        Assert.True(fixture.Cli("prepare", "--config", "changelog.json").Code == 0);

        var (code, _, error) = fixture.Cli("release");

        Assert.Equal(1, code);
        Assert.Equal("The tag v1.2.3 was prepared without generated release notes, and npr generates them only before the release commit. Release it with the changelog-format it was prepared with.", error.Trim());
        Assert.Empty(fixture.GitHub.Requests);
        Assert.Empty(fixture.Feed.ApiKeys);
    }

    [Fact]
    public void RefusesALightweightTag()
    {
        fixture.Run(ReleaseMode.Prepare);
        fixture.Git.Run("tag", "--force", "v1.2.3", "v1.2.3^{}");
        using var http = new HttpClient(fixture.GitHub);
        var options = fixture.Options(new Configuration { Validation = [], ChangelogFormat = ChangelogFormat.GitHubReleaseNotes }) with { ReleaseNotes = new GitHubReleaseNotes(fixture.GitHub.Client(http)) };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.StartsWith("The tag v1.2.3 was prepared without generated release notes", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void RefusesNotesWithoutTheSetting()
    {
        fixture.Commit("npr.json", Settings);
        fixture.Commit("changelog.json", """{ "validation": [] }""");
        Assert.True(fixture.Cli("prepare").Code == 0);

        var (code, _, error) = fixture.Cli("release", "--config", "changelog.json");

        Assert.Equal(1, code);
        Assert.Equal("The tag v1.2.3 keeps generated release notes, but no release notes provider is set. Set changelog-format to \"github-release-notes\" to release it.", error.Trim());
        Assert.Single(fixture.GitHub.Requests);
        Assert.Empty(fixture.Feed.ApiKeys);
    }

    [Fact]
    public void NeedsAProviderAndAGitHubReleaseInTheEngine()
    {
        using var http = new HttpClient(fixture.GitHub);
        var config = new Configuration { Validation = [], ChangelogFormat = ChangelogFormat.GitHubReleaseNotes };
        var withoutRelease = fixture.Options(config with { Destinations = [Destination.NuGet] }) with { ReleaseNotes = new GitHubReleaseNotes(fixture.GitHub.Client(http)) };

        Assert.Equal("changelog-format \"github-release-notes\" needs a release notes provider and a GitHub Release.", fixture.Fails(ReleaseMode.Prepare, config).Message);
        Assert.Equal("changelog-format \"github-release-notes\" needs a release notes provider and a GitHub Release.", Assert.Throws<ReleaseException>(() => new ReleaseEngine(withoutRelease).Run(ReleaseMode.Prepare)).Message);
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void ReusesAHandwrittenTagWithTheChangelog()
    {
        fixture.Run(ReleaseMode.Prepare);
        fixture.Git.Run("tag", "--force", "--annotate", "--message", "Release 1.2.3", "--message", "Details.", "v1.2.3", "v1.2.3^{}");

        fixture.Run();

        Assert.Equal("- A widget.", fixture.GitHub.Releases["v1.2.3"].Body);
    }

    [Fact]
    public void NeedsAGitHubRepository()
    {
        fixture.Environment.Remove("GITHUB_REPOSITORY");
        fixture.Commit("npr.json", Settings);

        var (code, _, error) = fixture.Cli("prepare");

        Assert.Equal(1, code);
        Assert.Equal("origin is not on GitHub, and changelog-format \"github-release-notes\" needs a GitHub repository. Set \"github-repository\" in npr.json.", error.Trim());
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void UsesAnyProviderInsteadOfTheChangelog()
    {
        var provider = new Provider(" \n# Heading\n");
        var changelog = fixture.Read("CHANGELOG.md");

        Assert.Equal("The generated release notes of v1.2.3 are empty.", Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options() with { ReleaseNotes = provider }).Run(ReleaseMode.Prepare)).Message);

        provider.Notes = "- Generated.";
        var result = new ReleaseEngine(fixture.Options() with { ReleaseNotes = provider }).Run(ReleaseMode.Release);

        Assert.Equal("- Generated.", fixture.GitHub.Releases["v1.2.3"].Body);
        Assert.Equal([new ReleaseNotesRequest(ReleaseFixture.Version, "v1.2.3", fixture.Git.Git.Commit($"{result.Commit}~1")!, null)], provider.Requests.Distinct());
        Assert.Equal(changelog.TrimEnd(), fixture.Remote("master", "CHANGELOG.md"));
    }

    public void Dispose() => fixture.Dispose();

    private sealed class Provider(string notes) : IReleaseNotesProvider
    {
        public string Notes { get; set; } = notes;

        public List<ReleaseNotesRequest> Requests { get; } = [];

        public string Generate(ReleaseNotesRequest request)
        {
            Requests.Add(request);
            return Notes;
        }
    }
}
