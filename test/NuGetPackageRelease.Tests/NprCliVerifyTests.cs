using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Read-only verification of a released version through the command line, against the simulated nuget.org.
/// </summary>
public sealed class NprCliVerifyTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "cli-artifacts");

    private string PackagePath => Path.Combine(ArtifactDirectory, "packages", "Example.Widget.1.2.3.nupkg");

    [Fact]
    public void VerifiesAReleaseAfterTheVersionAdvanced()
    {
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        Assert.Contains("1.2.4", File.ReadAllText(Path.Combine(fixture.Git.Path, "Directory.Build.props")), StringComparison.Ordinal);
        fixture.Feed.Requests.Clear();
        fixture.GitHub.Requests.Clear();
        fixture.Environment.Clear();

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var result = json.RootElement;
        Assert.Equal("verify", result.GetProperty("operation").GetString());
        Assert.Equal("v1.2.3", result.GetProperty("tag").GetString());
        Assert.Equal(fixture.Git.Git.RemoteTag("origin", "v1.2.3"), result.GetProperty("commit").GetString());
        Assert.Equal(["verified", "not-checked"], result.GetProperty("packages").EnumerateArray().Select(package => package.GetProperty("outcome").GetString()));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("next-version").ValueKind);
        Assert.Equal("verified", result.GetProperty("verification").GetString());
        Assert.Equal(1, result.GetProperty("attempts").GetInt32());
        Assert.Contains("nuget.org serves every package with the released contents.", error, StringComparison.Ordinal);
        Assert.Equal(["GET /flat/example.widget/index.json", "GET /flat/example.widget/1.2.3/example.widget.1.2.3.nupkg"], fixture.Feed.Requests);
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void WaitsForAVersionThatAppearsLate()
    {
        Prepare();
        fixture.Feed.HiddenLookups = 2;
        fixture.Feed.Publish(PackagePath);

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(3, json.RootElement.GetProperty("attempts").GetInt32());
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], fixture.Sleeps);
    }

    [Fact]
    public void FailsWhenTheVersionNeverAppears()
    {
        Prepare();
        fixture.Commit("npr.json", """{ "verification-attempts": 2, "verification-delay-seconds": 1 }""");

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("not-visible", json.RootElement.GetProperty("verification").GetString());
        Assert.Equal(["not-verified", "not-checked"], json.RootElement.GetProperty("packages").EnumerateArray().Select(package => package.GetProperty("outcome").GetString()));
        Assert.Equal(2, json.RootElement.GetProperty("attempts").GetInt32());
        Assert.Contains("nuget.org did not serve Example.Widget 1.2.3 after 2 attempts.", error, StringComparison.Ordinal);
        Assert.Equal([TimeSpan.FromSeconds(1)], fixture.Sleeps);
    }

    [Fact]
    public void FailsWhenNuGetServesOtherContents()
    {
        Prepare();
        fixture.Feed.Publish(PackageFixture.WritePackage(Path.Combine(fixture.Git.Temporary, "other"), "Example.Widget.1.2.3.nupkg", "Example.Widget", "1.2.3"));

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal("nuget.org already has Example.Widget 1.2.3 with other contents. nuget.org never replaces a version, so release a new version instead.\n", error);
    }

    [Fact]
    public void RequiresTheRemoteTag()
    {
        Assert.Equal(0, fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Equal("origin has no tag v1.2.3.\n", error);
        Assert.Empty(fixture.Feed.Requests);
    }

    [Fact]
    public void RequiresTheRetainedPackages()
    {
        Prepare();
        var other = Path.Combine(fixture.Git.Temporary, "other-artifacts");

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", other);

        Assert.Equal(1, code);
        Assert.Equal($"The artifact directory {other} has no packages directory. Pass the artifact directory of the release.\n", error);
    }

    [Fact]
    public void RequiresPackagesOfTheVersion()
    {
        Prepare();
        fixture.Git.Run("tag", "v1.2.4");
        fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.2.4");

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.4", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.StartsWith("Example.Widget.1.2.3.nupkg has version 1.2.3", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Requests);
    }

    public void Dispose() => fixture.Dispose();

    private void Prepare()
    {
        Assert.Equal(0, fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory).Code);
        fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.2.3");
    }
}
