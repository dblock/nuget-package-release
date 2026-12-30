using System.IO.Compression;
using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases in two phases through the command line, as the action runs them around the upload of the release artifact.
/// </summary>
public sealed class NprCliPhaseTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "npr-release");

    [Fact]
    public void PreparesThenPublishesAfterVerifyingTheArtifact()
    {
        UseActions();

        var (code, output, error) = fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory);
        Assert.True(code == 0, error);
        using (var prepared = JsonDocument.Parse(output))
        {
            Assert.Equal("prepare", prepared.RootElement.GetProperty("phase").GetString());
            Assert.Equal("pending", prepared.RootElement.GetProperty("verification").GetString());
        }

        Assert.Empty(fixture.Feed.Packages);
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-3", Zip(ArtifactDirectory));

        (code, output, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--artifact-id", artifact.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Assert.True(code == 0, error);
        using var published = JsonDocument.Parse(output);
        Assert.Equal("publish", published.RootElement.GetProperty("phase").GetString());
        Assert.Equal("verified", published.RootElement.GetProperty("verification").GetString());
        Assert.Contains("Verified the artifact npr-release-1000-3 against the prepared files.", error, StringComparison.Ordinal);
        Assert.NotEmpty(fixture.Feed.Packages);
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.2.3"));
    }

    [Fact]
    public void PublishesTheNotesKeptInTheTag()
    {
        UseActions();
        fixture.Commit("npr.json", """{ "validation": [], "changelog-format": "github-release-notes" }""");
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-3", Zip(ArtifactDirectory));
        var generated = fixture.GitHub.GeneratedNotesRequests.Count;

        var (code, _, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--artifact-id", artifact.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Assert.True(code == 0, error);
        Assert.Equal(generated, fixture.GitHub.GeneratedNotesRequests.Count);
        Assert.StartsWith(fixture.GitHub.PullRequestNotes.Trim(), fixture.GitHub.Releases["v1.2.3"].Body, StringComparison.Ordinal);
    }

    [Fact]
    public void FailsInActionsWithoutTheArtifact()
    {
        UseActions();
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("needs the --artifact-id of the uploaded release artifact", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void PublishesWithoutAnArtifactOutsideActions()
    {
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, _, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.DoesNotContain("Verified the artifact", error, StringComparison.Ordinal);
        Assert.NotEmpty(fixture.Feed.Packages);
    }

    [Fact]
    public void NeedsAWorkflowRunToVerifyAnArtifact()
    {
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, _, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--artifact-id", "7");

        Assert.Equal(1, code);
        Assert.EndsWith("--artifact-id needs a GitHub Actions run, with GITHUB_REPOSITORY, GITHUB_RUN_ID, and GITHUB_RUN_ATTEMPT.\n", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    public void Dispose() => fixture.Dispose();

    private void UseActions()
    {
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        fixture.Environment["GITHUB_RUN_ID"] = "1000";
        fixture.Environment["GITHUB_RUN_ATTEMPT"] = "3";
    }

    internal static byte[] Zip(string artifacts)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in PreparedRelease.Read(artifacts).Paths)
            {
                archive.CreateEntryFromFile(Path.Combine(artifacts, path), path);
            }
        }

        return stream.ToArray();
    }
}
