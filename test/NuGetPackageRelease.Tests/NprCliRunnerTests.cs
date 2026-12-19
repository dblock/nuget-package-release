using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Project runners configured in npr.json, which the command line starts instead of releasing itself.
/// </summary>
public sealed class NprCliRunnerTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "cli-artifacts");

    [Fact]
    public void StartsTheRunnerWithTheCommand()
    {
        UseRunner();

        var (code, output, error) = fixture.CliIn(Path.Combine(fixture.Git.Path, "Widget"), "release", "--root", "..", "--artifact-directory", "../cli-artifacts", "--release-version", "1.3.0");

        Assert.Equal(3, code);
        Assert.Equal("{\"operation\":\"runner\"}", output.Trim());
        var lines = error.ReplaceLineEndings("\n").Split('\n');
        Assert.StartsWith("Running ", lines[0], StringComparison.Ordinal);
        Assert.Equal($"runner 1: release --root {fixture.Git.Path} --artifact-directory ../cli-artifacts --release-version 1.3.0", lines[1].TrimEnd());
        Assert.Empty(fixture.Feed.Requests);
        Assert.Null(fixture.Git.Git.LocalTag("v1.3.0"));
    }

    [Fact]
    public void PassesThePhaseAndTheArtifactToTheRunner()
    {
        UseRunner();

        var (code, _, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", "../cli-artifacts", "--artifact-id", "5");

        Assert.Equal(3, code);
        Assert.Equal($"runner 1: release --root {fixture.Git.Path} --phase publish --artifact-directory ../cli-artifacts --artifact-id 5", error.ReplaceLineEndings("\n").Split('\n')[1].TrimEnd());
    }

    [Fact]
    public void ReleasesInsideTheRunner()
    {
        UseRunner();
        fixture.Environment[NprCli.RunnerVariable] = "1";

        var (code, output, error) = fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("prepare", json.RootElement.GetProperty("operation").GetString());
        Assert.DoesNotContain("runner", error, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiesWithoutTheRunner()
    {
        UseRunner();

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Equal("origin has no tag v1.2.3.\n", error);
    }

    [Fact]
    public void ReportsARunnerThatDoesNotStart()
    {
        fixture.Commit("npr.json", """{ "runner": ["no-such-npr-runner"] }""");

        var (code, output, error) = fixture.Cli("prepare");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("Could not start no-such-npr-runner", error, StringComparison.Ordinal);
    }

    public void Dispose() => fixture.Dispose();

    private void UseRunner()
    {
        string[] runner;
        if (OperatingSystem.IsWindows())
        {
            fixture.Commit("runner.cmd", "@echo off\r\necho runner %NPR_RUNNER%: %* 1>&2\r\necho {\"operation\":\"runner\"}\r\nexit /b 3\r\n");
            runner = ["cmd", "/c", "runner.cmd"];
        }
        else
        {
            fixture.Commit("runner.sh", "echo \"runner $NPR_RUNNER: $*\" >&2\necho '{\"operation\":\"runner\"}'\nexit 3\n");
            runner = ["sh", "runner.sh"];
        }

        fixture.Commit("npr.json", JsonSerializer.Serialize(new Dictionary<string, string[]> { ["runner"] = runner }));
    }
}
