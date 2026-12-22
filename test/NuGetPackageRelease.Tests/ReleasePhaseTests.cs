using System.IO.Compression;
using System.Net;
using System.Text;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases in two phases: the prepare phase keeps the packages and their manifest, and the publish phase checks them and the preserved artifact before it publishes them without packing again.
/// </summary>
public sealed class ReleasePhaseTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();
    private readonly HttpClient http;

    public ReleasePhaseTests() => http = new HttpClient(fixture.GitHub);

    private Configuration Config { get; } = new() { Validation = [], ArtifactCheckCommand = ["git", "--version"], Assets = ["Widget/Widget.cs"] };

    [Fact]
    public void PublishesThePreparedFilesWithoutPackingAgain()
    {
        var prepared = fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        var packed = File.ReadAllBytes(Path.Combine(artifacts, "packages", "Example.Widget.1.2.3.nupkg"));
        fixture.Progress.Clear();

        var result = Publish(artifacts);

        Assert.Equal("pending", prepared.Packages[0].Outcome);
        Assert.Equal(["published", "published"], result.Packages.Select(package => package.Outcome));
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Equal(packed, fixture.Feed.Packages[("example.widget", "1.2.3")]);
        Assert.Equal(["Example.Widget-1.2.3.assets.json", "Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", "Widget.cs"], fixture.GitHub.Releases["v1.2.3"].Assets.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("Publishing the prepared v1.2.3 without packing again.", fixture.Progress);
        Assert.DoesNotContain(fixture.Progress, message => message.StartsWith("Packed ", StringComparison.Ordinal));
        Assert.Equal("Release 1.2.3.", fixture.Subject("v1.2.3"));
        Assert.Equal("Prepare for 1.2.4 development.", fixture.Subject("master"));
        Assert.Equal("- A widget.", fixture.GitHub.Releases["v1.2.3"].Body.Trim());
    }

    [Fact]
    public void KeepsAManifestOfThePreparedFiles()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);

        var prepared = PreparedRelease.Read(fixture.Artifacts);

        Assert.Equal("v1.2.3", prepared.Tag);
        Assert.Equal("master", prepared.Branch);
        Assert.Equal(fixture.Git.Git.LocalTag("v1.2.3"), prepared.Commit);
        Assert.Equal("assets/Example.Widget-1.2.3.assets.json", prepared.Inventory);
        Assert.Equal(["packages/Example.Widget.1.2.3.nupkg", "packages/Example.Widget.1.2.3.snupkg", "assets/Widget.cs", "assets/Example.Widget-1.2.3.assets.json", "release.bundle", "release.json"], prepared.Paths);
        Assert.Equal(PreparedRelease.Sha256(Path.Combine(fixture.Artifacts, "release.bundle")), prepared.Files.Single(file => file.Path == "release.bundle").Sha256);
    }

    [Fact]
    public void RunsTheSuccessCallbacksOnlyAfterThePublishPhase()
    {
        var successes = 0;
        var failures = 0;
        var hooks = new LifecycleHooks().OnSuccess(_ => successes++).OnFailure(_ => failures++);

        fixture.Run(ReleaseMode.PreparePhase, Config, hooks);
        Assert.Equal(0, successes);
        Publish(fixture.Artifacts, hooks: hooks);

        Assert.Equal(1, successes);
        Assert.Equal(0, failures);
    }

    [Fact]
    public void RunsTheFailureCallbacksWhenThePreparePhaseFails()
    {
        Exception? seen = null;
        fixture.Git.Run("switch", "--quiet", "--create", "feature");

        var error = fixture.Fails(ReleaseMode.PreparePhase, Config, new LifecycleHooks().OnFailure(failure => seen = failure));

        Assert.Same(error, seen);
    }

    [Fact]
    public void RunsTheFailureCallbacksWhenThePublishPhaseFails()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-1", Zip(artifacts, skip: "release.json"));
        Exception? seen = null;
        var successes = 0;

        var error = Assert.Throws<ReleaseException>(() => Publish(artifacts, new PreservedArtifact(fixture.GitHub.Client(http), artifact.Id, 1000, 1), new LifecycleHooks().OnFailure(failure => seen = failure).OnSuccess(_ => successes++)));

        Assert.Same(error, seen);
        Assert.Equal(0, successes);
    }

    [Fact]
    public void FailsWithoutTheArtifactWhenOneIsRequired()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        Exception? seen = null;
        var options = fixture.Options(Config, new LifecycleHooks().OnFailure(failure => seen = failure)) with { ArtifactDirectory = Path.Combine(fixture.Git.Temporary, "artifacts-1"), RequirePreservedArtifact = true };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.PublishPhase));

        Assert.Equal("The publish phase in GitHub Actions needs the --artifact-id of the uploaded release artifact, so nothing is published. Check that the upload step succeeded.", error.Message);
        Assert.Same(error, seen);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void FailsWithoutAPreparedTagAtHead()
    {
        var artifacts = Path.Combine(fixture.Git.Temporary, "empty");

        var error = Assert.Throws<ReleaseException>(() => Publish(artifacts));

        Assert.Equal("The tag v1.2.3 is not at HEAD. Run npr release --phase prepare in this checkout first.", error.Message);
    }

    [Fact]
    public void FailsWithoutAManifest()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        File.Delete(Path.Combine(artifacts, "release.json"));

        var error = Assert.Throws<ReleaseException>(() => Publish(artifacts));

        Assert.Equal($"The artifact directory {artifacts} has no release.json. Pass the artifact directory of npr release --phase prepare.", error.Message);
    }

    [Fact]
    public void FailsForTheArtifactsOfAnotherRelease()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        var manifest = Path.Combine(artifacts, "release.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"branch\": \"master\"", "\"branch\": \"main\"", StringComparison.Ordinal));

        var error = Assert.Throws<ReleaseException>(() => Publish(artifacts));

        Assert.StartsWith($"The artifact directory {artifacts} has v1.2.3 at ", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(" on master.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"version": "1.2.3"}""")]
    [InlineData("""{"version": "1.2.3", "tag": "v1.2.3", "commit": "c", "branch": "master", "files": [{"path": "../outside", "size": 1, "sha256": "0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"version": "1.2.3", "tag": "v1.2.3", "commit": "c", "branch": "master", "files": [{"path": "release.bundle", "size": 1, "sha256": "0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"version": "1.2.3", "tag": "v1.2.3", "commit": "c", "branch": "master", "files": [{"path": "release.bundle", "size": 1, "sha256": "00"}]}""")]
    [InlineData("""{"version": "1.2.3", "tag": "v1.2.3", "commit": "c", "branch": "master", "files": [{"path": "release.bundle", "size": 1.5, "sha256": "0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("not json")]
    public void RejectsAnInvalidManifest(string json)
    {
        var artifacts = Path.Combine(fixture.Git.Temporary, "invalid");
        Directory.CreateDirectory(artifacts);
        File.WriteAllText(Path.Combine(artifacts, "release.json"), json);

        Assert.Throws<ReleaseException>(() => PreparedRelease.Read(artifacts));
    }

    [Fact]
    public void FailsWhenAPreparedPackageChanged()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        File.AppendAllText(Path.Combine(artifacts, "packages", "Example.Widget.1.2.3.nupkg"), "changed");

        var error = Assert.Throws<ReleaseException>(() => Publish(artifacts));

        Assert.Equal("The prepared file packages/Example.Widget.1.2.3.nupkg is missing or changed after the prepare phase.", error.Message);
        Assert.Empty(fixture.Feed.Packages);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void FailsWhenAFileWasAdded()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        File.WriteAllText(Path.Combine(artifacts, "assets", "extra.txt"), "extra");

        var error = Assert.Throws<ReleaseException>(() => Publish(artifacts));

        Assert.Equal("The artifact directory has assets/extra.txt, which the prepare phase did not keep.", error.Message);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void VerifiesThePreservedArtifactBeforePublishing()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-2", Zip(artifacts));

        File.WriteAllText(Path.Combine(artifacts, "preserved.zip"), "left by a stopped run");

        var result = Publish(artifacts, new PreservedArtifact(fixture.GitHub.Client(http), artifact.Id, 1000, 2));

        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Contains("Verified the artifact npr-release-1000-2 against the prepared files.", fixture.Progress);
        Assert.False(File.Exists(Path.Combine(artifacts, "preserved.zip")));
    }

    [Fact]
    public void AcceptsDirectoryEntriesInThePreservedArtifact()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-1", Zip(artifacts, archive => archive.CreateEntry("packages/")));

        Publish(artifacts, new PreservedArtifact(fixture.GitHub.Client(http), artifact.Id, 1000, 1));

        Assert.NotEmpty(fixture.Feed.Packages);
    }

    public static TheoryData<string, string> ArtifactProblems => new()
    {
        { "name", "The artifact {id} is npr-release-1000-9 of run 1000, not npr-release-1000-1 of this run." },
        { "run", "The artifact {id} is npr-release-1000-1 of run 999, not npr-release-1000-1 of this run." },
        { "expired", "The artifact npr-release-1000-1 has expired." },
        { "empty", "The artifact npr-release-1000-1 is empty or larger than 1073741824 bytes." },
        { "digest", "The artifact npr-release-1000-1 differs from the size or digest that GitHub lists." },
        { "size", "The artifact npr-release-1000-1 differs from the size or digest that GitHub lists." },
        { "extra", "The artifact npr-release-1000-1 has packages/extra.nupkg, which the prepare phase did not keep." },
        { "missing", "The artifact npr-release-1000-1 has no release.json." },
        { "different", "The artifact npr-release-1000-1 has a different release.bundle than the prepare phase kept." },
        { "zip", "The artifact npr-release-1000-1 is not a valid ZIP." },
    };

    [Theory]
    [MemberData(nameof(ArtifactProblems))]
    public void PublishesNothingWhenThePreservedArtifactDiffers(string problem, string message)
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifacts = fixture.Artifacts;
        var bytes = problem switch
        {
            "extra" => Zip(artifacts, archive => Add(archive, "packages/extra.nupkg", "extra")),
            "missing" => Zip(artifacts, skip: "release.json"),
            "different" => Zip(artifacts, archive => Add(archive, "release.bundle", "different"), skip: "release.bundle"),
            "zip" => Encoding.UTF8.GetBytes("not a zip"),
            _ => Zip(artifacts),
        };
        var artifact = fixture.GitHub.AddArtifact(problem == "name" ? "npr-release-1000-9" : "npr-release-1000-1", bytes, problem == "run" ? 999 : 1000);
        artifact.Expired = problem == "expired";
        artifact.Size = problem switch { "empty" => 0, "size" => bytes.Length + 1, _ => bytes.Length };
        artifact.Digest = problem == "digest" ? "sha256:0000" : artifact.Digest;
        fixture.Sleeps.Clear();

        var error = Assert.Throws<ReleaseException>(() => Publish(artifacts, new PreservedArtifact(fixture.GitHub.Client(http), artifact.Id, 1000, 1)));

        Assert.Equal(message.Replace("{id}", artifact.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), error.Message);
        Assert.Empty(fixture.Sleeps);
        Assert.Empty(fixture.Feed.Packages);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Theory]
    [InlineData("/actions/artifacts/{id}")]
    [InlineData("/actions/artifacts/{id}/zip")]
    public void WaitsForGitHubToFindThePreservedArtifact(string lookup)
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-1", Zip(fixture.Artifacts));
        var path = lookup.Replace("{id}", artifact.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var misses = 5;
        fixture.GitHub.Fail = request => request.RequestUri!.AbsolutePath.EndsWith(path, StringComparison.Ordinal) && misses-- > 0 ? HttpStatusCode.NotFound : null;
        fixture.Sleeps.Clear();

        Publish(fixture.Artifacts, new PreservedArtifact(fixture.GitHub.Client(http), artifact.Id, 1000, 1));

        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(5), 5), fixture.Sleeps.Take(5));
        Assert.NotEmpty(fixture.Feed.Packages);
    }

    [Theory]
    [InlineData("/actions/artifacts/{id}", HttpStatusCode.NotFound, 6)]
    [InlineData("/actions/artifacts/{id}/zip", HttpStatusCode.NotFound, 6)]
    [InlineData("/actions/artifacts/{id}", HttpStatusCode.Unauthorized, 1)]
    [InlineData("/actions/artifacts/{id}", HttpStatusCode.Forbidden, 1)]
    [InlineData("/actions/artifacts/{id}/zip", HttpStatusCode.Unauthorized, 1)]
    [InlineData("/actions/artifacts/{id}/zip", HttpStatusCode.Forbidden, 1)]
    public void GivesUpOnThePreservedArtifact(string lookup, HttpStatusCode status, int tries)
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-1", Zip(fixture.Artifacts));
        var path = lookup.Replace("{id}", artifact.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var requests = 0;
        fixture.GitHub.Fail = request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith(path, StringComparison.Ordinal))
            {
                return null;
            }

            requests++;
            return status;
        };
        fixture.Sleeps.Clear();

        var error = Assert.Throws<ReleaseException>(() => Publish(fixture.Artifacts, new PreservedArtifact(fixture.GitHub.Client(http), artifact.Id, 1000, 1)));

        Assert.Contains($"{path} failed with {(int)status}", error.Message, StringComparison.Ordinal);
        Assert.Equal(tries, requests);
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(5), tries - 1), fixture.Sleeps);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void FailsForAMissingArtifact()
    {
        fixture.Run(ReleaseMode.PreparePhase, Config);

        var error = Assert.Throws<ReleaseException>(() => Publish(fixture.Artifacts, new PreservedArtifact(fixture.GitHub.Client(http), 42, 1000, 1)));

        Assert.StartsWith("GET https://api.example.com/repos/example/widget/actions/artifacts/42 failed with 404", error.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        http.Dispose();
        fixture.Dispose();
    }

    private ReleaseResult Publish(string artifacts, PreservedArtifact? preserved = null, LifecycleHooks? hooks = null) =>
        new ReleaseEngine(fixture.Options(Config, hooks) with { ArtifactDirectory = artifacts, PreservedArtifact = preserved }).Run(ReleaseMode.PublishPhase);

    // Like upload-artifact, the ZIP holds the kept files relative to the artifact directory.
    private static byte[] Zip(string artifacts, Action<ZipArchive>? change = null, string? skip = null)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in PreparedRelease.Read(artifacts).Paths.Where(path => path != skip))
            {
                archive.CreateEntryFromFile(Path.Combine(artifacts, path), path, CompressionLevel.NoCompression);
            }

            change?.Invoke(archive);
        }

        return stream.ToArray();
    }

    private static void Add(ZipArchive archive, string name, string contents)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(contents);
    }
}
