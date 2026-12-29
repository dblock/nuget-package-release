namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases with <c>branch-updates</c> set to <c>pull-request</c>, which reach their branch through a pull request.
/// </summary>
public sealed class PullRequestReleaseTests : IDisposable
{
    private static readonly Configuration Pull = new() { Validation = [], BranchUpdates = BranchUpdates.PullRequest };

    private static readonly Configuration WithNext = Pull with { NextVersion = NextVersion.Patch };

    private static readonly Configuration Semantic = Pull with { Workflow = ReleaseWorkflow.Semantic, ChangelogFormat = ChangelogFormat.Disabled };

    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void PushesTheTagAndOpensOnePullRequest()
    {
        var source = Head;

        var result = Run(WithNext);

        Assert.Equal(source, RemoteMaster);
        Assert.Equal(source, Head);
        Assert.Empty(fixture.Git.Git.Status());
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal("Release 1.2.3.\n\nBranch-Updates: pull-request", fixture.Git.Run("log", "-1", "--format=%B", result.Commit).Trim());
        Assert.Contains("## 1.2.3 (2026/12/07)", fixture.Remote("v1.2.3", "CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "release/v1.2.3"));
        Assert.Equal(result.Commit, fixture.Git.Git.Commit($"{result.DevelopmentCommit}^"));
        Assert.Contains("<Version>1.2.4</Version>", fixture.Remote("release/v1.2.3", "Directory.Build.props"), StringComparison.Ordinal);
        var pull = Assert.Single(fixture.GitHub.PullRequests);
        Assert.Equal(("Release 1.2.3", "release/v1.2.3", "master"), (pull.Title, pull.Head, pull.Base));
        Assert.Equal($"This pull request brings release 1.2.3 to `master`. The release is already published.\n\n- {result.Commit} is the release commit, tagged `v1.2.3`.\n- {result.DevelopmentCommit} prepares for 1.2.4 development.\n\nMerge it before the next release. Any merge method works.\n", pull.Body);
        Assert.Equal(pull.Url, result.PullRequest);
        Assert.Contains($"Opened the pull request {pull.Url}. Merge it into master before the next release.", fixture.Progress);
        Assert.Contains($"Returned the checkout to {source}.", fixture.Progress);
    }

    [Fact]
    public void OpensNoPullRequestWithoutACommit()
    {
        var config = Pull with { ChangelogFormat = ChangelogFormat.Disabled, NextVersion = NextVersion.Disabled };

        var result = Run(config);

        Assert.Equal(Head, result.Commit);
        Assert.Null(result.PullRequest);
        Assert.Empty(fixture.GitHub.PullRequests);
        Assert.Null(fixture.Git.Git.RemoteBranch("origin", "release/v1.2.3"));
        Bump("1.2.4");
        Run(config);
    }

    [Fact]
    public void OpensAPullRequestForOnlyTheNextVersion()
    {
        var source = Head;

        var result = Run(WithNext with { ChangelogFormat = ChangelogFormat.Disabled });

        Assert.Equal(source, result.Commit);
        Assert.Equal(source, fixture.Git.Git.Commit($"{result.DevelopmentCommit}^"));
        Assert.DoesNotContain("release commit", Assert.Single(fixture.GitHub.PullRequests).Body, StringComparison.Ordinal);
        Merge("merge");
        Assert.Equal("1.2.4", Run(WithNext with { ChangelogFormat = ChangelogFormat.Disabled }).Version.ToString());
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("squash")]
    [InlineData("rebase")]
    public void ReleasesAgainAfterAnyMerge(string method)
    {
        Run(WithNext);
        fixture.Git.PushElsewhere();
        Merge(method);
        Assert.Contains("## 1.2.4 (Next)", fixture.Read("CHANGELOG.md"), StringComparison.Ordinal);
        fixture.Commit("CHANGELOG.md", fixture.Read("CHANGELOG.md").Replace("- Your contribution here.", "- A wheel.\n- Your contribution here.", StringComparison.Ordinal));

        var result = Run(WithNext);

        Assert.Equal("1.2.4", result.Version.ToString());
        Assert.Equal(["v1.2.3", "v1.2.4"], fixture.GitHub.Releases.Keys.Order());
        Assert.Equal("release/v1.2.4", fixture.GitHub.PullRequests[^1].Head);
    }

    [Theory]
    [InlineData("merge", "main")]
    [InlineData("squash", "main")]
    [InlineData("rebase", "main")]
    [InlineData("merge", "1-2-stable")]
    [InlineData("squash", "1-2-stable")]
    [InlineData("rebase", "1-2-stable")]
    public void ReleasesFromABranchThatHasTheMergeOfAnother(string method, string branch)
    {
        // A new name of the default branch, or a maintenance branch cut from it.
        var config = WithNext with { Branches = ["master", branch] };
        Run(config);
        Merge(method);
        fixture.Git.Run("switch", "--quiet", "-c", branch);
        fixture.Commit("CHANGELOG.md", fixture.Read("CHANGELOG.md").Replace("- Your contribution here.", "- A wheel.\n- Your contribution here.", StringComparison.Ordinal));
        fixture.Git.Run("push", "--quiet", "origin", branch);

        Assert.Equal("1.2.4", Run(config).Version.ToString());
        Assert.Equal(branch, fixture.GitHub.PullRequests[^1].Base);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefusesABranchWithoutTheMergeOfAnother(bool known)
    {
        var config = WithNext with { Branches = ["master", "1-2-stable"] };
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Run("push", "--quiet", "origin", "1-2-stable");
        fixture.Git.Run("switch", "--quiet", "master");
        Run(config);
        Merge("squash");
        fixture.Git.Run("switch", "--quiet", "1-2-stable");
        if (!known)
        {
            fixture.GitHub.PullRequests[0].MergeCommit = new string('a', 40);
        }

        fixture.Commit("CHANGELOG.md", "# Changelog\n\n## 1.3.0 (Next)\n\n- A wheel.\n");
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "1.3.0", StringComparison.Ordinal));
        fixture.Git.Run("push", "--quiet", "origin", "1-2-stable");

        Assert.StartsWith("The pull request of the last release 1.2.3 does not go to 1-2-stable: https://github.com/example/widget/pull/1. Merge the tag v1.2.3 into 1-2-stable,", Assert.Throws<ReleaseException>(() => Run(config)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("open", "The pull request of the last release 1.2.3 is still open: https://github.com/example/widget/pull/1. Merge it before the next release.")]
    [InlineData("closed", "The pull request of the last release 1.2.3 was closed without merging: https://github.com/example/widget/pull/1. Reopen and merge it, or merge the tag v1.2.3 into master, before the next release.")]
    [InlineData("missing", "The last release 1.2.3 has no pull request from release/v1.2.3 into master. Release again with the version 1.2.3 to open it, and merge it before the next release.")]
    [InlineData("fork", "The last release 1.2.3 has no pull request from release/v1.2.3 into master. Release again with the version 1.2.3 to open it, and merge it before the next release.")]
    [InlineData("elsewhere", "The pull request of the last release 1.2.3 does not go to master: https://github.com/example/widget/pull/1. Change its base to master and merge it, or merge the tag v1.2.3 into master, before the next release.")]
    public void WaitsForTheMergeOfTheLastRelease(string state, string message)
    {
        Run();
        switch (state)
        {
            case "closed":
                fixture.GitHub.PullRequests[0].State = "closed";
                break;
            case "missing":
                fixture.GitHub.PullRequests.Clear();
                break;
            case "fork":
                fixture.GitHub.PullRequests.Clear();
                fixture.GitHub.AddPullRequest("release/v1.2.3", "master", headRepository: "someone/widget").State = "merged";
                break;
            case "elsewhere":
                fixture.GitHub.PullRequests[0].Base = "other";
                break;
        }

        Bump("1.3.0");

        Assert.Equal(message, Fails().Message);
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(Pull)).Preflight()).Message);
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void ReleasesAgainAfterTheTagIsMerged()
    {
        Run(WithNext);
        fixture.GitHub.PullRequests[0].State = "closed";
        fixture.Git.Run("merge", "--quiet", "--ff-only", "v1.2.3");
        fixture.Git.Git.Push("origin", "master");
        Bump("1.3.0");

        Assert.Equal("1.3.0", Run().Version.ToString());
    }

    [Fact]
    public void DoesNotWaitForATagOnlyRelease()
    {
        new ReleaseEngine(fixture.Options(Pull with { BranchUpdates = BranchUpdates.None, ChangelogFormat = ChangelogFormat.Disabled }) with { Version = ReleaseVersion.Parse("1.2.4") }).Run(ReleaseMode.Release);
        Reset("HEAD^");
        Bump("1.3.0");

        Assert.Equal("1.3.0", Run().Version.ToString());
    }

    [Fact]
    public void BelongsToTheBranchAfterTheSettingChanged()
    {
        Bump("1.4.0");
        Run();
        Bump("1.3.0");

        Assert.StartsWith("The version 1.3.0 must be higher than 1.4.0, which v1.4.0 released in the history of master.", fixture.Fails().Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("release/v1.2.3", "The branch release/v1.2.3 exists on origin, but 1.2.3 is not released. Delete the branch before the release.")]
    [InlineData("release", "The branch release on origin leaves no room for the branch release/v1.2.3 of the release pull request. Rename or delete it.")]
    public void NeedsAFreeBranch(string branch, string message)
    {
        fixture.Git.Run("push", "--quiet", "origin", $"HEAD:refs/heads/{branch}");

        Assert.Equal(message, Fails().Message);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void FinishesAReleaseWhosePullRequestWasRefused()
    {
        var source = Head;
        fixture.GitHub.ActionsMayCreatePullRequests = false;

        var error = Fails(WithNext);

        Assert.StartsWith("1.2.3 is released, but its pull request could not be opened. Release again with the version 1.2.3 to open it.\nTurn on \"Allow GitHub Actions to create and approve pull requests\" in Settings > Actions > General.\n", error.Message, StringComparison.Ordinal);
        Assert.Equal(source, Head);
        var development = fixture.Git.Git.RemoteBranch("origin", "release/v1.2.3");
        fixture.GitHub.ActionsMayCreatePullRequests = true;
        fixture.Git.PushElsewhere();

        var result = Run(WithNext);

        Assert.Equal(development, result.DevelopmentCommit);
        Assert.Equal(result.PullRequest, Assert.Single(fixture.GitHub.PullRequests).Url);
        Assert.All(result.Packages, package => Assert.Equal("reused", package.Outcome));
        Assert.Equal(source, Head);
    }

    [Fact]
    public void ExplainsAMissingPermission()
    {
        Assert.Equal("Grant pull-requests: write to the release job.", ReleasePullRequests.Advice("Resource not accessible by integration"));
        Assert.Null(ReleasePullRequests.Advice("Validation Failed"));
    }

    [Fact]
    public void SaysHowToFinishWhenTheLookupFails()
    {
        fixture.GitHub.Fail = request => request.RequestUri!.AbsolutePath.EndsWith("/pulls", StringComparison.Ordinal) ? System.Net.HttpStatusCode.Forbidden : null;

        Assert.StartsWith("1.2.3 is released, but its pull request could not be opened. Release again with the version 1.2.3 to open it.\n", Fails().Message, StringComparison.Ordinal);
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Theory]
    [InlineData("open")]
    [InlineData("merged")]
    [InlineData("closed")]
    public void LeavesAnExistingPullRequestAlone(string state)
    {
        var first = Run(WithNext);
        fixture.GitHub.PullRequests[0].State = state;
        fixture.Git.Run("push", "--quiet", "origin", "--delete", "release/v1.2.3");

        var second = Run(WithNext);

        Assert.Equal(first.Commit, second.Commit);
        Assert.Equal(first.PullRequest, second.PullRequest);
        Assert.Null(second.DevelopmentCommit);
        Assert.Single(fixture.GitHub.PullRequests);
        Assert.Null(fixture.Git.Git.RemoteBranch("origin", "release/v1.2.3"));
    }

    [Fact]
    public void StopsAtABranchThatTheReleaseDidNotMake()
    {
        Run(WithNext);
        fixture.GitHub.PullRequests.Clear();
        fixture.Git.Run("push", "--quiet", "--force", "origin", "HEAD:refs/heads/release/v1.2.3");

        Assert.EndsWith("The branch release/v1.2.3 on origin has commits that this release did not make. Delete it, and release again with the version 1.2.3 to open its pull request.", Fails(WithNext).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OpensNothingWhenTheBranchHasTheReleaseCommit()
    {
        var released = Run();
        fixture.GitHub.PullRequests.Clear();
        fixture.Git.Run("merge", "--quiet", "--ff-only", "v1.2.3");
        fixture.Git.Git.Push("origin", "master");

        var again = Run();

        Assert.Equal(released.Commit, again.Commit);
        Assert.Null(again.PullRequest);
        Assert.Equal(released.Commit, Head);
        Assert.Empty(fixture.GitHub.PullRequests);
        Assert.Contains("origin/master already has the release commit of v1.2.3, so no pull request is opened.", fixture.Progress);
    }

    [Fact]
    public void WarnsAboutAChangelogThatChangedMeanwhile()
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Push, _ =>
        {
            var other = Clone();
            File.AppendAllText(Path.Combine(other, "CHANGELOG.md"), "\nLater.\n");
            In(other, "commit", "--quiet", "--all", "-m", "Change the changelog.");
            In(other, "push", "--quiet", "origin", "master");
        });

        new ReleaseEngine(fixture.Options(Pull, hooks)).Run(ReleaseMode.Release);

        Assert.Contains("CHANGELOG.md changed on master after the source commit of the release. Move any entry that merges into the 1.2.3 section before you merge the pull request.", fixture.Progress);
        Assert.EndsWith("> [!WARNING]\n> `CHANGELOG.md` changed on `master` after the source commit of this release. An entry that was added since then can merge into the 1.2.3 section without a conflict. Move such an entry to the unreleased section before merging.\n", fixture.GitHub.PullRequests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleasesBehindTheBranchOnlyInALaterAttempt()
    {
        var source = Head;
        var tip = fixture.Git.PushElsewhere();
        Assert.Equal($"master is at {source}, not at the tip of origin/master, {tip}. Pull or reset to origin/master first.", Fails().Message);

        var result = new ReleaseEngine(fixture.Options(Pull) with { RunAttempt = 2 }).Run(ReleaseMode.Release);

        Assert.Equal(source, fixture.Git.Git.Commit($"{result.Commit}^"));
        Assert.Equal(tip, RemoteMaster);
    }

    [Fact]
    public void NeverReleasesTheSameChangesAgainInALaterAttempt()
    {
        var source = Head;
        Run();
        Merge("squash");
        Reset(source);
        var options = fixture.Options(Pull) with { RunAttempt = 2, Version = ReleaseVersion.Parse("1.3.0") };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Equal($"v1.2.3 was already released from {source} or a later commit of master, so its changes would be released again. Start a new release from the tip of master.", error.Message);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
    }

    // A job of GitHub Actions starts from a new checkout.
    [Fact]
    public void FinishesAReleaseWithoutItsLocalTag()
    {
        var first = Run(WithNext);
        fixture.GitHub.PullRequests.Clear();
        fixture.Git.Run("tag", "--delete", "v1.2.3");
        fixture.Git.Run("reflog", "expire", "--expire=now", "--all");
        fixture.Git.Run("gc", "--quiet", "--prune=now");

        var again = Run(WithNext);

        Assert.Equal((first.Commit, first.DevelopmentCommit), (again.Commit, again.DevelopmentCommit));
        Assert.Single(fixture.GitHub.PullRequests);
    }

    [Fact]
    public void OpensThePullRequestForAMaintenanceBranch()
    {
        var config = Pull with { Branches = ["master", "1-2-stable"] };
        fixture.Git.Run("push", "--quiet", "origin", "HEAD:refs/heads/1-2-stable");
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");

        Run(config);

        Assert.Equal("1-2-stable", Assert.Single(fixture.GitHub.PullRequests).Base);
        Assert.False(fixture.GitHub.Releases["v1.2.3"].Latest);
    }

    [Fact]
    public void ReleasesAPrereleaseThroughAPullRequest()
    {
        Bump("1.3.0-rc.1");

        var result = Run();

        Assert.Equal("Release 1.3.0-rc.1", Assert.Single(fixture.GitHub.PullRequests).Title);
        Assert.StartsWith("The pull request of the last release 1.3.0-rc.1 is still open", LaterRelease("1.3.0").Message, StringComparison.Ordinal);
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.3.0-rc.1"));
    }

    [Theory]
    [InlineData(ReleaseStep.Commit)]
    [InlineData(ReleaseStep.Build)]
    [InlineData(ReleaseStep.Publish)]
    [InlineData(ReleaseStep.Push)]
    [InlineData(ReleaseStep.Host)]
    [InlineData(ReleaseStep.Next)]
    public void ReturnsToTheBranchAfterAFailureAndResumes(ReleaseStep step)
    {
        var source = Head;
        var hooks = new LifecycleHooks().After(step, _ => throw new ReleaseException("Stop."));
        Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(WithNext, hooks)).Run(ReleaseMode.Release));

        Assert.Equal(source, Head);
        Assert.Empty(fixture.Git.Git.Status());
        var result = Run(WithNext);

        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Single(fixture.GitHub.PullRequests);
        Assert.Equal(source, Head);
    }

    [Fact]
    public void FinishesAReleaseWhoseTagWasNotPushedAfterTheBranchMoved()
    {
        var hooks = new LifecycleHooks().Before(ReleaseStep.Push, _ => throw new ReleaseException("Stop."));
        Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(Pull, hooks)).Run(ReleaseMode.Release));
        var tagged = fixture.Git.Git.LocalTag("v1.2.3");
        fixture.Git.PushElsewhere();

        Assert.Equal(tagged, Run().Commit);
        Assert.Equal(tagged, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void FinishesAnExplicitReleaseFromALaterCommit()
    {
        var first = Run(WithNext);
        fixture.GitHub.PullRequests.Clear();
        fixture.Git.Run("push", "--quiet", "origin", "--delete", "release/v1.2.3");
        fixture.Commit("A.md", "A.\n");
        var head = Head;

        var result = new ReleaseEngine(fixture.Options(WithNext) with { Version = ReleaseFixture.Version }).Run(ReleaseMode.Release);

        Assert.Equal(first.Commit, result.Commit);
        Assert.Equal(first.Commit, fixture.Git.Git.Commit($"{result.DevelopmentCommit}^"));
        Assert.Equal(head, Head);
        Assert.Single(fixture.GitHub.PullRequests);
    }

    [Fact]
    public void PreparesWithoutPushing()
    {
        var source = Head;
        var options = fixture.Options(WithNext);

        var prepared = new ReleaseEngine(options).Run(ReleaseMode.PreparePhase);

        Assert.Empty(fixture.GitHub.PullRequests);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Null(fixture.Git.Git.RemoteBranch("origin", "release/v1.2.3"));
        fixture.Git.PushElsewhere();

        var result = new ReleaseEngine(options).Run(ReleaseMode.PublishPhase);

        Assert.Equal(prepared.Commit, result.Commit);
        Assert.Equal(result.PullRequest, Assert.Single(fixture.GitHub.PullRequests).Url);
        Assert.Equal(source, Head);
    }

    [Fact]
    public void ChannelsWaitOnlyForAnOpenPullRequest()
    {
        var config = Pull with { Channels = new Dictionary<string, Channel> { ["next"] = new() } };
        ReleaseResult Build() => new ReleaseEngine(fixture.Options(config) with { PrereleaseChannel = "next" }).Run(ReleaseMode.Release);
        var first = Build();
        fixture.Git.Run("switch", "--quiet", "master");
        Run(config);

        Assert.Equal(first.Commit, Build().Commit);
        fixture.Git.Run("switch", "--quiet", "master");
        Bump("1.3.0");
        Assert.Equal("The pull request of the last release 1.2.3 is still open: https://github.com/example/widget/pull/1. Merge it before the next channel prerelease.", Assert.Throws<ReleaseException>(Build).Message);

        fixture.GitHub.PullRequests[0].State = "closed";
        Assert.Equal("1.3.0-next.1", Build().Version.ToString());
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("squash")]
    [InlineData("rebase")]
    public void ChoosesASemanticVersionWithoutTheReleaseCommits(string method)
    {
        fixture.Commit("A.md", "A.\n", "feat: a wheel.");
        var first = Run(Semantic);
        Merge(method);
        fixture.Commit("B.md", "B.\n", "fix: a wheel.");

        var second = Run(Semantic);

        Assert.Equal("Chose " + second.Version + " from 1 commit since v" + first.Version + ".", fixture.Progress.Last(line => line.StartsWith("Chose", StringComparison.Ordinal)));
        Assert.Equal(first.Version.Patch + 1, second.Version.Patch);
    }

    [Fact]
    public void WaitsBeforeChoosingASemanticVersion()
    {
        fixture.Commit("A.md", "A.\n", "feat: a wheel.");
        var first = Run(Semantic);
        Assert.Equal(first.Commit, Run(Semantic).Commit);
        fixture.Commit("B.md", "B.\n", "fix: a wheel.");

        Assert.StartsWith($"The pull request of the last release {first.Version} is still open", Fails(Semantic).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NeedsARepositoryOnGitHub()
    {
        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(Pull) with { PullRequests = null }).Run(ReleaseMode.Release));

        Assert.Equal("\"branch-updates\" is \"pull-request\", which needs a repository on GitHub, and origin is not. Set \"github-repository\" in npr.json.", error.Message);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void ChecksThePullRequestInAPreflight()
    {
        fixture.GitHub.AddRuleset("Protect master", "branch", ["~DEFAULT_BRANCH"], "pull_request");
        fixture.GitHub.ProtectedBranches.Add("master");

        var result = Preflight();

        Assert.Contains("No pull request of an earlier release waits for its merge.", result.Checks);
        Assert.Contains("origin would accept pushing v1.2.3.", result.Checks);
        Assert.Contains("origin would accept pushing release/v1.2.3, for the pull request of the release.", result.Checks);
        Assert.Contains("No ruleset of example/widget blocks creating release/v1.2.3.", result.Checks);
        Assert.Contains("GitHub Actions may create pull requests.", result.Checks);
        Assert.All(fixture.GitHub.Requests, request => Assert.StartsWith("GET ", request, StringComparison.Ordinal));
        Assert.Null(fixture.Git.Git.RemoteBranch("origin", "release/v1.2.3"));
    }

    [Fact]
    public void ReportsASettingThatRefusesThePullRequestInAPreflight()
    {
        fixture.GitHub.ActionsMayCreatePullRequests = null;
        Assert.Contains("The token cannot read whether GitHub Actions may create pull requests, and the release needs it after publication. Turn on \"Allow GitHub Actions to create and approve pull requests\" in Settings > Actions > General. A release with \"branch-updates\" set to \"none\" pushes only its tag, and needs neither this setting nor pull-requests: write.", Preflight().Checks);
        fixture.GitHub.ActionsMayCreatePullRequests = false;

        Assert.Contains("GitHub Actions may not create pull requests in example/widget. Turn on", Assert.Throws<ReleaseException>(Preflight).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsARuleThatRefusesTheBranchInAPreflight()
    {
        var checks = fixture.GitHub.AddRuleset("Check everything", "branch", ["~ALL"], "required_status_checks");
        checks.Parameters["required_status_checks"] = new Dictionary<string, object> { ["do_not_enforce_on_create"] = true };
        Preflight();
        checks.Parameters.Clear();

        Assert.Contains("Check everything", Assert.Throws<ReleaseException>(Preflight).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreflightsAReleaseThatHasItsPullRequest()
    {
        Run();

        var result = Preflight();

        Assert.Contains("The release already has the pull request https://github.com/example/widget/pull/1.", result.Checks);
        Assert.Contains("origin already has v1.2.3, so a release pushes nothing.", result.Checks);
    }

    [Fact]
    public void ReleasesFromTheCommandLine()
    {
        fixture.Commit("npr.json", "{\"branch-updates\": \"pull-request\", \"validation\": [], \"github-repository\": \"example/widget\", \"next-version\": \"patch\"}\n");
        string Artifacts(string run) => Path.Combine(fixture.Git.Temporary, "cli", run);

        var (preflight, _, problem) = fixture.Cli("preflight");
        Assert.True(preflight == 0, problem);
        Assert.All(fixture.GitHub.Requests, request => Assert.StartsWith("GET ", request, StringComparison.Ordinal));
        var (code, output, error) = fixture.Cli("release", "--artifact-directory", Artifacts("first"));
        Assert.True(code == 0, error);
        Assert.Equal("https://github.com/example/widget/pull/1", System.Text.Json.Nodes.JsonNode.Parse(output)!["pull-request"]!.GetValue<string>());
        fixture.GitHub.Requests.Clear();
        var (again, _, rerun) = fixture.Cli("release", "--artifact-directory", Artifacts("again"));
        Assert.True(again == 0, rerun);
        Assert.DoesNotContain("POST pulls", fixture.GitHub.Requests);
        fixture.Commit("A.md", "A.\n");
        var (next, _, waits) = fixture.Cli("release", "--artifact-directory", Artifacts("next"));
        Assert.Equal(1, next);
        Assert.Contains("The pull request of the last release 1.2.3 is still open", waits, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Release 1.2.3", true)]
    [InlineData("Release 1.2.3.\n\nBranch-Updates: pull-request", true)]
    [InlineData("Release 1.2.3 (#12)", true)]
    [InlineData("Prepare for 1.2.4 development.", true)]
    [InlineData("Merge pull request #12 from example/release/v1.2.3", true)]
    [InlineData("Release the wheel.", false)]
    [InlineData("feat: Release 1.2.3", false)]
    public void KnowsTheCommitsOfAReleasePullRequest(string message, bool expected) => Assert.Equal(expected, ReleasePullRequests.IsReleaseCommit(message));

    [Fact]
    public void LeavesReleasePullRequestsOutOfGeneratedNotes()
    {
        const string Comparison = "**Full Changelog**: https://github.com/example/widget/compare/v1.2.3...v1.2.4";
        const string Change = "## What's Changed\n* Add a wheel by @example in https://github.com/example/widget/pull/1\n";
        const string Release = "* Release 1.2.3 by @github-actions[bot] in https://github.com/example/widget/pull/2\n";

        Assert.Equal($"{Change}\n{Comparison}", ReleasePullRequests.WithoutReleases($"{Change}{Release}\n## New Contributors\n* @github-actions[bot] made their first contribution in https://github.com/example/widget/pull/2\n\n{Comparison}"));
        Assert.Equal(Comparison, ReleasePullRequests.WithoutReleases($"## What's Changed\n{Release}\n\n{Comparison}"));
        Assert.Equal($"{Change}\n\n{Comparison}", ReleasePullRequests.WithoutReleases($"{Change}\n\n{Comparison}"));
    }

    public void Dispose() => fixture.Dispose();

    private string Head => fixture.Git.Git.Commit("HEAD")!;

    private string? RemoteMaster => fixture.Git.Git.RemoteBranch("origin", "master");

    private void Reset(string commit) => fixture.Git.Run("reset", "--quiet", "--keep", commit);

    // Changes the version of the branch, with a changelog section for it.
    private void Bump(string version)
    {
        fixture.Write("Directory.Build.props", System.Text.RegularExpressions.Regex.Replace(fixture.Read("Directory.Build.props"), "<Version>.*</Version>", $"<Version>{version}</Version>"));
        fixture.Write("CHANGELOG.md", $"# Changelog\n\n## {version} (Next)\n\n- A wheel.\n");
        fixture.Git.Run("commit", "--quiet", "--all", "-m", $"Start {version}.");
        fixture.Git.Git.Push("origin", "master");
    }

    private ReleaseResult Run(Configuration? config = null) => new ReleaseEngine(fixture.Options(config ?? Pull)).Run(ReleaseMode.Release);

    private ReleaseException Fails(Configuration? config = null) => Assert.Throws<ReleaseException>(() => Run(config));

    private ReleaseException LaterRelease(string version)
    {
        Bump(version);
        return Fails();
    }

    private PreflightResult Preflight()
    {
        var options = fixture.Options(Pull);
        return new ReleaseEngine(options with { Rulesets = options.Host }).Preflight();
    }

    private string Clone()
    {
        var other = Path.Combine(fixture.Git.Temporary, $"clone-{Guid.NewGuid():N}");
        fixture.Git.Runner.Check(["git", "clone", "--quiet", fixture.Git.Remote, other], fixture.Git.Temporary);
        return other;
    }

    private void In(string directory, params string[] arguments) =>
        fixture.Git.Runner.Check(["git", "-c", "user.name=Example", "-c", "user.email=example@example.com", .. arguments], directory);

    // Merges the newest pull request as GitHub does, and pulls the branch.
    private void Merge(string method)
    {
        var pull = fixture.GitHub.PullRequests[^1];
        var other = Clone();
        switch (method)
        {
            case "merge":
                In(other, "merge", "--quiet", "--no-ff", "-m", $"Merge pull request #{pull.Number} from example/{pull.Head}\n\n{pull.Title}", $"origin/{pull.Head}");
                break;
            case "squash":
                In(other, "merge", "--quiet", "--squash", $"origin/{pull.Head}");
                In(other, "commit", "--quiet", "-m", $"{pull.Title} (#{pull.Number})");
                break;
            default:
                // GitHub always writes new commits.
                In(other, "cherry-pick", $"origin/{pull.Base}..origin/{pull.Head}");
                In(other, "rebase", "--quiet", "--force-rebase", $"HEAD~{fixture.Git.Run("rev-list", "--count", $"{Head}..origin/{pull.Head}").Trim()}");
                break;
        }

        In(other, "push", "--quiet", "origin", "master", $":{pull.Head}");
        pull.State = "merged";
        fixture.Git.Run("pull", "--quiet", "--ff-only", "origin", "master");
        pull.MergeCommit = Head;
    }
}
