namespace NuGetPackageRelease.Tests;

/// <summary>
/// The parts of <c>release.yml</c> that decide where the release job runs.
/// </summary>
public sealed class WorkflowTests
{
    private readonly string workflow = File.ReadAllText(Path.Combine(RepositoryRoot(), ".github", "workflows", "release.yml")).ReplaceLineEndings("\n");

    [Fact]
    public void RunsInTheReleaseEnvironmentUnlessTheCallerChoosesAnother()
    {
        var input = workflow.Split("\n      environment:\n")[1].Split("\n      dry-run:\n")[0];

        Assert.Contains("\n        default: release\n", input, StringComparison.Ordinal);
        // Without the fallback, an empty input would skip the environment and its reviewers.
        Assert.Contains("\n    environment: ${{ inputs.environment || 'release' }}\n", workflow, StringComparison.Ordinal);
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
