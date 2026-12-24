using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Build provenance attestations: the publish phase records the attestation that the workflow created and refuses to publish without one when asked, and <c>npr verify --attestations build-provenance</c> checks them with <c>gh attestation verify</c>.
/// </summary>
public sealed class AttestationTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "npr-release");

    private string Log => Path.Combine(fixture.Git.Temporary, "attest.txt");

    [Fact]
    public void RecordsTheAttestationOfThePublishedFiles()
    {
        fixture.Commit("npr.json", """{ "validation": [], "package-command": ["git", "--version"], "artifact-check-command": ["git", "--version"], "assets": ["Widget/Widget.cs"] }""");
        var prepared = fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory);
        Assert.True(prepared.Code == 0, prepared.Error);

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance", "--attestation-id", "42", "--attestation-url", "https://github.com/example/widget/attestations/42");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var attestation = Assert.Single(json.RootElement.GetProperty("attestations").EnumerateArray());
        Assert.Equal("build-provenance", attestation.GetProperty("kind").GetString());
        Assert.Equal("42", attestation.GetProperty("id").GetString());
        Assert.Equal("https://github.com/example/widget/attestations/42", attestation.GetProperty("url").GetString());
        Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", "Widget.cs", "Example.Widget-1.2.3.assets.json"], attestation.GetProperty("subjects").EnumerateArray().Select(subject => subject.GetProperty("name").GetString()));
        Assert.Equal(PreparedRelease.Sha256(Path.Combine(ArtifactDirectory, "assets", "Widget.cs")), attestation.GetProperty("subjects")[2].GetProperty("sha256").GetString());
        Assert.Contains("The attestation 42 covers Example.Widget.1.2.3.nupkg, Example.Widget.1.2.3.snupkg, Widget.cs, Example.Widget-1.2.3.assets.json.", error, StringComparison.Ordinal);
        Assert.NotEmpty(fixture.Feed.Packages);
    }

    [Fact]
    public void RecordsNoAttestationWithoutOne()
    {
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.False(json.RootElement.TryGetProperty("attestations", out _));
    }

    [Fact]
    public void PublishesNothingWhenTheAttestationIsMissing()
    {
        fixture.Commit("npr.json", """{ "validation": [], "failure-command": ["git", "--version"] }""");
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("The release asked for build provenance attestations, but the workflow created none, so nothing is published.", error, StringComparison.Ordinal);
        Assert.Contains("Running git --version.", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void VerifiesTheAttestationOfEveryReleasedFile()
    {
        fixture.Commit("npr.json", """{ "validation": [], "github-repository": "example/widget", "package-command": ["git", "--version"], "artifact-check-command": ["git", "--version"], "assets": ["Widget/Widget.cs"] }""");
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        fixture.GhAttestationVerify = Recorder();

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", "Example.Widget-1.2.3.assets.json", "Widget.cs"], Assert.Single(json.RootElement.GetProperty("attestations").EnumerateArray(), kind => kind.GetProperty("kind").GetString() == "build-provenance").GetProperty("subjects").EnumerateArray().Select(subject => subject.GetProperty("name").GetString()));
        var lines = File.ReadAllLines(Log).Select(line => line.Trim()).ToList();
        Assert.Equal(4, lines.Count);
        Assert.Equal($"{Path.Combine(ArtifactDirectory, "packages", "Example.Widget.1.2.3.nupkg")} --repo example/widget --cert-identity-regex {Signer("example/widget")}", lines[0]);
        Assert.Contains("Verified the build provenance attestations of Example.Widget.1.2.3.nupkg, Example.Widget.1.2.3.snupkg, Example.Widget-1.2.3.assets.json, Widget.cs.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiesAttestationsOfTheActionsRepository()
    {
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/actions";
        fixture.GhAttestationVerify = Recorder();

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");

        Assert.True(code == 0, error);
        Assert.All(File.ReadAllLines(Log), line => Assert.EndsWith($"--repo example/actions --cert-identity-regex {Signer("example/actions")}", line.Trim(), StringComparison.Ordinal));
    }

    [Fact]
    public void AcceptsOnlyTheRepositoryAndTheReusableWorkflowAsSigners()
    {
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget.net";
        fixture.GhAttestationVerify = Recorder();

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");

        Assert.True(code == 0, error);
        var pattern = File.ReadAllLines(Log)[0].Trim().Split(" --cert-identity-regex ")[1];
        Assert.Matches(pattern, "https://github.com/Example/widget.net/.github/workflows/publish.yml@refs/heads/main");
        Assert.Matches(pattern, "https://github.com/dblock/nuget-package-release/.github/workflows/release.yml@refs/tags/v0.4.0");
        Assert.Matches(pattern, "https://github.com/dblock/nuget-package-release/.github/workflows/release.yml@0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a");
        Assert.DoesNotMatch(pattern, "https://github.com/example/widget-net/.github/workflows/publish.yml@refs/heads/main");
        Assert.DoesNotMatch(pattern, "https://github.com/example/widget.net-fork/.github/workflows/publish.yml@refs/heads/main");
        Assert.DoesNotMatch(pattern, "https://github.com/dblock/nuget-package-release/.github/workflows/test.yml@refs/heads/master");
        Assert.DoesNotMatch(pattern, "https://github.com/dblock/nuget-package-release/.github/workflows/release.yml.other.yml@refs/heads/master");
        Assert.DoesNotMatch(pattern, "https://github.com/dblock/nuget-package-release/.github/workflows/release.yml@other.yml@refs/heads/master");
        Assert.DoesNotMatch(pattern, "https://example.com/https://github.com/dblock/nuget-package-release/.github/workflows/release.yml@refs/heads/master");
    }

    [Fact]
    public void ReadsKindsSeparatedByCommasSpacesAndLineBreaks()
    {
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", " build-provenance,,\n\tbuild-provenance ", "--attestation-id", "42");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("build-provenance", Assert.Single(json.RootElement.GetProperty("attestations").EnumerateArray()).GetProperty("kind").GetString());
    }

    [Fact]
    public void VerifiesNoAttestationsWithAnEmptyList()
    {
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.False(json.RootElement.TryGetProperty("attestations", out _));
        Assert.DoesNotContain("attestation", error, StringComparison.Ordinal);
    }

    [Fact]
    public void RecordsAnAttestationWithoutAUrl()
    {
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance", "--attestation-id", "42");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var attestation = Assert.Single(json.RootElement.GetProperty("attestations").EnumerateArray());
        Assert.Equal("42", attestation.GetProperty("id").GetString());
        Assert.False(attestation.TryGetProperty("url", out _));
    }

    [Fact]
    public void TreatsAnEmptyAttestationIdAsMissing()
    {
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory).Code);

        var (code, _, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance", "--attestation-id", "");

        Assert.Equal(1, code);
        Assert.Contains("but the workflow created none", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void FailsForAFileWithoutAnAttestation()
    {
        fixture.Commit("npr.json", """{ "validation": [], "github-repository": "example/widget" }""");
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        fixture.Feed.Requests.Clear();

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("Example.Widget.1.2.3.nupkg has no valid build provenance attestation of example/widget.", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Requests);
    }

    [Fact]
    public void NeedsAGitHubRepositoryToVerifyAttestations()
    {
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");

        Assert.Equal(1, code);
        Assert.Equal("Checking attestations needs a GitHub repository. Set \"github-repository\" in npr.json.\n", error);
    }

    [Theory]
    [InlineData("--attestations does not work with release without --phase.", "release", "--attestations", "build-provenance")]
    [InlineData("--attestation-id and --attestation-url work only with release --phase publish.", "release", "--phase", "prepare", "--attestation-id", "1")]
    [InlineData("--attestation-id and --attestation-url work only with release --phase publish.", "verify", "--release-version", "1.2.3", "--artifact-directory", "a", "--attestation-id", "1")]
    [InlineData("--attestations needs a value.", "verify", "--attestations")]
    [InlineData("--attestations is given more than once.", "verify", "--attestations", "build-provenance", "--attestations", "build-provenance")]
    [InlineData("--attestations must list build-provenance or sbom, not true.", "release", "--phase", "publish", "--artifact-directory", "a", "--attestations", "true")]
    [InlineData("--attestations must list build-provenance or sbom, not slsa.", "verify", "--release-version", "1.2.3", "--artifact-directory", "a", "--attestations", "build-provenance,slsa")]
    [InlineData("--sbom-attestation-id and --sbom-attestation-url work only with release --phase publish.", "release", "--phase", "prepare", "--sbom-attestation-id", "1")]
    [InlineData("--sbom-attestation-id and --sbom-attestation-url need --attestations sbom.", "release", "--phase", "publish", "--artifact-directory", "a", "--attestations", "build-provenance", "--sbom-attestation-id", "1")]
    [InlineData("--attestation-id and --attestation-url need --attestations build-provenance.", "release", "--phase", "publish", "--artifact-directory", "a", "--attestations", "sbom", "--attestation-id", "1")]
    [InlineData("--sbom-attestation-url needs --sbom-attestation-id.", "release", "--phase", "publish", "--artifact-directory", "a", "--attestations", "sbom", "--sbom-attestation-url", "https://example.com")]
    [InlineData("--attestation-id and --attestation-url need --attestations build-provenance.", "release", "--phase", "publish", "--artifact-directory", "a", "--attestation-id", "1")]
    [InlineData("--attestation-id and --attestation-url need --attestations build-provenance.", "release", "--phase", "publish", "--artifact-directory", "a", "--attestations", "", "--attestation-url", "https://example.com")]
    [InlineData("--attestation-url needs --attestation-id.", "release", "--phase", "publish", "--artifact-directory", "a", "--attestations", "build-provenance", "--attestation-url", "https://example.com")]
    public void RejectsInvalidArguments(string message, params string[] args)
    {
        var (code, output, error) = fixture.Cli(args);

        Assert.Equal(NprCli.UsageError, code);
        Assert.Empty(output);
        Assert.Equal($"{message}\n{NprCli.Usage}\n", error);
    }

    public void Dispose() => fixture.Dispose();

    // The workflows of the repository and the reusable workflow may sign.
    private static string Signer(string repository) =>
        $@"(?i)^https://github\.com/({repository}/|dblock/nuget-package-release/\.github/workflows/release\.yml@(refs/.*|[0-9a-f]+)$)";

    // A Git alias runs a shell command with the arguments appended, so it records them on every platform.
    private IReadOnlyList<string> Recorder() =>
        ["git", "-c", $"alias.attest=!f() {{ echo \"$*\" >> '{Log.Replace('\\', '/')}'; }}; f", "attest"];
}
