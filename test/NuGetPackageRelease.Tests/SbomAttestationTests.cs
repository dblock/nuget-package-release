using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases with an SBOM: the release checks, retains, and attaches the file, and the publish phase and <c>npr verify --attestations</c> need the attestations that were asked for.
/// </summary>
public sealed class SbomAttestationTests : IDisposable
{
    private const string Spdx = """{"spdxVersion":"SPDX-2.3","SPDXID":"SPDXRef-DOCUMENT"}""";
    private const string CycloneDx = """{"bomFormat":"CycloneDX","specVersion":"1.6","serialNumber":"urn:uuid:1"}""";
    private const string Path = "out/widget.spdx.json";
    private const string Name = "widget.spdx.json";
    private const string NoKey = "SBOM attestations need \"sbom\" in npr.json, which names the SBOM of the release or asks npr to generate one.";

    // Git aliases run in a shell on every platform. This one writes the version and the time of the build into the SBOM.
    private static readonly string[] Build = ["git", "-c", "alias.sbom=!f() { mkdir -p out; printf '{\"spdxVersion\":\"SPDX-2.3\",\"SPDXID\":\"SPDXRef-DOCUMENT\",\"name\":\"%s\",\"created\":\"%s\"}' \"$(sed -n 's/.*<Version>\\(.*\\)<.*/\\1/p' Directory.Build.props)\" \"$SOURCE_DATE_EPOCH\" > out/widget.spdx.json; }; f", "sbom"];

    private readonly ReleaseFixture fixture = new();

    public SbomAttestationTests() => fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");

    private string ArtifactDirectory => System.IO.Path.Combine(fixture.Git.Temporary, "npr-release");

    private string Retained => System.IO.Path.Combine(ArtifactDirectory, "assets", Name);

    private string Log => System.IO.Path.Combine(fixture.Git.Temporary, "attest.txt");

    [Fact]
    public void AttachesTheSbomWithoutAnAttestation()
    {
        Configure();

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        var assets = fixture.GitHub.Releases["v1.2.3"].Assets;
        Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", Name], assets.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(File.ReadAllBytes(Retained), assets[Name].Bytes);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(Name, Assert.Single(json.RootElement.GetProperty("assets").EnumerateArray()).GetProperty("name").GetString());
        Assert.False(json.RootElement.TryGetProperty("attestations", out _));
    }

    [Theory]
    [InlineData("out/*")]
    [InlineData("Widget/Widget.cs")]
    public void AttachesTheSbomOnceAndListsItInTheInventory(string glob)
    {
        Configure(assets: glob);

        var (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        var assets = fixture.GitHub.Releases["v1.2.3"].Assets;
        Assert.Single(assets.Keys, name => name == Name);
        using var inventory = JsonDocument.Parse(assets["Example.Widget-1.2.3.assets.json"].Bytes);
        Assert.Single(inventory.RootElement.GetProperty("assets").EnumerateArray(), asset => asset.GetProperty("name").GetString() == Name);
    }

    [Theory]
    [InlineData("prepare", null, "The SBOM out/widget.spdx.json is not a file.")]
    [InlineData("release", null, "The SBOM out/widget.spdx.json is not a file.")]
    [InlineData("prepare", "{}", "The SBOM widget.spdx.json must be SPDX 2 JSON with an SPDXID, or CycloneDX JSON with a serialNumber and a specVersion.")]
    [InlineData("release", "large", "The SBOM out/widget.spdx.json is larger than 16 MiB, the most that GitHub attests.")]
    public void StopsForABadSbomAlsoInADryRun(string command, string? contents, string message)
    {
        Configure(build: ["git", "--version"]);
        if (contents is not null)
        {
            fixture.Write(Path, contents == "large" ? new string(' ', (16 * 1024 * 1024) + 1) : contents);
        }

        var (code, output, error) = fixture.Cli(command, "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains(message, error, StringComparison.Ordinal);
        AssertNothingPublished();
    }

    [Fact]
    public void AttachesTheSbomToAChannelBuild()
    {
        Configure(channels: true);

        var (code, _, error) = fixture.Cli("release", "--release-version", "next", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.Contains(Name, Assert.Single(fixture.GitHub.Releases).Value.Assets.Keys);
    }

    [Fact]
    public void StopsBeforeAnythingChangesWithoutTheSetting()
    {
        fixture.Commit("npr.json", """{ "validation": [], "failure-command": ["git", "--version"] }""");
        var head = fixture.Git.Git.Commit("HEAD");
        foreach (var command in new string[][] { ["preflight"], ["prepare"], ["release", "--phase", "prepare"], ["release", "--phase", "publish"] })
        {
            string[] directory = command[0] == "preflight" ? [] : ["--artifact-directory", ArtifactDirectory];
            var (code, output, error) = fixture.Cli([.. command, .. directory, "--attestations", "build-provenance,sbom"]);

            Assert.Equal(1, code);
            Assert.Empty(output);
            Assert.Contains(NoKey, error, StringComparison.Ordinal);
            Assert.DoesNotContain("Packing", error, StringComparison.Ordinal);
            Assert.Equal(command[0] == "release", error.Contains("Running git --version.", StringComparison.Ordinal));
        }

        Assert.Equal(head, fixture.Git.Git.Commit("HEAD"));
        Assert.False(Directory.Exists(ArtifactDirectory));
        AssertNothingPublished();
    }

    [Theory]
    [InlineData("sbom")]
    [InlineData("build-provenance")]
    [InlineData("build-provenance sbom")]
    [InlineData("sbom,build-provenance,sbom")]
    public void RecordsExactlyTheKindsThatWereAskedFor(string kinds)
    {
        Configure();
        Prepare(kinds);
        List<string> arguments = ["--attestations", kinds];
        List<string> expected = [];
        if (kinds.Contains("build-provenance", StringComparison.Ordinal))
        {
            arguments.AddRange(["--attestation-id", "41", "--attestation-url", "https://example.com/41"]);
            expected.Add("build-provenance 41 https://example.com/41");
        }

        if (kinds.Contains("sbom", StringComparison.Ordinal))
        {
            arguments.AddRange(["--sbom-attestation-id", "42", "--sbom-attestation-url", "https://example.com/42"]);
            expected.Add("sbom 42 https://example.com/42");
        }

        var (code, output, error) = fixture.Cli(["release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, .. arguments]);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var attestations = json.RootElement.GetProperty("attestations").EnumerateArray().ToList();
        Assert.Equal(expected, attestations.Select(entry => $"{entry.GetProperty("kind")} {entry.GetProperty("id")} {entry.GetProperty("url")}"));

        // Each kind covers every published file, and the SBOM is one of them.
        Assert.All(attestations, entry => Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", Name], entry.GetProperty("subjects").EnumerateArray().Select(subject => subject.GetProperty("name").GetString())));
        Assert.Equal(expected.Count == 2 || kinds == "sbom", error.Contains("The SBOM attestation 42 covers Example.Widget.1.2.3.nupkg, Example.Widget.1.2.3.snupkg, widget.spdx.json.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sbom", null, "The release asked for SBOM attestations, but the workflow created none, so nothing is published.")]
    [InlineData("build-provenance sbom", "--attestation-id", "The release asked for SBOM attestations, but the workflow created none, so nothing is published.")]
    [InlineData("build-provenance sbom", "--sbom-attestation-id", "The release asked for build provenance attestations, but the workflow created none, so nothing is published.")]
    public void PublishesNothingWithoutEveryAttestation(string kinds, string? given, string message)
    {
        Configure();
        Prepare(kinds);

        var (code, output, error) = fixture.Cli(["release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", kinds, .. given is null ? Array.Empty<string>() : [given, "1"]]);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains(message, error, StringComparison.Ordinal);
        AssertNothingPublished();
    }

    [Fact]
    public void PublishesTheRetainedSbomAndNotALaterBuild()
    {
        Configure();
        Prepare("sbom");
        var signed = File.ReadAllBytes(Retained);
        fixture.Write(Path, CycloneDx);

        var (code, _, error) = Publish();

        Assert.True(code == 0, error);
        Assert.Equal(signed, fixture.GitHub.Releases["v1.2.3"].Assets[Name].Bytes);
        Assert.Equal(CycloneDx, fixture.Read(Path));
    }

    [Fact]
    public void PublishesNothingWhenTheRetainedSbomChanged()
    {
        Configure();
        Prepare("sbom");
        File.WriteAllText(Retained, CycloneDx);

        var (code, _, error) = Publish();

        Assert.Equal(1, code);
        Assert.Contains(Name, error, StringComparison.Ordinal);
        AssertNothingPublished();
    }

    [Theory]
    [InlineData("\"sbom\": \"assets/widget.spdx.json\"", "\"sbom\": \"assets/other.json\"", "The manifest of the prepared release names the SBOM assets/other.json, which is not one of its release assets.")]
    [InlineData("\"sbom\": \"assets/widget.spdx.json\"", "\"sbom\": \"packages/Example.Widget.1.2.3.nupkg\"", "The manifest of the prepared release names the SBOM packages/Example.Widget.1.2.3.nupkg, which is not one of its release assets.")]
    [InlineData("\"sbom\": \"assets/widget.spdx.json\",", "", "The prepared release has no SBOM, but npr.json sets \"sbom\", so nothing is published. Run npr release --phase prepare again.")]
    public void PublishesNothingWhenTheManifestNamesNoSbom(string from, string to, string message)
    {
        Configure();
        Prepare("sbom");
        var manifest = System.IO.Path.Combine(ArtifactDirectory, "release.json");
        var json = File.ReadAllText(manifest);
        Assert.Contains(from, json, StringComparison.Ordinal);
        File.WriteAllText(manifest, json.Replace(from, to, StringComparison.Ordinal));

        var (code, _, error) = Publish();

        Assert.Equal(1, code);
        Assert.Contains(message, error, StringComparison.Ordinal);
        AssertNothingPublished();
    }

    [Fact]
    public void RerunsWithTheSbomOfTheReleaseAfterTheBranchAdvanced()
    {
        Configure();
        var date = new Dictionary<string, string?> { ["GIT_COMMITTER_DATE"] = "2026-01-02T03:04:05Z" };
        fixture.Runner.Check(["git", "commit", "--quiet", "--allow-empty", "-m", "The source."], fixture.Git.Path, date);
        fixture.Git.Git.Push("origin", "master");
        var source = fixture.Git.Git.Commit("HEAD")!;
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        var released = fixture.GitHub.Releases["v1.2.3"].Assets[Name];
        var epoch = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Contains($"\"name\":\"1.2.3\",\"created\":\"{epoch}\"", Encoding.UTF8.GetString(released.Bytes), StringComparison.Ordinal);
        Assert.Contains("<Version>1.2.4</Version>", fixture.Remote("master", "Directory.Build.props"), StringComparison.Ordinal);

        // The rerun starts where the first run started. It builds and signs the same SBOM, and does not replace the file on GitHub.
        fixture.Git.Run("reset", "--quiet", "--hard", source);
        Directory.Delete(ArtifactDirectory, recursive: true);
        Prepare("sbom");
        Assert.Equal(released.Bytes, File.ReadAllBytes(Retained));
        var (code, _, error) = Publish();

        Assert.True(code == 0, error);
        Assert.Same(released, fixture.GitHub.Releases["v1.2.3"].Assets[Name]);
    }

    [Fact]
    public void NeverReplacesAnotherSbomOnGitHub()
    {
        Configure();
        var source = fixture.Git.Git.Commit("HEAD")!;
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        var release = fixture.GitHub.Releases["v1.2.3"];
        release.Assets.Remove(Name);
        var other = fixture.GitHub.AddAsset(release, Name, Encoding.UTF8.GetBytes(Spdx));

        fixture.Git.Run("reset", "--quiet", "--hard", source);
        Directory.Delete(ArtifactDirectory, recursive: true);
        var (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Contains(Name, error, StringComparison.Ordinal);
        Assert.Same(other, release.Assets[Name]);
    }

    [Fact]
    public void FinishesAFailedPublicationWithTheSignedSbom()
    {
        Configure();
        Prepare("sbom");
        var signed = File.ReadAllBytes(Retained);
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post ? HttpStatusCode.BadGateway : null;
        Assert.Equal(1, Publish().Code);

        fixture.GitHub.Fail = request => null;
        fixture.Write(Path, CycloneDx);
        var (code, _, error) = Publish();

        Assert.True(code == 0, error);
        Assert.Equal(signed, fixture.GitHub.Releases["v1.2.3"].Assets[Name].Bytes);
    }

    [Fact]
    public void GivesHooksTheSourceDateOfTheCommands()
    {
        var expected = fixture.Git.Run("log", "-1", "--format=%ct").Trim();
        List<string?> dates = [];
        var hooks = new LifecycleHooks()
            .Before(ReleaseStep.Build, context => dates.Add(context.SourceDateEpoch))
            .After(ReleaseStep.Build, context =>
            {
                dates.Add(context.SourceDateEpoch);
            });

        fixture.Run(ReleaseMode.Prepare, hooks: hooks);

        Assert.Equal([expected, expected], dates);
    }

    [Theory]
    [InlineData(Spdx, "https://spdx.dev/Document/v2.3")]
    [InlineData(CycloneDx, "https://cyclonedx.org/bom")]
    public void VerifiesTheSbomAttestationOfEveryFile(string sbom, string type)
    {
        Release(sbom);
        fixture.Attest(Log, sbom);

        var (code, output, error) = Verify("sbom");

        Assert.True(code == 0, error);
        var lines = File.ReadAllLines(Log);
        Assert.Equal(3, lines.Length);
        Assert.All(lines, line => Assert.EndsWith($"--predicate-type {type} --limit 1000 --format json", line.Trim(), StringComparison.Ordinal));
        Assert.All(lines, line => Assert.Contains("--repo example/widget --cert-identity-regex (?i)^https://github", line, StringComparison.Ordinal));
        Assert.Contains("Verified the SBOM attestations of Example.Widget.1.2.3.nupkg, Example.Widget.1.2.3.snupkg, widget.spdx.json.", error, StringComparison.Ordinal);
        Assert.Equal(["sbom"], Kinds(output));
    }

    [Theory]
    [InlineData("build-provenance", 3, 0)]
    [InlineData("sbom build-provenance", 6, 3)]
    public void VerifiesExactlyTheKindsThatAreNamed(string kinds, int commands, int predicates)
    {
        Release(Spdx);
        fixture.Attest(Log, Spdx);

        var (code, output, error) = Verify(kinds);

        Assert.True(code == 0, error);
        var lines = File.ReadAllLines(Log);
        Assert.Equal((commands, predicates), (lines.Length, lines.Count(line => line.Contains("--predicate-type", StringComparison.Ordinal))));
        Assert.Equal(predicates == 0 ? ["build-provenance"] : ["build-provenance", "sbom"], Kinds(output));
    }

    [Theory]
    [InlineData("CLICOLOR_FORCE")]
    [InlineData("GH_FORCE_TTY")]
    public void ReadsTheAttestationsWhenTheEnvironmentForcesColor(string variable)
    {
        Release(Spdx);
        var file = System.IO.Path.Combine(fixture.Git.Temporary, "gh.json");
        File.WriteAllText(file, ReleaseFixture.Attestations(Spdx));

        // Like gh, this colors the JSON when either variable has a value.
        fixture.GhAttestationVerify = ["git", "-c", $"alias.attest=!f() {{ test -z \"$CLICOLOR_FORCE$GH_FORCE_TTY\" || printf '\\033[1;37m'; cat '{file.Replace('\\', '/')}'; }}; f", "attest"];
        using var output = new StringWriter();
        using var error = new StringWriter();
        var runner = new ProcessRunner(new Dictionary<string, string?>(fixture.Git.Runner.Environment) { [variable] = "1" });

        var code = NprCli.Run(["verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "sbom"], output, error, fixture.Host() with { Runner = runner });

        Assert.True(code == 0, error.ToString());
    }

    // A release that failed and ran again leaves another SBOM for the same package. Signing and gh rewrite the JSON.
    [Fact]
    public void AcceptsTheSbomOfTheReleaseAmongOthers()
    {
        Release("""{ "spdxVersion": "SPDX-2.3", "SPDXID": "SPDXRef-DOCUMENT", "name": "Größe", "score": 10.0 }""");
        fixture.Attest(Log, Spdx, """{"SPDXID":"SPDXRef-DOCUMENT","name":"Größe","score":10,"spdxVersion":"SPDX-2.3"}""");

        var (code, _, error) = Verify("sbom");

        Assert.True(code == 0, error);
    }

    [Theory]
    [InlineData("""[{"verificationResult":{"statement":{"predicate":{"spdxVersion":"SPDX-2.3","SPDXID":"SPDXRef-OTHER"}}}}]""", "No SBOM signed for Example.Widget.1.2.3.nupkg matches widget.spdx.json, the SBOM of this release.")]
    [InlineData("[]", "No SBOM signed for Example.Widget.1.2.3.nupkg matches widget.spdx.json, the SBOM of this release.")]
    [InlineData("Loaded 1 attestation", "gh did not return the attestations of Example.Widget.1.2.3.nupkg as JSON. ")]
    public void FailsWhenNoSignedSbomIsThatOfTheRelease(string attested, string message)
    {
        Release(Spdx);
        fixture.AttestWithOutput(Log, attested);

        var (code, output, error) = Verify("build-provenance,sbom");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains(message, error, StringComparison.Ordinal);

        // The provenance does not depend on it.
        (code, _, error) = Verify("build-provenance");
        Assert.True(code == 0, error);
    }

    [Fact]
    public void FailsForAFileWithoutAnSbomAttestation()
    {
        Release(Spdx);

        // Only provenance exists.
        fixture.GhAttestationVerify = ["git", "-c", "alias.attest=!f() { case \"$*\" in *--predicate-type*) echo 'no attestations found' >&2; exit 1;; esac; }; f", "attest"];

        var (code, output, error) = Verify("build-provenance,sbom");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("Example.Widget.1.2.3.nupkg has no valid SBOM attestation of example/widget.\nno attestations found", error, StringComparison.Ordinal);
    }

    [Fact]
    public void FailsToVerifyAReleaseWithoutTheSbom()
    {
        fixture.Commit("npr.json", """{ "validation": [], "github-repository": "example/widget" }""");
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        Configure();
        fixture.Attest(Log);

        var (code, _, error) = Verify("sbom");
        Assert.Equal(1, code);
        Assert.Contains("npr.json of v1.2.3 has no \"sbom\", so the release has no SBOM attestations to check.", error, StringComparison.Ordinal);

        // The provenance of a release from before the setting needs no SBOM.
        (code, _, error) = Verify("build-provenance");
        Assert.True(code == 0, error);
    }

    [Fact]
    public void FailsToVerifyWithoutTheFileOfTheSbom()
    {
        Release(Spdx);
        File.Delete(Retained);
        fixture.Attest(Log);

        var (code, _, error) = Verify("sbom");

        Assert.Equal(1, code);
        Assert.Contains("The prepared file assets/widget.spdx.json is missing or changed after the prepare phase.", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Log));
    }

    // An older npr in a custom runner ignores the setting, so it retains no SBOM.
    [Fact]
    public void FailsToVerifyWhenTheReleaseRetainedNoSbom()
    {
        Release(Spdx);
        File.Delete(Retained);
        EditManifest(manifest =>
        {
            manifest.Remove("sbom");
            var files = manifest["files"]!.AsArray();
            files.Remove(files.Single(file => file!["path"]!.GetValue<string>() == $"assets/{Name}"));
        });
        fixture.Attest(Log);

        var (code, _, error) = Verify("sbom");

        Assert.Equal(1, code);
        Assert.Contains("The artifact directory has no assets/widget.spdx.json, the SBOM of the release.", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Log));
    }

    // The current npr.json may name another SBOM, so it never stands in for that of the release.
    [Theory]
    [InlineData("""{"old-name": true}""", "old-name")]
    [InlineData(null, "The file is missing.")]
    public void FailsToVerifyWithoutTheConfigurationOfTheRelease(string? json, string reason)
    {
        Release(Spdx);
        var current = fixture.Read("npr.json");
        if (json is null)
        {
            fixture.Git.Run("rm", "--quiet", "npr.json");
        }
        else
        {
            fixture.Write("npr.json", json);
        }

        fixture.Git.Run("commit", "--quiet", "--all", "--message", "Change the release.");
        EditManifest(manifest => manifest["commit"] = fixture.Git.Run("rev-parse", "HEAD").Trim());
        fixture.Git.Run("tag", "--force", "v1.2.3");
        fixture.Git.Run("push", "--quiet", "--force", "origin", "v1.2.3");
        fixture.Write("npr.json", current);
        fixture.Attest(Log);

        var (code, _, error) = Verify("sbom");

        Assert.Equal(1, code);
        Assert.Contains("npr can't read npr.json of v1.2.3, so it doesn't know what the release attested. ", error, StringComparison.Ordinal);
        Assert.Contains(reason, error, StringComparison.Ordinal);
        Assert.False(File.Exists(Log));
    }

    public void Dispose() => fixture.Dispose();

    private static IEnumerable<string?> Kinds(string output)
    {
        using var json = JsonDocument.Parse(output);
        return [.. json.RootElement.GetProperty("attestations").EnumerateArray().Select(entry => entry.GetProperty("kind").GetString())];
    }

    private void Configure(string[]? build = null, string? assets = null, bool channels = false)
    {
        var settings = new Dictionary<string, object>
        {
            ["validation"] = Array.Empty<string>(),
            ["github-repository"] = "example/widget",
            ["sbom"] = Path,
            ["package-command"] = build ?? Build,
        };
        if (assets is not null)
        {
            settings["assets"] = new[] { assets };
            settings["artifact-check-command"] = new[] { "git", "--version" };
        }

        if (channels)
        {
            settings["channels"] = new Dictionary<string, object> { ["next"] = new Dictionary<string, object>() };
        }

        fixture.Commit("npr.json", JsonSerializer.Serialize(settings));
    }

    private void Prepare(string kinds)
    {
        var (code, _, error) = fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory, "--attestations", kinds);
        Assert.True(code == 0, error);
        AssertSbomIsRetained();
    }

    private void AssertSbomIsRetained() => Assert.Equal($"assets/{Name}", PreparedRelease.Read(ArtifactDirectory).Sbom);

    private (int Code, string Output, string Error) Publish() =>
        fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "sbom", "--sbom-attestation-id", "42");

    private void Release(string sbom)
    {
        Configure(build: ["git", "--version"]);
        fixture.Write(Path, sbom);
        var (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);
        Assert.True(code == 0, error);
    }

    private (int Code, string Output, string Error) Verify(string kinds) =>
        fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", kinds);

    private void EditManifest(Action<JsonObject> edit)
    {
        var path = System.IO.Path.Combine(ArtifactDirectory, PreparedRelease.FileName);
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edit(manifest);
        File.WriteAllText(path, manifest.ToJsonString());
    }

    private void AssertNothingPublished()
    {
        Assert.Empty(fixture.Feed.Packages);
        Assert.Empty(fixture.GitHub.Releases);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }
}
