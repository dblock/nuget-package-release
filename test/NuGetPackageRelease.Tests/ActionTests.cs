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
    [Fact]
    public void AsksForTheAttestationsAlsoWhenNoneWasCreated()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The bash of Windows may be that of another system.");
        Assert.Contains("NPR_ATTESTATIONS: ${{ steps.attestations.outputs.kinds }}", Step("Verify Release Artifacts and Publish"), StringComparison.Ordinal);

        var arguments = PublishArguments("build-provenance");

        Assert.Equal(["release", "--phase", "publish", "--root", ".", "--artifact-directory", "npr-release", "--artifact-id", "7", "--attestations", "build-provenance"], arguments);
    }

    public void Dispose() => directory.Dispose();

    // The arguments that the publish step gives to npr, with attestation steps that reported nothing.
    private string[] PublishArguments(string kinds)
    {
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
        environment["NPR_ARTIFACTS"] = "npr-release";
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
