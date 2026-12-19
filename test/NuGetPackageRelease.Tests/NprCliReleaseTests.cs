using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Whole releases through the command line, against the simulated nuget.org and GitHub.
/// </summary>
public sealed class NprCliReleaseTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "cli-artifacts");

    [Fact]
    public void ReleasesInGitHubActions()
    {
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        fixture.Environment["RUNNER_TEMP"] = fixture.Git.Temporary;

        var (code, output, error) = fixture.Cli("release");

        Assert.Equal(0, code);
        using var json = JsonDocument.Parse(output);
        var result = json.RootElement;
        Assert.Equal("release", result.GetProperty("operation").GetString());
        Assert.Equal("1.2.3", result.GetProperty("version").GetString());
        Assert.Equal("v1.2.3", result.GetProperty("tag").GetString());
        Assert.Equal(fixture.Git.Git.RemoteTag("origin", "v1.2.3"), result.GetProperty("commit").GetString());
        Assert.Equal("1.2.4", result.GetProperty("next-version").GetString());
        Assert.Equal(fixture.Git.Git.RemoteBranch("origin", "master"), result.GetProperty("development-commit").GetString());
        Assert.Equal("verified", result.GetProperty("verification").GetString());
        Assert.Equal(1, result.GetProperty("attempts").GetInt32());
        Assert.StartsWith(Path.Combine(fixture.Git.Temporary, "npr-"), result.GetProperty("artifact-directory").GetString(), StringComparison.Ordinal);
        var packages = result.GetProperty("packages").EnumerateArray().ToList();
        Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg"], packages.Select(package => package.GetProperty("file-name").GetString()));
        Assert.All(packages, package => Assert.Equal("published", package.GetProperty("outcome").GetString()));
        Assert.All(packages, package => Assert.Equal("Example.Widget", package.GetProperty("id").GetString()));
        Assert.All(packages, package => Assert.Matches("^[0-9a-f]{64}$", package.GetProperty("content-digest").GetString()));
        Assert.Contains("Pushed master and v1.2.3 to origin.", error, StringComparison.Ordinal);
        Assert.Equal(["api-key", "api-key"], fixture.Feed.ApiKeys);
        Assert.Equal(2, fixture.GitHub.Releases["v1.2.3"].Assets.Count);
        Assert.Equal("github-actions[bot]", fixture.Git.Runner.Check(["git", "--git-dir", fixture.Git.Remote, "log", "-1", "--format=%an", "v1.2.3"], fixture.Git.Temporary).Trim());
    }

    [Fact]
    public void PreparesWithoutCredentialsOrServices()
    {
        fixture.Environment.Clear();

        var (code, output, error) = fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(0, code);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("prepare", json.RootElement.GetProperty("operation").GetString());
        Assert.Equal("pending", json.RootElement.GetProperty("verification").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("development-commit").ValueKind);
        Assert.Equal(ArtifactDirectory, json.RootElement.GetProperty("artifact-directory").GetString());
        Assert.True(File.Exists(Path.Combine(ArtifactDirectory, "packages", "Example.Widget.1.2.3.nupkg")));
        Assert.NotNull(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.DoesNotContain("GitHub", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Requests);
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void PreparesInAFreshTemporaryDirectory()
    {
        fixture.Environment["RUNNER_TEMP"] = string.Empty;

        var (code, output, error) = fixture.Cli("prepare");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var artifacts = json.RootElement.GetProperty("artifact-directory").GetString()!;
        try
        {
            Assert.Equal(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(Path.GetDirectoryName(artifacts)!) + Path.DirectorySeparatorChar);
            Assert.Matches("^npr-[0-9a-f]{32}$", Path.GetFileName(artifacts));
            Assert.True(File.Exists(Path.Combine(artifacts, "packages", "Example.Widget.1.2.3.nupkg")));
        }
        finally
        {
            Directory.Delete(artifacts, recursive: true);
        }
    }

    [Fact]
    public void ReportsAMissingRemote()
    {
        fixture.Commit("npr.json", """{ "remote": "upstream" }""");

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("upstream is not on GitHub, so the release has no GitHub Release.", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Requests);
    }

    [Fact]
    public void ReleasesWithoutAGitHubRemote()
    {
        var (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(0, code);
        Assert.Contains("origin is not on GitHub, so the release has no GitHub Release.", error, StringComparison.Ordinal);
        Assert.Empty(fixture.GitHub.Requests);
        Assert.Equal(fixture.Git.Git.Commit("v1.2.3^{commit}"), fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void ReadsTheConfigurationFile()
    {
        fixture.Commit("ci/release.json", """{ "destinations": ["nuget"], "next-version": "disabled", "validation": [] }""");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";

        var (code, output, error) = fixture.CliIn(Path.Combine(fixture.Git.Path, "Widget"), "release", "--root", "..", "--config", "ci/release.json", "--artifact-directory", "../cli-artifacts");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("next-version").ValueKind);
        Assert.Equal(ArtifactDirectory, json.RootElement.GetProperty("artifact-directory").GetString());
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void ReleasesAnOverriddenVersion()
    {
        var (code, output, error) = fixture.Cli("release", "--release-version", "1.3.0", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("1.3.0", json.RootElement.GetProperty("version").GetString());
        Assert.Equal("1.3.1", json.RootElement.GetProperty("next-version").GetString());
    }

    [Fact]
    public void PublishesWithTrustedPublishing()
    {
        fixture.Environment.Remove("NUGET_API_KEY");
        fixture.Environment["NUGET_USER"] = "example";
        fixture.Environment["ACTIONS_ID_TOKEN_REQUEST_URL"] = "https://token.example.com/token?run=1";
        fixture.Environment["ACTIONS_ID_TOKEN_REQUEST_TOKEN"] = "request-token";

        var (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.Equal(["/token?run=1&audience=https%3A%2F%2Fwww.nuget.org Bearer request-token"], fixture.TokenRequests);
        Assert.Contains("POST /api/v2/token", fixture.Feed.Requests);
        Assert.Equal(["short-lived", "short-lived"], fixture.Feed.ApiKeys);
    }

    [Fact]
    public void FailsWithoutNuGetCredentials()
    {
        fixture.Environment.Remove("NUGET_API_KEY");

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.EndsWith("Publishing needs NUGET_USER for trusted publishing, or NUGET_API_KEY.\n", error, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void FailsWithoutAGitHubToken()
    {
        fixture.Environment.Remove("GH_TOKEN");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";

        var (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Equal("GitHub authentication needs GH_TOKEN, GITHUB_TOKEN, or gh auth login.\n", error);
        Assert.Empty(fixture.Feed.Requests);
    }

    [Fact]
    public void ReportsAMissingConfigurationFile()
    {
        var (code, _, error) = fixture.Cli("prepare", "--config", "missing.json");

        Assert.Equal(1, code);
        Assert.Equal("The configuration file \"missing.json\" does not exist.\n", error);
    }

    public void Dispose() => fixture.Dispose();
}
