using System.Net;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// A workflow rerun checks out the commit the release started from, not the release commit that the failed run already pushed.
/// </summary>
public sealed class ReleaseEngineRerunTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();
    private string source;

    public ReleaseEngineRerunTests() => source = fixture.Git.Git.Commit("HEAD")!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinishesTheGitHubReleaseOnARerunFromTheSourceCommit(bool hasTag)
    {
        var released = FailAtGitHub();
        CheckOutSource(hasTag);

        var result = fixture.Run();

        Assert.Equal(released, result.Commit);
        Assert.Equal(["reused", "reused"], result.Packages.Select(package => package.Outcome));
        Assert.Contains($"Reusing the release commit {released} of v1.2.3.", fixture.Progress);
        Assert.Equal("- A widget.", fixture.GitHub.Releases["v1.2.3"].Body);
        Assert.Equal(2, fixture.GitHub.Releases["v1.2.3"].Assets.Count);
        Assert.Equal(released, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Equal("Prepare for 1.2.4 development.", fixture.Subject("master"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeepsTheNextVersionThatTheFailedRunPushed(bool fromSource)
    {
        var crash = new LifecycleHooks().Before(ReleaseStep.Verify, _ => throw new ReleaseException("The runner stopped."));
        fixture.Fails(hooks: crash);
        var released = fixture.Git.Git.RemoteTag("origin", "v1.2.3")!;
        var development = fixture.Git.Git.RemoteBranch("origin", "master");
        Assert.NotEqual(released, development);
        fixture.Git.Run("reset", "--quiet", "--hard", fromSource ? source : released);

        var result = fixture.Run();

        Assert.Equal(released, result.Commit);
        Assert.Equal(development, result.DevelopmentCommit);
        Assert.Equal(development, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Contains("origin/master already has version 1.2.4, so no next development version is committed.", fixture.Progress);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PassesThePreflightOfARerun(bool bumped)
    {
        var step = bumped ? ReleaseStep.Verify : ReleaseStep.Host;
        fixture.Fails(hooks: new LifecycleHooks().Before(step, _ => throw new ReleaseException("The runner stopped.")));
        var released = fixture.Git.Git.RemoteTag("origin", "v1.2.3")!;
        CheckOutSource(hasTag: false);

        var result = new ReleaseEngine(fixture.Options()).Preflight();

        Assert.Contains($"v1.2.3 was released from HEAD, so a release reuses its commit {released}.", result.Checks);
        Assert.Contains("master is clean, and origin has v1.2.3 from an earlier run of this release.", result.Checks);
        Assert.Contains("origin would accept pushing master.", result.Checks);
        Assert.Equal(source, fixture.Git.Git.Commit("HEAD"));
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
    }

    [Fact]
    public void FinishesARerunInTwoPhases()
    {
        FailAtGitHub();
        CheckOutSource(hasTag: false);
        var released = fixture.Git.Git.RemoteTag("origin", "v1.2.3");

        var options = fixture.Options();
        new ReleaseEngine(options).Run(ReleaseMode.Prepare);
        var result = new ReleaseEngine(options).Run(ReleaseMode.PublishPhase);

        Assert.Equal(released, result.Commit);
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Fact]
    public void RefusesARerunWhoseTagWasNotMadeFromHead()
    {
        fixture.Commit("first.txt", "first\n");
        FailAtGitHub();
        CheckOutSource(hasTag: false);

        var error = fixture.Fails();

        Assert.Equal("The tag v1.2.3 already exists on origin.", error.Message);
    }

    [Fact]
    public void RefusesARerunWhoseTagIsNotOnTheBranch()
    {
        FailAtGitHub();
        fixture.Git.Run("push", "--quiet", "--force", "origin", $"{source}:refs/heads/master");
        CheckOutSource(hasTag: false);

        var error = fixture.Fails();

        Assert.Equal("The tag v1.2.3 already exists on origin.", error.Message);
    }

    [Fact]
    public void RefusesARerunWhenTheTagWasNotMadeByARelease()
    {
        fixture.Commit("first.txt", "first\n");
        fixture.Git.Run("tag", "v1.2.3");
        fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.2.3");
        CheckOutSource(hasTag: false);

        var error = fixture.Fails();

        Assert.Equal("The tag v1.2.3 already exists on origin.", error.Message);
    }

    [Fact]
    public void RefusesARerunAfterALaterRelease()
    {
        FailAtGitHub();
        fixture.GitHub.Fail = request => null;
        fixture.Git.Run("tag", "v1.2.4");
        fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.2.4");
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Later.");
        fixture.Git.Run("tag", "v1.3.0");
        fixture.Git.Run("push", "--quiet", "origin", "refs/heads/master", "refs/tags/v1.3.0");
        CheckOutSource(hasTag: true);

        var error = fixture.Fails();

        Assert.StartsWith("The version 1.2.3 must be higher than 1.3.0, which v1.3.0 released in the history of master.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, ReleaseWorkflow.Semantic, "1.0.0")]
    [InlineData("2.0.0", ReleaseWorkflow.Numeric, "2.0.0")]
    public void FinishesARerunOfAVersionThatIsNotInTheVersionFile(string? requested, ReleaseWorkflow workflow, string released)
    {
        fixture.Commit("CHANGELOG.md", ReleaseFixture.Changelog.Replace("## 1.2.3 (Next)", $"## {released} (Next)", StringComparison.Ordinal));
        source = fixture.Git.Git.Commit("HEAD")!;
        var config = new Configuration { Validation = [], Workflow = workflow };
        ReleaseOptions Options() => fixture.Options(config) with { Version = requested is null ? null : ReleaseVersion.Parse(requested) };
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post ? HttpStatusCode.BadGateway : null;
        var failure = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options()).Run(ReleaseMode.Release));
        Assert.StartsWith("POST ", failure.Message, StringComparison.Ordinal);
        fixture.GitHub.Fail = request => null;
        CheckOutSource(tag: $"v{released}");

        var result = new ReleaseEngine(Options()).Run(ReleaseMode.Release);

        Assert.Equal(released, result.Version.ToString());
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", $"v{released}"));
        // The semantic workflow commits no next development version.
        Assert.Equal(result.DevelopmentCommit ?? result.Commit, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Fact]
    public void KeepsAVersionThatWasCommittedByHandAfterTheRelease()
    {
        var released = FailAtGitHub();
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("<Version>1.2.3</Version>", "<Version>1.3.0</Version>", StringComparison.Ordinal));
        var tip = fixture.Git.Git.RemoteBranch("origin", "master");
        CheckOutSource();

        var result = fixture.Run();

        Assert.Equal(released, result.Commit);
        Assert.Null(result.DevelopmentCommit);
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Contains("origin/master already has version 1.3.0, so no next development version is committed.", fixture.Progress);
    }

    [Fact]
    public void PublishesTheReleaseButNotTheNextVersionWhenTheBranchHasOtherCommits()
    {
        var released = FailAtGitHub();
        fixture.Commit("fix.txt", "fix\n");
        var tip = fixture.Git.Git.RemoteBranch("origin", "master");
        CheckOutSource();

        var preflight = new ReleaseEngine(fixture.Options()).Preflight();
        var error = fixture.Fails();

        Assert.Contains("origin would accept pushing master. It has other commits since the release commit, so the release will stop at the next development version, which takes a commit by hand.", preflight.Checks);
        Assert.StartsWith("1.2.3 is released, but pushing the next development version failed. Commit 1.2.4 to master by hand.", error.Message, StringComparison.Ordinal);
        Assert.Equal(released, fixture.GitHub.Releases.Count == 1 ? fixture.Git.Git.RemoteTag("origin", "v1.2.3") : null);
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Fact]
    public void WaitsForGitHubToShowThePushedTag()
    {
        var misses = 2;
        fixture.GitHub.Fail = request => IsTagLookup(request) && misses-- > 0 ? HttpStatusCode.NotFound : null;

        fixture.Run();

        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], fixture.Sleeps.Take(2));
        Assert.Single(fixture.GitHub.Releases);
    }

    [Fact]
    public void CreatesNoReleaseForATagThatGitHubDoesNotShow()
    {
        fixture.GitHub.Fail = request => IsTagLookup(request) ? HttpStatusCode.NotFound : null;

        var error = fixture.Fails();

        Assert.Equal("GitHub does not show the tag v1.2.3 of example/widget, so no GitHub Release is created, which would tag the default branch. Run the release again.", error.Message);
        Assert.Empty(fixture.GitHub.Releases);
        Assert.Equal(5, fixture.Sleeps.Count);
    }

    public void Dispose() => fixture.Dispose();

    private static bool IsTagLookup(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.EndsWith("/git/ref/tags/v1.2.3", StringComparison.Ordinal);

    // The release commit and the tag are pushed, and the branch is still at the release commit.
    private string FailAtGitHub()
    {
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post ? HttpStatusCode.BadGateway : null;
        fixture.Fails();
        fixture.GitHub.Fail = request => null;
        fixture.Progress.Clear();
        return fixture.Git.Git.RemoteTag("origin", "v1.2.3")!;
    }

    private void CheckOutSource(bool hasTag = false, string tag = "v1.2.3")
    {
        fixture.Git.Run("reset", "--quiet", "--hard", source);
        if (!hasTag)
        {
            fixture.Git.Run("tag", "--delete", tag);
        }
    }
}
