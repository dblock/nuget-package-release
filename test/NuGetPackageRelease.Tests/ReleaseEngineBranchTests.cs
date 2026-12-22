using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases from the branches listed in the <c>branches</c> setting, such as a maintenance branch.
/// </summary>
public sealed class ReleaseEngineBranchTests : IDisposable
{
    private const string Stable = "1-2-stable";

    private static readonly Configuration Listed = new() { Validation = [], Branches = ["master", Stable] };

    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void ReleasesFromAListedBranchWithoutTouchingTheDefaultBranch()
    {
        SwitchToStable();
        var master = fixture.Git.Git.RemoteBranch("origin", "master");

        var result = fixture.Run(config: Listed);

        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", Stable));
        Assert.Equal(master, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Contains("<Version>1.2.4</Version>", fixture.Remote(Stable, "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Contains("<Version>1.2.3</Version>", fixture.Remote("master", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Contains(("example.widget", "1.2.3"), fixture.Feed.Packages.Keys);
        Assert.False(fixture.GitHub.Releases["v1.2.3"].Latest);
        Assert.Contains($"Pushed {Stable} and v1.2.3 to origin.", fixture.Progress);
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void KeepsAReleaseFromTheListedDefaultBranchLatest()
    {
        var result = fixture.Run(config: Listed);

        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.True(fixture.GitHub.Releases["v1.2.3"].Latest);
    }

    [Fact]
    public void RefusesABranchThatIsNotListed()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable-fix");

        Assert.Equal("Releases run on the branches master, 1-2-stable, not on 1-2-stable-fix.", fixture.Fails(config: Listed).Message);
    }

    [Fact]
    public void RefusesTheDefaultBranchWhenItIsNotListed()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [], Branches = [Stable] });

        Assert.Equal("Releases run on the branches 1-2-stable, not on master.", error.Message);
    }

    [Fact]
    public void RefusesADetachedHead()
    {
        fixture.Git.Run("switch", "--quiet", "--detach");

        Assert.Equal("Releases run on the branches master, 1-2-stable, not on a detached HEAD.", fixture.Fails(config: Listed).Message);
    }

    [Fact]
    public void StillNeedsTheDefaultBranch()
    {
        SwitchToStable();
        fixture.Git.Runner.Check(["git", "--git-dir", fixture.Git.Remote, "symbolic-ref", "HEAD", "refs/heads/missing"], fixture.Git.Temporary);

        Assert.Equal("Could not find the default branch of origin. Set \"default-branch\" in npr.json.", fixture.Fails(config: Listed).Message);
    }

    [Fact]
    public void RequiresTheTipOfTheListedBranch()
    {
        SwitchToStable();
        fixture.Git.PushElsewhere(Stable);

        var error = fixture.Fails(config: Listed);

        Assert.Contains($"not at the tip of origin/{Stable}", error.Message, StringComparison.Ordinal);
        Assert.EndsWith($"Pull or reset to origin/{Stable} first.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresTheListedBranchOnTheRemote()
    {
        fixture.Git.Run("switch", "--quiet", "-c", Stable);

        Assert.Equal("origin has no branch 1-2-stable.", fixture.Fails(config: Listed).Message);
    }

    [Fact]
    public void IgnoresTheDefaultBranchMovingDuringTheRelease()
    {
        SwitchToStable();
        string? other = null;
        var hooks = new LifecycleHooks().After(ReleaseStep.Publish, _ => other = fixture.Git.PushElsewhere());

        var result = fixture.Run(config: Listed, hooks: hooks);

        Assert.Equal(other, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", Stable));
    }

    [Fact]
    public void KeepsTheRemoteUnchangedWhenTheListedBranchMovesDuringTheRelease()
    {
        SwitchToStable();
        var master = fixture.Git.Git.RemoteBranch("origin", "master");
        string? other = null;
        var hooks = new LifecycleHooks().After(ReleaseStep.Publish, _ => other = fixture.Git.PushElsewhere(Stable));

        var error = fixture.Fails(config: Listed, hooks: hooks);

        Assert.StartsWith("Pushing to origin was rejected, and the remote did not change.", error.Message, StringComparison.Ordinal);
        Assert.Equal(other, fixture.Git.Git.RemoteBranch("origin", Stable));
        Assert.Equal(master, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void ReleasesFromAListedBranchWithTheCommandLine()
    {
        SwitchToStable();
        fixture.Write("npr.json", """{ "validation": [], "branches": ["master", "1-2-stable"] }""");
        fixture.Git.Run("add", "npr.json");
        fixture.Git.Run("commit", "--quiet", "-m", "Add npr.json.");
        fixture.Git.Git.Push("origin", Stable);
        var master = fixture.Git.Git.RemoteBranch("origin", "master");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        fixture.Environment["RUNNER_TEMP"] = fixture.Git.Temporary;

        var (code, output, error) = fixture.Cli("release");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(fixture.Git.Git.RemoteBranch("origin", Stable), json.RootElement.GetProperty("development-commit").GetString());
        Assert.Equal(master, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Contains($"Pushed {Stable} and v1.2.3 to origin.", error, StringComparison.Ordinal);
        Assert.False(fixture.GitHub.Releases["v1.2.3"].Latest);
    }

    [Fact]
    public void RefusesAnUnlistedBranchWithTheCommandLine()
    {
        fixture.Commit("npr.json", """{ "validation": [], "branches": ["master", "1-2-stable"] }""");
        fixture.Git.Run("switch", "--quiet", "-c", "2-0-stable");
        fixture.Environment["RUNNER_TEMP"] = fixture.Git.Temporary;

        var (code, output, error) = fixture.Cli("release");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("Releases run on the branches master, 1-2-stable, not on 2-0-stable.", error, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Requests);
        Assert.Empty(fixture.GitHub.Requests);
    }

    public void Dispose() => fixture.Dispose();

    private void SwitchToStable()
    {
        fixture.Git.Run("switch", "--quiet", "-c", Stable);
        fixture.Git.Git.Push("origin", Stable);
    }
}
