using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Build provenance attestations of the container images of a release: the prepare phase records the digest that each registry will get, the publish phase refuses to push another, and <c>npr verify --attestations</c> checks the registry and the attestation.
/// </summary>
public sealed class ImageAttestationTests : IDisposable
{
    private const string Image = "registry.example.com/example/widget";

    private const string Json = """
        {"validation": [], "github-repository": "example/widget", "destinations": ["nuget", "github", "container"], "package-command": ["git", "--version"], "artifact-check-command": ["git", "--version"], "assets": ["out/*"],
         "containers": [{"registry": "registry.example.com", "repository": "example/widget", "images": ["*"],
                         "auth": "variables", "username-variable": "NPR_TEST_USER", "token-variable": "NPR_TEST_TOKEN"}]}
        """;

    private readonly ReleaseFixture fixture = new();
    private readonly FakeContainerRegistry registry = new();
    private readonly List<string> requests = [];
    private byte[]? remote;
    private string? header;

    public ImageAttestationTests()
    {
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        Directory.CreateDirectory(Path.Combine(fixture.Git.Path, "out"));
        File.WriteAllBytes(Path.Combine(fixture.Git.Path, "out", "widget-amd64.tar"), ImageArchive.Save());
        File.WriteAllBytes(Path.Combine(fixture.Git.Path, "out", "widget-arm64.tar"), ImageArchive.Save("arm64"));
        fixture.Commit("npr.json", Json);
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
    }

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "npr-release");

    private string Log => Path.Combine(fixture.Git.Temporary, "attest.txt");

    [Fact]
    public void AttestsTheDigestThatTheRegistryGets()
    {
        Run(ReleaseMode.PreparePhase);
        var image = Assert.Single(PreparedRelease.Read(ArtifactDirectory).Images);
        Assert.Equal(Image, image.Name);
        Assert.Empty(registry.Writes);
        Assert.Empty(fixture.Feed.Packages);

        var result = Run(ReleaseMode.PublishPhase, new ReleaseAttestation("42", null));

        Assert.Equal(image, Assert.Single(result.AttestedImages));
        Assert.Equal(registry.Manifests["1.2.3"], image.Digest);
        Assert.Equal(image.Digest, $"sha256:{image.Sha256}");
        Assert.EndsWith($"Example.Widget-1.2.3.assets.json, {Image}.", Assert.Single(fixture.Progress, line => line.StartsWith("The attestation 42 covers", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsTheImageInTheResult()
    {
        Run(ReleaseMode.PreparePhase);
        var digest = PreparedRelease.Read(ArtifactDirectory).Images[0].Sha256;

        // Outside GitHub Actions, the publish phase needs no uploaded artifact.
        fixture.Environment.Remove("GITHUB_ACTIONS");
        fixture.Environment["NPR_TEST_USER"] = "user";
        fixture.Environment["NPR_TEST_TOKEN"] = "secret";

        // The registry already has the image under every tag, so the command only reads it.
        remote = [];
        header = $"sha256:{digest}";
        var (code, output, error) = Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance", "--attestation-id", "42");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var subject = json.RootElement.GetProperty("attestations")[0].GetProperty("subjects").EnumerateArray().Last();
        Assert.Equal((Image, digest), (subject.GetProperty("name").GetString(), subject.GetProperty("sha256").GetString()));
    }

    [Fact]
    public void PublishesNothingWhenTheAttestedDigestIsNotThatOfTheImage()
    {
        Run(ReleaseMode.PreparePhase);
        var manifest = Path.Combine(ArtifactDirectory, PreparedRelease.FileName);
        var digest = PreparedRelease.Read(ArtifactDirectory).Images[0].Digest;
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(digest, $"sha256:{new string('0', 64)}", StringComparison.Ordinal));

        var error = Assert.Throws<ReleaseException>(() => Run(ReleaseMode.PublishPhase, new ReleaseAttestation("42", null)));

        Assert.Equal($"The attestation covers {Image} as sha256:{new string('0', 64)}, but the release would push {Image} as {digest}, so nothing is published. Prepare and publish with the same version of npr.", error.Message);
        Assert.Empty(registry.Writes);
        Assert.Empty(fixture.Feed.Packages);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void PublishesNothingWhenTheManifestListsNoImage()
    {
        Run(ReleaseMode.PreparePhase);
        var manifest = Path.Combine(ArtifactDirectory, PreparedRelease.FileName);
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"images\"", "\"other\"", StringComparison.Ordinal));

        var error = Assert.Throws<ReleaseException>(() => Run(ReleaseMode.PublishPhase, new ReleaseAttestation("42", null)));

        Assert.StartsWith("The attestation covers no images, but the release would push", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void SignsTheSbomAloneForTheImageAndNeverPushesTheSbom()
    {
        const string Sbom = """{"spdxVersion": "SPDX-2.3", "SPDXID": "SPDXRef-DOCUMENT"}""";

        // The image glob "*" matches the SBOM too.
        fixture.Commit("npr.json", Json.Replace("\"validation\": [],", "\"validation\": [], \"sbom\": \"out/widget.spdx.json\",", StringComparison.Ordinal));
        fixture.Write("out/widget.spdx.json", Sbom);
        ReleaseOptions Phase(ReleaseAttestation? attestation) => Options() with { SbomAttestation = attestation, Attestations = [AttestationKind.Sbom] };

        new ReleaseEngine(Phase(null)).Run(ReleaseMode.PreparePhase);
        var missing = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Phase(null)).Run(ReleaseMode.PublishPhase));
        Assert.Equal("The release asked for SBOM attestations, but the workflow created none, so nothing is published.", missing.Message);
        Assert.Empty(registry.Writes);

        var result = new ReleaseEngine(Phase(new ReleaseAttestation("42", null))).Run(ReleaseMode.PublishPhase);

        Assert.Null(result.Attestation);
        Assert.Equal(registry.Manifests["1.2.3"], Assert.Single(result.AttestedImages).Digest);
        Assert.Contains("widget.spdx.json", fixture.GitHub.Releases["v1.2.3"].Assets.Keys);

        remote = registry.Contents["1.2.3"];
        fixture.GhAttestationVerify = Recorder(ReleaseFixture.Attestations(Sbom));
        var (code, _, error) = Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "sbom");
        Assert.True(code == 0, error);
        var last = File.ReadAllLines(Log)[^1];
        Assert.StartsWith(registry.Manifests["1.2.3"]["sha256:".Length..], last, StringComparison.Ordinal);
        Assert.Contains("--predicate-type https://spdx.dev/Document/v2.3 --limit 1000 --format json", last, StringComparison.Ordinal);

        // The SBOM of the files is right, and that of the image is not.
        var (right, wrong) = (Path.Combine(fixture.Git.Temporary, "right.json"), Path.Combine(fixture.Git.Temporary, "wrong.json"));
        File.WriteAllText(right, ReleaseFixture.Attestations(Sbom));
        File.WriteAllText(wrong, ReleaseFixture.Attestations("{}"));
        fixture.GhAttestationVerify = ["git", "-c", $"alias.attest=!f() {{ case \"$1\" in *npr-release*) cat '{right.Replace('\\', '/')}';; *) cat '{wrong.Replace('\\', '/')}';; esac; }}; f", "attest"];
        (code, var output, error) = Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "sbom");
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains($"No SBOM signed for {Image} matches widget.spdx.json, the SBOM of this release.", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.3.0-rc.1", null)]
    [InlineData(null, "next")]
    public void AttestsNoImageOfAPrerelease(string? version, string? channel)
    {
        fixture.Commit("npr.json", Json.Replace("\"validation\": [],", "\"validation\": [], \"channels\": {\"next\": {}},", StringComparison.Ordinal));
        ReleaseOptions Phase(ReleaseAttestation? attestation) => Options(attestation) with { Version = version is null ? null : ReleaseVersion.Parse(version), PrereleaseChannel = channel };

        new ReleaseEngine(Phase(null)).Run(ReleaseMode.PreparePhase);
        var result = new ReleaseEngine(Phase(new ReleaseAttestation("42", null))).Run(ReleaseMode.PublishPhase);

        Assert.Empty(PreparedRelease.Read(ArtifactDirectory).Images);
        Assert.Empty(result.AttestedImages);
        Assert.NotEmpty(result.AttestedFiles);
        Assert.Empty(registry.Writes);
    }

    [Fact]
    public void VerifiesTheImageInTheRegistryAndItsAttestation()
    {
        Run(ReleaseMode.Release);
        remote = registry.Contents["1.2.3"];
        fixture.GhAttestationVerify = Recorder();

        var (code, output, error) = Verify();

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(Image, json.RootElement.GetProperty("attestations")[0].GetProperty("subjects").EnumerateArray().Last().GetProperty("name").GetString());
        Assert.Contains($"Verified that {Image}:1.2.3 is {registry.Manifests["1.2.3"]}.", error, StringComparison.Ordinal);
        Assert.Equal(["GET /v2/example/widget/manifests/1.2.3"], requests);

        // gh finds an attestation by the digest of the file it gets, which must be the digest of the index.
        var lines = File.ReadAllLines(Log);
        Assert.Equal(6, lines.Length);
        Assert.Equal(registry.Manifests["1.2.3"], $"sha256:{lines[^1].Split(' ')[0]}");
        Assert.Contains("--repo example/widget --cert-identity-regex", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void FailsForAnImageWithoutAnAttestation()
    {
        Run(ReleaseMode.Release);
        remote = registry.Contents["1.2.3"];
        fixture.GhAttestationVerify = ["git", "-c", $"alias.attest=!f() {{ case \"$1\" in *npr-release*) ;; *) echo 'no attestations found' >&2; exit 1;; esac; }}; f", "attest"];

        var (code, output, error) = Verify();

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains($"{Image} has no valid build provenance attestation of example/widget.\nno attestations found", error, StringComparison.Ordinal);
    }

    // zlib differs between .NET runtimes, so a runtime other than that of the release compresses plain layers to other bytes.
    [Fact]
    public void VerifiesLayersThatAnotherRuntimeCompressed()
    {
        Run(ReleaseMode.Release);
        var images = new[] { "amd64", "arm64" }.Select(architecture => ContainerImage.Read(new MemoryStream(ImageArchive.Save(architecture))))
            .Select(image => image with { Layers = [.. image.Layers.Select(layer => ContainerContent.Of(layer.MediaType, Recompress(layer.Bytes)))] }).ToList();
        var index = ContainerImage.Index(images);
        Assert.NotEqual(registry.Manifests["1.2.3"], index.Digest);
        EditManifest(registry.Manifests["1.2.3"], index.Digest);
        remote = index.Bytes;
        fixture.GhAttestationVerify = Recorder();

        var (code, _, error) = Verify();

        Assert.True(code == 0, error);
        Assert.StartsWith(index.Digest["sha256:".Length..], File.ReadAllLines(Log)[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void FailsWhenTheRegistryHasNoTagOfTheVersion()
    {
        Run(ReleaseMode.Release);

        FailsToVerify($"{Image}: The registry has no tag 1.2.3.");
    }

    // The registry chooses the header, so only the bytes count.
    [Fact]
    public void FailsWhenTheRegistryHoldsOtherBytesUnderTheDigest()
    {
        Run(ReleaseMode.Release);
        remote = [1, 2, 3];
        header = registry.Manifests["1.2.3"];

        FailsToVerify($"{Image}: The tag 1.2.3 holds {ImageArchive.Digest(remote)}, not the image {header} of this release.");
    }

    [Theory]
    [InlineData("\"images\"", "\"other\"", "release.json lists no images, but the configuration of 1.2.3 publishes registry.example.com/example/widget. Versions of npr before 0.4.0, also in a custom runner, attest no images.")]
    [InlineData("\"name\": \"registry.example.com/example/widget\"", "\"name\": \"registry.example.com/example/other\"", "release.json lists registry.example.com/example/other, but the configuration of 1.2.3 publishes registry.example.com/example/widget.")]
    [InlineData("\"images\": [", "\"images\": [{\"name\": \"registry.example.com/example/widget\", \"digest\": \"sha256:00\"},", "release.json lists registry.example.com/example/widget, registry.example.com/example/widget, but the configuration of 1.2.3 publishes registry.example.com/example/widget.")]
    public void FailsUnlessTheReleaseRecordedEveryImageOnce(string text, string replacement, string message)
    {
        Run(ReleaseMode.Release);
        remote = registry.Contents["1.2.3"];
        EditManifest(text, replacement);

        FailsToVerify(message);
        Assert.Empty(requests);
    }

    [Fact]
    public void FailsForAnImageThatTheReleaseDoesNotPublish()
    {
        fixture.Commit("npr.json", """{"validation": [], "github-repository": "example/widget"}""");
        Run(ReleaseMode.Release);
        EditManifest("\"images\": []", $"\"images\": [{{\"name\": \"{Image}\", \"digest\": \"sha256:00\"}}]");

        FailsToVerify($"release.json lists {Image}, but the configuration of 1.2.3 publishes no images.");
    }

    [Theory]
    [InlineData("""{"old-name": true}""", "old-name")]
    [InlineData(null, "The file is missing.")]
    public void FailsWithoutTheConfigurationOfTheRelease(string? json, string reason)
    {
        Run(ReleaseMode.Release);
        remote = registry.Contents["1.2.3"];
        MoveTag(json);

        FailsToVerify("npr can't read npr.json of v1.2.3, so it doesn't know what the release attested. ", reason, "Check each file with gh attestation verify.");
        Assert.Empty(requests);

        // Without attestations, the current configuration stands in.
        var (code, _, error) = Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);
        Assert.True(code == 0, error);
    }

    // The configuration has another name, and the command does not say so.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NeedsTheConfigurationWhenAnOlderNprPreparedTheRelease(bool images)
    {
        fixture.Commit("other.json", images ? Json : """{"validation": [], "github-repository": "example/widget"}""");
        fixture.Git.Run("rm", "--quiet", "npr.json");
        fixture.Git.Run("commit", "--quiet", "--message", "Rename the configuration.");
        fixture.Git.Git.Push("origin", "master");
        new ReleaseEngine(Options("other.json")).Run(ReleaseMode.Release);
        remote = images ? registry.Contents["1.2.3"] : null;
        EditManifest("\"images\"", "\"other\"");

        FailsToVerify("npr found no npr.json, neither in v1.2.3 nor in the checkout, and release.json does not say which images the release has. Pass the configuration of the release with --config. If it had none, check each file with gh attestation verify.");
        Assert.Empty(requests);

        // With the configuration, npr knows whether an image is missing.
        fixture.GhAttestationVerify = Recorder();
        var (code, _, error) = Cli("verify", "--config", "other.json", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");
        Assert.Equal(images ? 1 : 0, code);
        Assert.Equal(images, error.Contains("release.json lists no images, but the configuration of 1.2.3 publishes", StringComparison.Ordinal));

        // Without attestations, the defaults stand in.
        (code, _, error) = Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);
        Assert.True(code == 0, error);
    }

    // The manifest lists no images, and neither do the defaults.
    [Fact]
    public void VerifiesAReleaseWithoutAConfiguration()
    {
        fixture.Git.Run("rm", "--quiet", "npr.json");
        fixture.Git.Run("commit", "--quiet", "--message", "Remove the configuration.");
        fixture.Git.Git.Push("origin", "master");
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        fixture.GhAttestationVerify = Recorder();

        var (code, _, error) = Verify();

        Assert.True(code == 0, error);
        Assert.Empty(requests);
        Assert.NotEmpty(File.ReadAllLines(Log));
    }

    // A manifest with images shows that the defaults are not the configuration of the release.
    [Fact]
    public void FailsForRecordedImagesWithoutAConfiguration()
    {
        fixture.Git.Run("mv", "npr.json", "other.json");
        fixture.Git.Run("commit", "--quiet", "--message", "Rename the configuration.");
        fixture.Git.Git.Push("origin", "master");
        new ReleaseEngine(Options("other.json")).Run(ReleaseMode.Release);
        remote = registry.Contents["1.2.3"];

        FailsToVerify($"release.json lists {Image}, but the configuration of 1.2.3 publishes no images.");
    }

    [Fact]
    public void FailsWithoutTheAssetsOfTheRelease()
    {
        Run(ReleaseMode.Release);
        remote = registry.Contents["1.2.3"];
        Directory.Delete(Path.Combine(ArtifactDirectory, "assets"), recursive: true);

        FailsToVerify("The prepared file assets/widget-amd64.tar is missing or changed after the prepare phase.");
    }

    [Theory]
    [InlineData("\"version\": \"1.2.3\"", "\"version\": \"1.2.2\"", "release.json is of 1.2.2 at ")]
    [InlineData("\"commit\": \"", "\"commit\": \"0", "release.json is of 1.2.3 at 0")]
    public void FailsForTheArtifactDirectoryOfAnotherRelease(string text, string replacement, string message)
    {
        Run(ReleaseMode.Release);
        remote = registry.Contents["1.2.3"];
        EditManifest(text, replacement);

        FailsToVerify(message, $"not of 1.2.3 at {fixture.Git.Git.RemoteTag("origin", "v1.2.3")}. Pass the artifact directory of the release.");
    }

    [Fact]
    public void ReadsNoRegistryWithoutAttestations()
    {
        Run(ReleaseMode.Release);

        var (code, _, error) = Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.Empty(requests);
    }

    [Fact]
    public void ReadsNoRegistryForAReleaseFromBeforeTheImages()
    {
        fixture.Commit("npr.json", """{"validation": []}""");
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        Assert.Contains("\"images\": []", File.ReadAllText(Path.Combine(ArtifactDirectory, PreparedRelease.FileName)), StringComparison.Ordinal);
        fixture.Commit("npr.json", Json);
        fixture.GhAttestationVerify = Recorder();

        var (code, _, error) = Verify();

        Assert.True(code == 0, error);
        Assert.Empty(requests);
        Assert.Equal(2, File.ReadAllLines(Log).Length);
    }

    public void Dispose() => fixture.Dispose();

    private ReleaseOptions Options(string config) => Options(null, config);

    private ReleaseOptions Options(ReleaseAttestation? attestation = null, string config = "npr.json") => fixture.Options(Configuration.Parse(File.ReadAllText(Path.Combine(fixture.Git.Path, config)))) with
    {
        ArtifactDirectory = ArtifactDirectory,
        Containers = new ContainerPublisher((_, _) => registry),
        Attestation = attestation,
        Attestations = attestation is null ? [] : [AttestationKind.BuildProvenance],
    };

    private ReleaseResult Run(ReleaseMode mode, ReleaseAttestation? attestation = null) => new ReleaseEngine(Options(attestation)).Run(mode);

    private (int Code, string Output, string Error) Verify() => Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "build-provenance");

    private void FailsToVerify(params string[] messages)
    {
        fixture.GhAttestationVerify = Recorder();

        var (code, output, error) = Verify();

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.All(messages, message => Assert.Contains(message, error, StringComparison.Ordinal));
        Assert.False(File.Exists(Log));
    }

    private void EditManifest(string text, string replacement)
    {
        var path = Path.Combine(ArtifactDirectory, PreparedRelease.FileName);
        var contents = File.ReadAllText(path);
        Assert.Contains(text, contents, StringComparison.Ordinal);
        File.WriteAllText(path, contents.Replace(text, replacement, StringComparison.Ordinal));
    }

    // Gives the release commit another npr.json, or none, and keeps the current one.
    private void MoveTag(string? json)
    {
        var path = Path.Combine(fixture.Git.Path, "npr.json");
        var current = File.ReadAllText(path);
        if (json is null)
        {
            fixture.Git.Run("rm", "--quiet", "npr.json");
        }
        else
        {
            File.WriteAllText(path, json);
        }

        fixture.Git.Run("commit", "--quiet", "--all", "--message", "Change the release.");
        EditManifest(PreparedRelease.Read(ArtifactDirectory).Commit, fixture.Git.Run("rev-parse", "HEAD").Trim());
        fixture.Git.Run("tag", "--force", "v1.2.3");
        fixture.Git.Run("push", "--quiet", "--force", "origin", "v1.2.3");
        File.WriteAllText(path, current);
    }

    private static byte[] Recompress(byte[] layer)
    {
        using var output = new MemoryStream();
        using (var input = new GZipStream(new MemoryStream(layer), CompressionMode.Decompress))
        using (var gzip = new GZipStream(output, CompressionLevel.NoCompression, leaveOpen: true))
        {
            input.CopyTo(gzip);
        }

        return output.ToArray();
    }

    // The simulated services refuse the host of the registry, so this client answers for it.
    private (int Code, string Output, string Error) Cli(params string[] args)
    {
        using var client = new HttpClient(new RegistryHandler(fixture.Services, Respond), disposeHandler: false);
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        var code = NprCli.Run(args, output, error, fixture.Host() with { Http = client });
        return (code, output.ToString(), error.ToString());
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
        if (request.RequestUri.AbsolutePath.EndsWith("/tags/list", StringComparison.Ordinal))
        {
            return FakeHandler.Json("""{"tags": ["1.2.3", "1.2", "latest"]}""");
        }

        var response = new HttpResponseMessage(remote is null ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        if (remote is not null)
        {
            // A manifest under its digest is that manifest.
            var reference = request.RequestUri.AbsolutePath.Split('/')[^1];
            response.Headers.Add("Docker-Content-Digest", reference.StartsWith("sha256:", StringComparison.Ordinal) ? reference : header ?? ImageArchive.Digest(remote));
            response.Content = new ByteArrayContent(remote);
        }

        return response;
    }

    // Records the digest of the file and the other arguments, and prints a text.
    private IReadOnlyList<string> Recorder(string output = "") =>
        ["git", "-c", $"alias.attest=!f() {{ sum=$( (sha256sum \"$1\" || shasum -a 256 \"$1\") 2>/dev/null | cut -d' ' -f1 | tr -d '\\\\\\\\'); shift; echo \"$sum $*\" >> '{Log.Replace('\\', '/')}'; printf %s '{output}'; }}; f", "attest"];

    private sealed class RegistryHandler(HttpMessageHandler services, Func<HttpRequestMessage, HttpResponseMessage> respond) : DelegatingHandler(services)
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.Host == "registry.example.com" ? respond(request) : base.Send(request, cancellationToken);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.Host == "registry.example.com" ? Task.FromResult(respond(request)) : base.SendAsync(request, cancellationToken);
    }
}
