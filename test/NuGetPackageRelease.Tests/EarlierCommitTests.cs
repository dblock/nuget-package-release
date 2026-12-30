using System.Globalization;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases of a commit behind its branch, which the <c>commit</c> input checks out with a detached HEAD.
/// </summary>
public sealed class EarlierCommitTests : IDisposable
{
    private const string Dated = "# Changelog\n\n## 1.3.0 (2026/12/01)\n\n- A wheel.\n\n## 1.2.3 (2026/11/01)\n\n- A widget.\n";

    private const string TagOnly = """{ "validation": [], "branch-updates": "none" }""";

    private const string Channel = """{ "validation": [], "channels": { "next": {} } }""";

    private readonly ReleaseFixture fixture = new(Dated);

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "npr-release");

    [Fact]
    public void ReleasesOnlyATag()
    {
        var (commit, tip) = Dispatch(TagOnly);

        Release("1.3.0");

        var tag = fixture.Git.Git.RemoteTag("origin", "v1.3.0");
        Assert.Equal(commit, fixture.Git.Git.Commit($"{tag}^"));
        Assert.Equal("Release 1.3.0.", fixture.Subject(tag!));
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Contains(("example.widget", "1.3.0"), fixture.Feed.Packages.Keys);
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.3.0"));
    }

    [Fact]
    public void TagsTheCommitWhenNothingChanges()
    {
        var (commit, tip) = Dispatch(TagOnly);

        Release("1.2.3");

        Assert.Equal(commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Fact]
    public void FinishesATagOnlyRelease()
    {
        var (commit, tip) = Dispatch(TagOnly);
        Release("1.3.0");
        var tag = fixture.Git.Git.RemoteTag("origin", "v1.3.0");
        Assert.True(fixture.GitHub.Releases.Remove("v1.3.0"));
        fixture.Git.Run("checkout", "--quiet", commit);

        Release("1.3.0");

        Assert.Equal(tag, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.3.0"));
    }

    [Theory]
    [InlineData("preflight")]
    [InlineData("release", "--phase", "prepare")]
    public void RefusesAVersionReleasedFromAnotherCommit(params string[] arguments)
    {
        var validated = Path.Combine(fixture.Git.Temporary, "validated");
        var (other, commit) = Dispatch($$"""{ "validation": [["touch", "{{validated.Replace('\\', '/')}}"]], "branch-updates": "none" }""");
        fixture.Git.Run("checkout", "--quiet", commit);
        fixture.Environment["NPR_COMMIT"] = commit;
        Release("1.3.0");
        var tag = fixture.Git.Git.RemoteTag("origin", "v1.3.0");
        Assert.True(fixture.GitHub.Releases.Remove("v1.3.0"));
        File.Delete(validated);

        fixture.Git.Run("checkout", "--quiet", other);
        fixture.Environment["NPR_COMMIT"] = other;
        var (code, _, error) = fixture.Cli([.. arguments, "--release-version", "1.3.0"]);

        Assert.Equal(1, code);
        Assert.Contains($"v1.3.0 is already released from another commit, {commit}, not from {other}. Release a higher version.", error, StringComparison.Ordinal);
        Assert.False(File.Exists(validated));
        Assert.Equal(other, fixture.Git.Git.Commit("HEAD"));
        Assert.Equal(tag, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.Empty(fixture.GitHub.Releases);

        fixture.Git.Run("checkout", "--quiet", commit);
        fixture.Environment["NPR_COMMIT"] = commit;
        Release("1.3.0");

        Assert.Equal(tag, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.3.0"));
    }

    [Theory]
    [InlineData("next")]
    [InlineData("1.2.3-next.1")]
    public void ReleasesABuildOfAChannel(string version)
    {
        var (commit, tip) = Dispatch(Channel);

        Release(version);

        var tag = fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1");
        Assert.Equal(commit, fixture.Git.Git.Commit($"{tag}^"));
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.2.3-next.1"));
    }

    [Theory]
    [InlineData("push", "preflight")]
    [InlineData("push", "release", "--phase", "preflight")]
    [InlineData("push", "prepare")]
    [InlineData("push", "release", "--phase", "prepare")]
    [InlineData("pull-request", "preflight")]
    [InlineData("pull-request", "release", "--phase", "prepare")]
    public void RefusesAReleaseThatStartsAtTheHeadOfItsBranch(string updates, params string[] arguments)
    {
        var failed = Path.Combine(fixture.Git.Temporary, "failed");
        var (commit, tip) = Dispatch($$"""{ "validation": [], "branch-updates": "{{updates}}", "runner": ["no-such-runner"], "failure-command": ["touch", "{{failed.Replace('\\', '/')}}"] }""");

        var (code, output, error) = fixture.Cli(arguments);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal("The commit input needs a prerelease channel, or \"branch-updates\" set to \"none\". Any other release starts at the head of its branch.\n", error);
        Assert.False(File.Exists(failed));
        Assert.Equal(commit, fixture.Git.Git.Commit("HEAD"));
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Empty(fixture.Git.Git.RemoteTags("origin", "v*"));
    }

    [Theory]
    [InlineData(TagOnly, "1.3.0", "Releases run on the default branch master, not on topic.")]
    [InlineData(Channel, "next", "Channel prereleases run on the default branch master, not on topic.")]
    public void RefusesADispatchOnAnotherBranch(string config, string version, string expected)
    {
        Dispatch(config);
        fixture.Environment["GITHUB_REF"] = "refs/heads/topic";

        var (code, _, error) = fixture.Cli("preflight", "--release-version", version);

        Assert.Equal(1, code);
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesADispatchOnATag()
    {
        Dispatch(TagOnly);
        fixture.Environment["GITHUB_REF"] = "refs/tags/v1.2.2";

        var (code, _, error) = fixture.Cli("preflight", "--release-version", "1.3.0");

        Assert.Equal(1, code);
        Assert.Equal("The commit input needs a GitHub Actions run that was dispatched on a branch.\n", error);
    }

    [Fact]
    public void StillRefusesADetachedHeadWithoutTheInput()
    {
        Dispatch(TagOnly);
        fixture.Environment.Remove("NPR_COMMIT");

        var (code, _, error) = fixture.Cli("preflight", "--release-version", "1.3.0");

        Assert.Equal(1, code);
        Assert.Contains("Releases run on the default branch master, not on a detached HEAD.", error, StringComparison.Ordinal);
    }

    public void Dispose() => fixture.Dispose();

    // Moves the branch after the configuration, and checks out the commit before that, as the workflow does.
    private (string Commit, string Tip) Dispatch(string config)
    {
        fixture.Commit("npr.json", config);
        var commit = fixture.Git.Git.Commit("HEAD")!;
        fixture.Commit("later.txt", "later\n");
        var tip = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("checkout", "--quiet", commit);
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_EVENT_NAME"] = "workflow_dispatch";
        fixture.Environment["GITHUB_REF"] = "refs/heads/master";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        fixture.Environment["GITHUB_RUN_ID"] = "1000";
        fixture.Environment["GITHUB_RUN_ATTEMPT"] = "1";
        fixture.Environment["NPR_COMMIT"] = commit;
        return (commit, tip);
    }

    // Runs the phases of a release as the action does.
    private void Release(string version)
    {
        Succeeds("release", "--phase", "preflight", "--release-version", version);
        Succeeds("release", "--phase", "prepare", "--release-version", version, "--artifact-directory", ArtifactDirectory);
        var artifact = fixture.GitHub.AddArtifact("npr-release-1000-1", NprCliPhaseTests.Zip(ArtifactDirectory));
        string[] build = version.Contains("next", StringComparison.Ordinal) ? ["--release-version", version] : [];
        Succeeds(["release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--artifact-id", artifact.Id.ToString(CultureInfo.InvariantCulture), .. build]);
        Directory.Delete(ArtifactDirectory, recursive: true);
    }

    private void Succeeds(params string[] arguments)
    {
        var (code, _, error) = fixture.Cli(arguments);
        Assert.True(code == 0, error);
    }
}
