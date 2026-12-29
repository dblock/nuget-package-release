using System.Diagnostics;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// The parts of <c>action.yml</c> that decide what is attested.
/// </summary>
public sealed class ActionTests : IDisposable
{
    private readonly TemporaryDirectory directory = new();
    private readonly string action = File.ReadAllText(Path.Combine(RepositoryRoot(), "action.yml")).ReplaceLineEndings("\n");

    [Fact]
    public void AttestsEveryPublishedFileAndImage()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");
        directory.Write("release.json", """
            {"files": [{"path": "packages/Widget.1.2.3.nupkg", "sha256": "aa"}, {"path": "assets/widget.zip", "sha256": "bb"}, {"path": "release.bundle", "sha256": "cc"}],
             "images": [{"name": "ghcr.io/example/widget", "digest": "sha256:dd"}]}
            """);

        Assert.Equal("aa  Widget.1.2.3.nupkg\nbb  widget.zip\ndd  ghcr.io/example/widget\n", Subjects());
    }

    [Fact]
    public void AttestsTheFilesOfAReleaseWithoutImages()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");
        directory.Write("release.json", """{"files": [{"path": "packages/Widget.1.2.3.nupkg", "sha256": "aa"}]}""");

        Assert.Equal("aa  Widget.1.2.3.nupkg\n", Subjects());
    }

    [Fact]
    public void AttestsAfterPreparingAndBeforePublishing()
    {
        var steps = action.Split("\n    - name: ").Skip(1).Select(step => step.Split('\n')[0]).ToList();

        Assert.True(steps.IndexOf("Prepare Release") < steps.IndexOf("Attest Build Provenance"));
        Assert.True(steps.IndexOf("Attest Build Provenance") < steps.IndexOf("Verify Release Artifacts and Publish"));
        Assert.Contains("subject-checksums: ${{ steps.prepare.outputs.attestation-subjects }}", Step("Attest Build Provenance"), StringComparison.Ordinal);
    }

    // This step also runs after a failed attestation, so this argument is what keeps npr from publishing an unattested release.
    [Theory]
    [InlineData("build-provenance")]
    [InlineData("sbom")]
    [InlineData("build-provenance sbom")]
    public void AsksForTheAttestationsAlsoWhenNoneWasCreated(string kinds)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");
        Assert.Contains("NPR_ATTESTATIONS: ${{ steps.attestations.outputs.kinds }}", Step("Verify Release Artifacts and Publish"), StringComparison.Ordinal);

        var arguments = PublishArguments(kinds);

        Assert.Equal(["release", "--phase", "publish", "--root", ".", "--artifact-directory", directory.Path, "--artifact-id", "7", "--attestations", kinds], arguments);
    }

    // npr takes no other version in the publish phase, which reads it from the prepared release.
    [Theory]
    [InlineData("", null, false)]
    [InlineData("1.2.3", null, false)]
    [InlineData("1.2.3-rc.1", null, false)]
    [InlineData("next", "next", true)]
    [InlineData("1.2.3-next.4", "next", true)]
    public void PublishesABuildOfAChannelWithItsVersion(string version, string? channel, bool passed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");

        var arguments = PublishArguments(string.Empty, version, channel);

        Assert.Equal(["release", "--phase", "publish", "--root", ".", "--artifact-directory", directory.Path, "--artifact-id", "7", .. passed ? new[] { "--release-version", version } : []], arguments);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("build-provenance,\n build-provenance", "build-provenance")]
    [InlineData("sbom", "sbom")]
    [InlineData("sbom sbom", "sbom")]
    [InlineData("build-provenance sbom", "build-provenance sbom")]
    [InlineData("sbom,build-provenance,sbom", "sbom build-provenance")]
    public void AcceptsEachKindOnce(string input, string kinds)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");

        Assert.Equal((0, $"kinds={kinds}\n"), CheckInputs(input));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("sbom slsa")]
    [InlineData("build-provenance-sbom")]
    public void RejectsAnUnknownKind(string input)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");

        Assert.Equal((2, ""), CheckInputs(input));
    }

    [Fact]
    public void SignsTheRetainedSbomForTheSameSubjects()
    {
        var steps = action.Split("\n    - name: ").Skip(1).Select(step => step.Split('\n')[0]).ToList();
        Assert.True(steps.IndexOf("Prepare Release") < steps.IndexOf("Attest SBOM"));
        Assert.True(steps.IndexOf("Attest SBOM") < steps.IndexOf("Verify Release Artifacts and Publish"));

        var provenance = Step("Attest Build Provenance").Split('\n').Select(line => line.Trim()).ToList();
        var sbom = Step("Attest SBOM").Split('\n').Select(line => line.Trim()).ToList();
        const string Subjects = "subject-checksums: ${{ steps.prepare.outputs.attestation-subjects }}";
        Assert.Contains(Subjects, provenance);
        Assert.Contains(Subjects, sbom);
        Assert.Contains("sbom-path: ${{ steps.prepare.outputs.sbom-path }}", sbom);
        Assert.DoesNotContain(provenance, line => line.StartsWith("sbom-path:", StringComparison.Ordinal));
        Assert.Equal(Assert.Single(provenance, line => line.StartsWith("uses:", StringComparison.Ordinal)), Assert.Single(sbom, line => line.StartsWith("uses:", StringComparison.Ordinal)));

        // The attestation action signs provenance when the path is empty, so the step never runs with one.
        Assert.EndsWith("&& steps.prepare.outputs.sbom-path != ''", Assert.Single(sbom, line => line.StartsWith("if:", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("contains(steps.attestations.outputs.kinds, 'sbom')", Step("Attest SBOM"), StringComparison.Ordinal);
        Assert.Contains("contains(steps.attestations.outputs.kinds, 'build-provenance')", Step("Attest Build Provenance"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"sbom": "assets/widget.spdx.json"}""", 0)]
    [InlineData("""{"sbom": null}""", 1)]
    [InlineData("""{"sbom": ""}""", 1)]
    [InlineData("{}", 1)]
    public void StopsBeforeSigningWithoutTheSbom(string manifest, int expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");
        directory.Write("release.json", manifest);
        var step = Step("Prepare Release");
        var start = step.IndexOf("          if [[ \"$attests_sbom\" == true ]]; then", StringComparison.Ordinal);
        var end = step.IndexOf("\n          fi\n", start, StringComparison.Ordinal);

        var (code, output) = Bash(step[start..(end + 13)], new() { ["attests_sbom"] = "true", ["NPR_ARTIFACTS"] = directory.Path, ["GITHUB_OUTPUT"] = "/dev/stdout" });

        Assert.Equal((expected, expected == 0 ? $"sbom-path={directory.Path}/assets/widget.spdx.json\n" : ""), (code, output));
    }

    public void Dispose() => directory.Dispose();

    // The arguments that the publish step gives to npr, with attestation steps that reported nothing.
    private string[] PublishArguments(string kinds, string version = "", string? channel = null)
    {
        directory.Write("release.json", $$"""{"channel": {{(channel is null ? "null" : $"\"{channel}\"")}}}""");
        var log = Path.Combine(directory.Path, "arguments.txt");
        const string Stub = """
            dotnet() {
              shift
              printf '%s\n' "$@" > "$NPR_TEST_LOG"
              echo '{"version": "1.2.3", "tag": "v1.2.3"}'
            }

            """;
        var step = Step("Verify Release Artifacts and Publish");
        var script = string.Join('\n', step[(step.IndexOf("      run: |\n", StringComparison.Ordinal) + 13)..].Split('\n').Select(line => line.Trim()));
        var environment = Regex.Matches(step, "^ {8}([A-Z_]+): ", RegexOptions.Multiline).ToDictionary(match => match.Groups[1].Value, _ => string.Empty);
        environment["NPR_ROOT"] = ".";
        environment["NPR_ARTIFACTS"] = directory.Path;
        environment["NPR_VERSION"] = version;
        environment["NPR_ARTIFACT_ID"] = "7";
        environment["NPR_ATTESTATIONS"] = kinds;
        environment["NPR_TEST_LOG"] = log;
        environment["RUNNER_TEMP"] = directory.Path;
        environment["GITHUB_OUTPUT"] = Path.Combine(directory.Path, "output.txt");
        Assert.Equal(0, Bash(Stub + script, environment).Code);
        return File.ReadAllLines(log);
    }

    // The line of the action that writes the subjects, over the manifest of the test.
    private string Subjects()
    {
        var line = Assert.Single(Step("Prepare Release").Split('\n'), line => line.Contains("jq -r '(.files[]", StringComparison.Ordinal));
        var (code, output) = Bash(line, new() { ["NPR_ARTIFACTS"] = directory.Path, ["subjects"] = "/dev/stdout" });
        Assert.Equal(0, code);
        return output;
    }

    // The script of the action that checks the attestations input.
    private (int Code, string Output) CheckInputs(string attestations)
    {
        var script = action[action.IndexOf("        read -r -a kinds", StringComparison.Ordinal)..];
        const string Last = "echo \"kinds=$attestations\" >> \"$GITHUB_OUTPUT\"";
        script = script[..(script.IndexOf(Last, StringComparison.Ordinal) + Last.Length)];
        return Bash(script, new() { ["NPR_ATTESTATIONS"] = attestations, ["GITHUB_OUTPUT"] = "/dev/stdout" });
    }

    private string Step(string name) => Assert.Single(action.Split("\n    - name: "), step => step.StartsWith($"{name}\n", StringComparison.Ordinal));

    private static (int Code, string Output) Bash(string script, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo("bash", ["-eo", "pipefail", "-c", script]) { RedirectStandardOutput = true };
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "NuGetPackageRelease.slnx")))
        {
            directory = directory.Parent!;
        }

        return directory.FullName;
    }
}
