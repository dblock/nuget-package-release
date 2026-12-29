using System.Net;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Failures part way through a release, and the reruns that finish it from what Git and nuget.org show.
/// </summary>
public sealed class ReleaseEngineRecoveryTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void ReusesPublishedPackagesWhenARerunFinishesTheRelease()
    {
        var crash = new LifecycleHooks().After(ReleaseStep.Publish, _ => throw new ReleaseException("The runner stopped."));
        Assert.Equal("The runner stopped.", fixture.Fails(hooks: crash).Message);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        var published = fixture.Feed.Packages[("example.widget", "1.2.3")];
        fixture.Progress.Clear();

        var result = fixture.Run();

        Assert.Equal(["reused", "reused"], result.Packages.Select(package => package.Outcome));
        Assert.Same(published, fixture.Feed.Packages[("example.widget", "1.2.3")]);
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Contains("Example.Widget 1.2.3 is already on nuget.org with the same contents.", fixture.Progress);
        Assert.Contains("Pushing Example.Widget.1.2.3.snupkg again, since its package was already published.", fixture.Progress);
        Assert.Contains("Kept the existing Example.Widget.1.2.3.snupkg.", fixture.Progress);
        Assert.Equal(["PUT /api/v2/package", "PUT /api/v2/symbolpackage", "PUT /api/v2/symbolpackage"], fixture.Feed.Requests.Where(request => request.StartsWith("PUT", StringComparison.Ordinal)));
    }

    [Fact]
    public void RefusesAPublishedVersionWithOtherContents()
    {
        var other = PackageFixture.WritePackage(Path.Combine(fixture.Git.Temporary, "other"), "Example.Widget.1.2.3.nupkg", "Example.Widget", "1.2.3");
        fixture.Feed.Publish(other);

        var error = fixture.Fails();

        Assert.Equal("nuget.org already has Example.Widget 1.2.3 with other contents. nuget.org never replaces a version, so release a new version instead.", error.Message);
        Assert.Equal(0, fixture.ApiKeyCalls);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void StopsWhenNuGetHasTheVersionButDoesNotServeItYet()
    {
        fixture.Feed.PushStatus = fileName => HttpStatusCode.Conflict;

        var error = fixture.Fails();

        Assert.Equal("nuget.org already has Example.Widget 1.2.3, but does not serve it yet. Run the release again once it does.", error.Message);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void StopsWhenNuGetListsTheVersionButDoesNotServeTheDownload()
    {
        fixture.Feed.Publish(fixture.Run(ReleaseMode.Prepare).Packages.Select(package => Path.Combine(fixture.Artifacts, "packages", package.FileName)).First(path => path.EndsWith(".nupkg", StringComparison.Ordinal)));
        fixture.Feed.ServesDownloads = false;

        var error = fixture.Fails();

        Assert.Equal("nuget.org already has Example.Widget 1.2.3, but does not serve it yet. Run the release again once it does.", error.Message);
        Assert.Equal(["PUT /api/v2/package"], fixture.Feed.Requests.Where(request => request.StartsWith("PUT", StringComparison.Ordinal)));
    }

    [Fact]
    public void KeepsTheRemoteUnchangedWhenItMovesDuringTheRelease()
    {
        var before = fixture.Git.Git.RemoteBranch("origin", "master");
        string? other = null;
        var hooks = new LifecycleHooks().After(ReleaseStep.Publish, _ => other = fixture.Git.PushElsewhere());

        var error = fixture.Fails(hooks: hooks);

        Assert.StartsWith("Pushing to origin was rejected, and the remote did not change.", error.Message, StringComparison.Ordinal);
        Assert.NotEqual(before, other);
        Assert.Equal(other, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Contains(("example.widget", "1.2.3"), fixture.Feed.Packages.Keys);
        Assert.Empty(fixture.GitHub.Requests);

        var rerun = fixture.Fails();

        Assert.Contains("not at the tip of origin/master", rerun.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PushesOnlyTheBranchWhenTheTagIsAlreadyThere()
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Publish, _ => fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.2.3"));

        var result = fixture.Run(hooks: hooks);

        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.True(fixture.Git.Git.IsAncestor(result.Commit, result.DevelopmentCommit!));
    }

    [Fact]
    public void FinishesTheGitHubReleaseOnARerun()
    {
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post ? HttpStatusCode.BadGateway : null;
        var error = fixture.Fails();
        Assert.StartsWith("POST https://api.example.com/repos/example/widget/releases failed with 502 Bad Gateway.", error.Message, StringComparison.Ordinal);
        var released = fixture.Git.Git.RemoteTag("origin", "v1.2.3");
        Assert.Equal(released, fixture.Git.Git.RemoteBranch("origin", "master"));
        fixture.GitHub.Fail = request => null;
        fixture.Progress.Clear();

        var result = fixture.Run();

        Assert.Equal(released, result.Commit);
        Assert.Contains("origin already has v1.2.3 and the release commit.", fixture.Progress);
        Assert.Equal("- A widget.", fixture.GitHub.Releases["v1.2.3"].Body);
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Fact]
    public void KeepsEditedNotesOnARerun()
    {
        fixture.GitHub.Fail = request => request.RequestUri!.Host == SimulatedReleaseHost.Uploads.Host ? HttpStatusCode.BadGateway : null;
        fixture.Fails();
        fixture.GitHub.Releases["v1.2.3"].Body = "- A widget, explained by a person.";
        fixture.GitHub.Fail = request => null;

        fixture.Run();

        Assert.Equal("- A widget, explained by a person.", fixture.GitHub.Releases["v1.2.3"].Body);
        Assert.Equal(2, fixture.GitHub.Releases["v1.2.3"].Assets.Count);
    }

    [Fact]
    public void ReconcilesAGitHubReleaseWithMissingFiles()
    {
        fixture.GitHub.Fail = request => request.RequestUri!.Host == SimulatedReleaseHost.Uploads.Host ? HttpStatusCode.BadGateway : null;
        var error = fixture.Fails();
        Assert.StartsWith("POST https://uploads.example.com/repos/example/widget/releases/1/assets?name=Example.Widget.1.2.3.nupkg failed with 502 Bad Gateway.", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.GitHub.Releases["v1.2.3"].Assets);
        fixture.GitHub.Fail = request => null;
        fixture.Progress.Clear();

        fixture.Run();

        Assert.Contains("Reconciled the GitHub Release v1.2.3.", fixture.Progress);
        Assert.Equal(2, fixture.GitHub.Releases["v1.2.3"].Assets.Count);
    }

    [Fact]
    public void RecreatesARemoteBranchThatDisappeared()
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Publish, _ =>
        {
            fixture.Git.Runner.Check(["git", "--git-dir", fixture.Git.Remote, "config", "receive.denyDeleteCurrent", "ignore"], fixture.Git.Temporary);
            fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.2.3", ":refs/heads/master");
        });

        var result = fixture.Run(hooks: hooks);

        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void ReportsAFailedPushOfTheNextVersion()
    {
        var hooks = new LifecycleHooks().Before(ReleaseStep.Next, _ => fixture.Git.PushElsewhere());

        var error = fixture.Fails(hooks: hooks);

        Assert.StartsWith("1.2.3 is released, but pushing the next development version failed. Commit 1.2.4 to master by hand.\nPushing to origin was rejected", error.Message, StringComparison.Ordinal);
        Assert.IsType<ReleaseException>(error.InnerException);
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal("Other change.", fixture.Subject("master"));
    }

    public void Dispose() => fixture.Dispose();
}
