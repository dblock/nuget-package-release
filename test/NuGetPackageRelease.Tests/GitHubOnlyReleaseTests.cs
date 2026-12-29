using System.IO.Compression;
using System.Text.Json;

namespace NuGetPackageRelease.Tests;

public sealed class GitHubOnlyReleaseTests : IDisposable
{
    private static readonly Configuration GitHubOnly = new() { Destinations = [Destination.GitHub], Validation = [] };

    private readonly ReleaseFixture fixture = new();

    public void Dispose() => fixture.Dispose();

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "kept");

    [Fact]
    public void ReleasesOnlyOnGitHub()
    {
        var result = fixture.Run(config: GitHubOnly);

        Assert.Equal(VerificationStatus.Pending, result.Verification);
        Assert.All(result.Packages, package => Assert.Equal("skipped", package.Outcome));
        Assert.Empty(fixture.Feed.Packages);
        Assert.Equal(0, fixture.ApiKeyCalls);
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.2.3"));
        Assert.Equal("1.2.4", result.NextVersion?.ToString());
    }

    [Fact]
    public void NeedsNoNuGetCredentialsInAPreflight()
    {
        var checks = new ReleaseEngine(fixture.Options(GitHubOnly) with { CredentialsCheck = () => throw new ReleaseException("No credentials.") }).Preflight().Checks;

        Assert.Contains("The release publishes nothing to nuget.org, so it needs no nuget.org credentials.", checks);
    }

    [Fact]
    public void RefusesARemoteThatIsNotOnGitHubBeforeItChangesAnything()
    {
        var head = fixture.Git.Run("rev-parse", "HEAD");

        var release = Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(GitHubOnly) with { Host = null }).Run(ReleaseMode.Release));
        var preflight = Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(GitHubOnly) with { Host = null }).Preflight());

        Assert.Contains("the release needs a GitHub Release", release.Message, StringComparison.Ordinal);
        Assert.Contains("the release needs a GitHub Release", preflight.Message, StringComparison.Ordinal);
        Assert.Equal(head, fixture.Git.Run("rev-parse", "HEAD"));
    }

    [Fact]
    public void VerifiesWithoutLookingAtNuGet()
    {
        fixture.Commit("npr.json", """{ "destinations": ["github"], "github-repository": "example/widget" }""");
        var released = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);
        Assert.True(released.Code == 0, released.Error);

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.Contains("1.2.3 is not published to nuget.org, so there is nothing to look up there.", error, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("pending", json.RootElement.GetProperty("verification").GetString());
        Assert.All(json.RootElement.GetProperty("packages").EnumerateArray(), package => Assert.Equal("not-checked", package.GetProperty("outcome").GetString()));
    }

    [Fact]
    public void VerifiesAChannelBuildAgainstTheDestinationsOfItsChannel()
    {
        fixture.Commit("npr.json", """{ "channels": { "next": {} }, "github-repository": "example/widget" }""");
        var released = fixture.Cli("release", "--release-version", "next", "--artifact-directory", ArtifactDirectory);
        Assert.True(released.Code == 0, released.Error);
        using var release = JsonDocument.Parse(released.Output);
        var version = release.RootElement.GetProperty("version").GetString()!;

        var (code, _, error) = fixture.Cli("verify", "--release-version", version, "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.Contains($"{version} is not published to nuget.org", error, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsTheAttachedPackagesOnARerun()
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Host, _ => throw new ReleaseException("Stopped."));
        fixture.Fails(config: GitHubOnly, hooks: hooks);
        var attached = fixture.GitHub.Releases["v1.2.3"].Assets.ToDictionary(asset => asset.Key, asset => asset.Value.Id);

        fixture.Run(config: GitHubOnly);

        Assert.Equal(attached, fixture.GitHub.Releases["v1.2.3"].Assets.ToDictionary(asset => asset.Key, asset => asset.Value.Id));
    }

    [Fact]
    public void NeverReplacesAnAttachedPackageWithOtherContents()
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Host, _ => throw new ReleaseException("Stopped."));
        fixture.Fails(config: GitHubOnly, hooks: hooks);
        var assets = fixture.GitHub.Releases["v1.2.3"].Assets;
        var name = assets.Keys.Single(key => key.EndsWith(".nupkg", StringComparison.Ordinal));
        using var stream = new MemoryStream();
        stream.Write(assets[name].Bytes);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.CreateEntry("lib/other.txt");
        }

        var changed = assets[name] with { Bytes = stream.ToArray() };
        assets[name] = changed;

        var error = fixture.Fails(config: GitHubOnly);

        Assert.Contains($"already has a package {name} with other contents", error.Message, StringComparison.Ordinal);
        Assert.Same(changed, assets[name]);
    }

    [Fact]
    public void VerifiesAReleaseNamedLikeAChannelAgainstItsOwnDestinations()
    {
        fixture.Commit("npr.json", """{ "channels": { "next": {} }, "github-repository": "example/widget" }""");
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "1.2.3-next.1", StringComparison.Ordinal));

        // The version of the version file is an ordinary prerelease, whatever channels exist.
        var released = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);
        Assert.True(released.Code == 0, released.Error);

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3-next.1", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("verified", json.RootElement.GetProperty("verification").GetString());
    }

    [Fact]
    public void VerifiesAgainstTheDestinationsOfTheReleaseCommit()
    {
        fixture.Commit("npr.json", """{ "github-repository": "example/widget" }""");
        var released = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);
        Assert.True(released.Code == 0, released.Error);
        fixture.Commit("npr.json", """{ "destinations": ["github"], "github-repository": "example/widget" }""");

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("verified", json.RootElement.GetProperty("verification").GetString());
    }
}
