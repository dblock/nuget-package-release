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

    [Fact]
    public void ChecksOutTheCommitAndPassesItToEveryRunOfTheAction()
    {
        var input = workflow.Split("\n      commit:\n")[1].Split("\n      config:\n")[0];
        var steps = workflow.Split("\n      - name: ").Skip(1).ToList();
        var runs = steps.Where(step => step.Contains("\n        uses: ./tool\n", StringComparison.Ordinal)).ToList();

        Assert.Contains("\n        default: ''\n", input, StringComparison.Ordinal);
        Assert.EndsWith("\n          ref: ${{ inputs.commit || github.event.workflow_run.head_sha || '' }}", Assert.Single(steps, step => step.Contains("path: repository\n", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Equal(2, runs.Count);
        Assert.All(runs, step => Assert.Contains("\n          commit: ${{ inputs.commit }}\n", step, StringComparison.Ordinal));

        // The action checks the commit, so no step may run after it failed.
        Assert.DoesNotMatch(@"if: .*(always|failure|cancelled)\(\)", workflow);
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
