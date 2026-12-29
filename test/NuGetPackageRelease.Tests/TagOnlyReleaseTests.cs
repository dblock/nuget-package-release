namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases with <c>branch-updates</c> set to <c>none</c>, which push only their tag.
/// </summary>
public sealed class TagOnlyReleaseTests : IDisposable
{
    private const string Dated = "# Changelog\n\n## 1.4.0 (2026/12/02)\n\n- A door.\n\n## 1.3.0 (2026/12/01)\n\n- A wheel.\n\n## 1.2.3 (2026/11/01)\n\n- A widget.\n";

    private static readonly Configuration None = new() { Validation = [], BranchUpdates = BranchUpdates.None };

    private static readonly Configuration Semantic = None with { Workflow = ReleaseWorkflow.Semantic };

    private static readonly Configuration Next = None with { Channels = new Dictionary<string, Channel> { ["next"] = new() } };

    private readonly ReleaseFixture fixture = new(Dated);

    [Fact]
    public void PushesOnlyTheTag()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;

        var result = Run("1.3.0");

        Assert.Equal(source, RemoteMaster);
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.Equal(source, fixture.Git.Git.Commit($"{result.Commit}^"));
        Assert.Equal("Release 1.3.0.\n\nBranch-Updates: none", fixture.Git.Run("log", "-1", "--format=%B", result.Commit).Trim());
        Assert.Contains("<Version>1.3.0</Version>", fixture.Remote("v1.3.0", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Contains("<Version>1.2.3</Version>", fixture.Remote("master", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Equal(Dated.Trim(), fixture.Remote("v1.3.0", "CHANGELOG.md").Trim());
        Assert.Contains(("example.widget", "1.3.0"), fixture.Feed.Packages.Keys);
        Assert.Contains("A wheel.", fixture.GitHub.Releases["v1.3.0"].Body, StringComparison.Ordinal);
        Assert.True(fixture.GitHub.Releases["v1.3.0"].Latest);
        Assert.Null(result.NextVersion);
        Assert.Null(result.DevelopmentCommit);
        Assert.Contains("Pushed v1.3.0 to origin, without pushing a branch.", fixture.Progress);
    }

    [Fact]
    public void TagsTheSourceCommitWhenNothingChanges()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;

        var first = Run("1.2.3");
        var second = Run("1.2.3");

        Assert.Equal(source, first.Commit);
        Assert.Equal(source, second.Commit);
        Assert.Equal(source, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.All(second.Packages, package => Assert.Equal("reused", package.Outcome));
    }

    [Fact]
    public void KeepsTheBuildTimeOfASourceCommitThatLooksLikeARelease()
    {
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Release 1.2.3.", "--date", "2026-01-02T00:00:00Z");
        fixture.Git.Git.Push("origin", "master");

        var first = Run("1.2.3");

        Assert.Equal(first.Packages.Select(package => package.ContentDigest), Run("1.2.3").Packages.Select(package => package.ContentDigest));
    }

    [Fact]
    public void NeedsAVersion()
    {
        var error = fixture.Fails(config: None);

        Assert.Equal("A release with \"branch-updates\" set to \"none\" needs an exact version, because the branch does not keep the released version. Pass it with --release-version, such as --release-version 1.2.0.", error.Message);
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void NeedsADatedChangelogSection()
    {
        fixture.Commit("CHANGELOG.md", "# Changelog\n\n## 1.3.0 (Next)\n\n- A wheel.\n");

        var error = Fails("1.3.0");

        Assert.Equal("CHANGELOG.md has no dated section for 1.3.0, and a release with \"branch-updates\" set to \"none\" does not date it on the branch. Date the section in a pull request first.", error.Message);
        Assert.StartsWith("CHANGELOG.md has no dated section for 1.5.0, and", Fails("1.5.0").Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Git.Git.Status());
        Assert.Null(fixture.Git.Git.LocalTag("v1.3.0"));
    }

    [Fact]
    public void AcceptsADatedSectionBelowTheNextOne()
    {
        fixture.Commit("CHANGELOG.md", "# Changelog\n\n## 1.3.1 (Next)\n\n- Your contribution here.\n\n## 1.3.0 (2026/12/01)\n\n- A wheel.\n");

        Run("1.3.0");

        Assert.Contains("A wheel.", fixture.GitHub.Releases["v1.3.0"].Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.3.0", "## 1.3.0 (2026/12/01)", "The tag v1.3.0 is at {0}, but Directory.Build.props has version 1.2.3 there.")]
    [InlineData("1.2.3", "## 1.2.3 (Next)", "CHANGELOG.md has no dated section for 1.2.3, and")]
    public void ChecksATagMadeByHand(string version, string heading, string message)
    {
        fixture.Commit("CHANGELOG.md", $"# Changelog\n\n{heading}\n\n- A wheel.\n");
        fixture.Git.Run("tag", $"v{version}");
        fixture.Git.Run("push", "--quiet", "origin", $"v{version}");

        Assert.StartsWith(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, fixture.Git.Git.Commit("HEAD")), Fails(version).Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void NamesATagMadeByHandInASemanticRelease()
    {
        fixture.Git.Run("tag", "v1.3.0");

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(Semantic)).Run(ReleaseMode.Release));

        Assert.StartsWith("The tag v1.3.0 is at ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NeedsNoDatedSectionWithoutAChangelog()
    {
        fixture.Commit("CHANGELOG.md", "# Changelog\n\n## 1.3.0 (Next)\n\n- A wheel.\n");

        Run("1.3.0", None with { ChangelogFormat = ChangelogFormat.Disabled });

        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
    }

    [Fact]
    public void StartsBehindTheTipOfTheBranch()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var tip = fixture.Git.PushElsewhere();

        var result = Run("1.3.0");

        Assert.Equal(source, fixture.Git.Git.Commit($"{result.Commit}^"));
        Assert.Equal(tip, RemoteMaster);
    }

    [Fact]
    public void RefusesACommitThatTheBranchDoesNotHave()
    {
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Local.");

        Assert.Equal($"The source commit {fixture.Git.Git.Commit("HEAD")} is not on origin/master. A release that pushes only its tag starts from a commit that master already has, so push it first.", Fails("1.3.0").Message);
    }

    [Fact]
    public void ReleasesSeveralVersionsFromOneCommit()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.3.0");

        Assert.StartsWith($"HEAD {fixture.Git.Git.Commit("HEAD")} is the commit of an earlier release from {source}, without the tag v1.4.0. Run git reset --keep {source} first.", Fails("1.4.0").Message, StringComparison.Ordinal);
        Reset(source);
        var result = Run("1.4.0");

        Assert.Equal(source, fixture.Git.Git.Commit($"{result.Commit}^"));
        Reset(source);
        Assert.Equal("The version 1.3.1 must be higher than 1.4.0, which v1.4.0 released in the history of master. Release a higher version, or release an older line from a maintenance branch.", Fails("1.3.1").Message);
    }

    [Fact]
    public void FinishesAnOlderReleaseWithoutTakingTheLatestFlag()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var hooks = new LifecycleHooks().After(ReleaseStep.Push, _ => throw new ReleaseException("Stop."));
        Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(None, hooks) with { Version = ReleaseVersion.Parse("1.3.0") }).Run(ReleaseMode.Release));
        var first = fixture.Git.Git.RemoteTag("origin", "v1.3.0");
        Reset(source);
        Run("1.4.0");
        Reset(source);

        var again = Run("1.3.0");

        Assert.Equal(first, again.Commit);
        Assert.False(fixture.GitHub.Releases["v1.3.0"].Latest);
        Assert.True(fixture.GitHub.Releases["v1.4.0"].Latest);
    }

    [Fact]
    public void FinishesAReleaseAfterTheBranchMoved()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var first = Run("1.3.0");
        Reset(source);
        fixture.Git.Run("tag", "--delete", "v1.3.0");
        fixture.Git.PushElsewhere();

        var second = Run("1.3.0");

        Assert.Equal(first.Commit, second.Commit);
        Assert.Equal(first.Packages.Select(package => package.ContentDigest), second.Packages.Select(package => package.ContentDigest));
        Assert.Contains($"Reusing the release commit {first.Commit} of v1.3.0.", fixture.Progress);
        Assert.Equal(first.Commit, Run("1.3.0").Commit);
    }

    [Fact]
    public void FinishesTheReleaseOfAnEarlierCommitOfTheBranch()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var first = Run("1.3.0");
        Reset(source);
        fixture.Commit("CHANGELOG.md", "# Changelog\n");

        var again = Run("1.3.0");

        Assert.Equal(first.Commit, again.Commit);
        Assert.Contains($"v1.3.0 was already released from {source}, so this run finishes it.", fixture.Progress);
    }

    [Fact]
    public void NeverTakesATagOfAnotherBranch()
    {
        var master = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Elsewhere.");
        fixture.Git.Run("tag", "v1.3.0");
        fixture.Git.Run("push", "--quiet", "origin", "v1.3.0");
        var other = fixture.Git.Git.Commit("HEAD")!;
        Reset(master);

        Assert.Equal($"v1.3.0 is already released from another commit, {other}, not from {master}. Release a higher version.", Fails("1.3.0").Message);
    }

    [Fact]
    public void ReportsATagThatOnlyTheCheckoutHas()
    {
        var other = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("tag", "v1.3.0");
        fixture.Commit("A.md", "A.\n");

        Assert.Equal($"The local tag v1.3.0 points to {other}, which is not a release of {fixture.Git.Git.Commit("HEAD")}, and origin does not have it. Delete it with git tag -d v1.3.0.", Fails("1.3.0").Message);
        fixture.Git.Run("push", "--quiet", "origin", "v1.3.0");
        fixture.Git.Run("tag", "--force", "v1.3.0");
        Assert.StartsWith($"The local tag v1.3.0 points to {fixture.Git.Git.Commit("HEAD")}, but origin has it at {other}.", Fails("1.3.0").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StopsWhenAnotherRunTakesTheTag()
    {
        var hooks = new LifecycleHooks().Before(ReleaseStep.Push, _ => fixture.Git.Run("push", "--quiet", "origin", "HEAD^:refs/tags/v1.3.0"));

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(None, hooks) with { Version = ReleaseVersion.Parse("1.3.0") }).Run(ReleaseMode.Release));

        Assert.EndsWith("so another release took it. Release a higher version, and keep releases in one concurrency group.", error.Message, StringComparison.Ordinal);
        Assert.False(fixture.GitHub.Releases.ContainsKey("v1.3.0"));
    }

    [Theory]
    [InlineData(ReleaseStep.Build)]
    [InlineData(ReleaseStep.Publish)]
    [InlineData(ReleaseStep.Push)]
    [InlineData(ReleaseStep.Host)]
    public void ResumesAfterAFailure(ReleaseStep step)
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var hooks = new LifecycleHooks().After(step, _ => throw new ReleaseException("Stop."));
        Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(None, hooks) with { Version = ReleaseVersion.Parse("1.3.0") }).Run(ReleaseMode.Release));
        fixture.Git.PushElsewhere();
        if (step == ReleaseStep.Build)
        {
            Assert.EndsWith($"Run git reset --keep {source} first.", Fails("1.3.0").Message, StringComparison.Ordinal);
            Reset(source);
        }

        var result = Run("1.3.0");

        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.3.0"));
    }

    [Fact]
    public void PublishesAPreparedReleaseAfterTheBranchMoved()
    {
        var options = fixture.Options(None) with { Version = ReleaseVersion.Parse("1.3.0") };
        var prepared = new ReleaseEngine(options).Run(ReleaseMode.PreparePhase);
        var tip = fixture.Git.PushElsewhere();

        // The command line takes no version in the publish phase.
        var result = new ReleaseEngine(options with { Version = null }).Run(ReleaseMode.PublishPhase);

        Assert.Equal(prepared.Commit, result.Commit);
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.Equal(tip, RemoteMaster);
    }

    [Fact]
    public void BelongsToTheBranchAfterTheSettingChanged()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.4.0");
        Reset(source);
        fixture.Git.Run("tag", "--delete", "v1.4.0");

        Assert.Equal("The version 1.2.3 must be higher than 1.4.0, which v1.4.0 released in the history of master. Release a higher version, or release an older line from a maintenance branch.", fixture.Fails().Message);
        Assert.Null(fixture.Git.Git.LocalTag("v1.4.0"));
    }

    [Fact]
    public void IgnoresATagThatIsNotOnACommit()
    {
        var blob = fixture.Git.Run("hash-object", "CHANGELOG.md").Trim();
        fixture.Git.Run("tag", "v9.0.0", blob);
        fixture.Git.Run("push", "--quiet", "origin", "v9.0.0");

        Run("1.3.0");
        Reset("HEAD^");
        fixture.Git.Run("tag", "--delete", "v9.0.0");

        Assert.Equal("1.4.0", Run("1.4.0").Version.ToString());
    }

    [Fact]
    public void ChoosesASemanticVersionFromTheCommitsAfterTheSourceOfTheLastRelease()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.3.0", Semantic);
        Reset(source);
        fixture.Git.Run("tag", "--delete", "v1.3.0");
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "feat: a door.");
        fixture.Git.Git.Push("origin", "master");

        var result = new ReleaseEngine(fixture.Options(Semantic)).Run(ReleaseMode.Release);

        Assert.Equal("1.4.0", result.Version.ToString());
        Assert.Contains("Chose 1.4.0 from 1 commit since v1.3.0.", fixture.Progress);
    }

    [Fact]
    public void FinishesASemanticReleaseOfTheSameCommit()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var first = Run("1.3.0", Semantic);
        Reset(source);
        fixture.Git.Run("tag", "--delete", "v1.3.0");

        var second = new ReleaseEngine(fixture.Options(Semantic)).Run(ReleaseMode.Release);

        Assert.Equal(first.Commit, second.Commit);
        Assert.Contains($"v1.3.0 was already released from {source}, so this run finishes it.", fixture.Progress);
    }

    [Fact]
    public void RefusesASemanticPrerelease() =>
        Assert.Equal("The semantic workflow releases only stable versions, not 1.3.0-rc.1. Pass a stable version, or release prereleases with the numeric workflow.", Assert.Throws<ReleaseException>(() => Run("1.3.0-rc.1", Semantic)).Message);

    [Fact]
    public void StartsGeneratedNotesAtTheReleaseBeforeTheSourceCommit()
    {
        var notes = new RecordedNotes();
        var config = None with { ChangelogFormat = ChangelogFormat.GitHubReleaseNotes };
        ReleaseResult Release(string version) => new ReleaseEngine(fixture.Options(config) with { Version = ReleaseVersion.Parse(version), ReleaseNotes = notes }).Run(ReleaseMode.Release);
        Release("1.3.0");
        Reset("HEAD^");
        fixture.Commit("A.md", "A.\n");
        var source = fixture.Git.Git.Commit("HEAD")!;
        Release("1.4.0");
        Reset(source);
        Release("1.5.0");

        Assert.Equal([null, "v1.3.0", "v1.3.0"], notes.Previous);
    }

    [Fact]
    public void ChecksOnlyTheTagInAPreflight()
    {
        fixture.Git.PushElsewhere();

        var result = new ReleaseEngine(fixture.Options(None) with { Version = ReleaseVersion.Parse("1.3.0") }).Preflight();

        Assert.Contains("The checkout is clean and on origin/master, and v1.3.0 is not taken.", result.Checks);
        Assert.Contains("origin would accept pushing v1.3.0.", result.Checks);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
    }

    [Fact]
    public void ReportsAnEarlierRunInAPreflight()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var release = Run("1.3.0");
        Reset(source);

        var result = new ReleaseEngine(fixture.Options(None) with { Version = ReleaseVersion.Parse("1.3.0") }).Preflight();

        Assert.Contains("The checkout is clean and on origin/master, and origin has v1.3.0 from an earlier run of this release.", result.Checks);
        Assert.Contains($"v1.3.0 was already released from {source}, so a release reuses its commit {release.Commit}.", result.Checks);
        Assert.Contains("origin already has v1.3.0, so a release pushes nothing.", result.Checks);
    }

    [Fact]
    public void AcceptsAWorkflowReferenceThatHasTheVersion()
    {
        var config = None with { VersionReferences = [new Reference(".github/workflows/use.yml", "widget@v(.+)$")] };
        fixture.Commit(".github/workflows/use.yml", "uses: example/widget@v1.2.3\n");

        Assert.Contains("workflow", Assert.Throws<ReleaseException>(() => Run("1.3.0", config)).Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Git.Git.Status());
        fixture.Commit(".github/workflows/use.yml", "uses: example/widget@v1.3.0\n");
        Run("1.3.0", config);

        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
    }

    [Fact]
    public void ChecksOnlyTheRulesOfTheTagInAPreflight()
    {
        fixture.GitHub.AddRuleset("Protect master", "branch", ["~DEFAULT_BRANCH"], "pull_request");
        fixture.GitHub.ProtectedBranches.Add("master");
        Assert.Contains("No ruleset of example/widget blocks creating v1.3.0.", Preflight().Checks);

        fixture.GitHub.AddRuleset("Immutable releases", "tag", ["refs/tags/v*"], "creation");
        Assert.Equal("The preflight found a problem:\nThe ruleset \"Immutable releases\" of the tag v1.3.0 restricts creation.", Assert.Throws<ReleaseException>(Preflight).Message);

        PreflightResult Preflight()
        {
            var options = fixture.Options(None);
            return new ReleaseEngine(options with { Rulesets = options.Host, Version = ReleaseVersion.Parse("1.3.0") }).Preflight();
        }
    }

    [Fact]
    public void ReleasesAnOlderLineFromAMaintenanceBranch()
    {
        var config = None with { Branches = ["master", "1-3-stable"] };
        var source = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("push", "--quiet", "origin", "HEAD:refs/heads/1-3-stable");
        fixture.Commit("master.txt", "New work.\n");
        Run("1.4.0", config);
        fixture.Git.Run("fetch", "--quiet", "origin");
        fixture.Git.Run("switch", "--quiet", "-c", "1-3-stable", source);

        Run("1.3.0", config);

        Assert.False(fixture.GitHub.Releases["v1.3.0"].Latest);
        Assert.Equal(source, fixture.Git.Git.RemoteBranch("origin", "1-3-stable"));
    }

    [Fact]
    public void BuildsTheVersionOfTheFileBeforeTheFirstRelease()
    {
        var result = Build();

        Assert.Equal("1.2.3-next.1", result.Version.ToString());
        Assert.Equal("Release 1.2.3-next.1.", fixture.Git.Run("log", "-1", "--format=%B", result.Commit).Trim());
    }

    [Fact]
    public void BuildsTheNextPatchOfTheLastReleaseWithAPlaceholder()
    {
        SetVersion("0.0.0");
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.4.0");
        Reset(source);

        Assert.Equal("1.4.1-next.1", Build().Version.ToString());

        // A build of a later commit has the next number.
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("later.txt", "Later.\n");
        Assert.Equal("1.4.1-next.2", Build().Version.ToString());
    }

    [Theory]
    [InlineData("0.0.0")]
    [InlineData("1.5.0")]
    public void RefusesToBuildACommitOlderThanTheLastRelease(string version)
    {
        SetVersion(version);
        var late = fixture.Git.Git.Commit("HEAD")!;
        fixture.Commit("feature.txt", "New.\n");
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.4.0");
        fixture.Git.Run("checkout", "--quiet", late);

        Assert.Equal($"v1.4.0 was released from {source}, which {late} does not contain, so a prerelease of {late} would be numbered after newer code. Release a newer commit.", Assert.Throws<ReleaseException>(() => Build()).Message);
        Assert.Equal(["v1.4.0"], fixture.GitHub.Releases.Keys);
    }

    [Fact]
    public void FinishesABuildOfACommitOlderThanTheLastRelease()
    {
        SetVersion("0.0.0");
        Run("1.3.0");
        var late = fixture.Git.Git.Commit("v1.3.0^")!;
        Reset(late);
        Build();
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("feature.txt", "New.\n");
        Run("1.4.0");
        fixture.Git.Run("checkout", "--quiet", late);

        Assert.Equal("1.3.1-next.1", Build().Version.ToString());
    }

    [Theory]
    [InlineData("1.3.0", "1.3.1-next.1")]
    [InlineData("1.4.0", "1.4.0-next.1")]
    public void BuildsTheVersionOfTheFileOnlyWhenItIsHigherThanTheLastRelease(string version, string built)
    {
        SetVersion(version);
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.3.0");
        Reset(source);

        Assert.Equal(built, Build().Version.ToString());
    }

    [Fact]
    public void FinishesABuildWithItsVersionAfterANewerRelease()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal) ? System.Net.HttpStatusCode.UnprocessableEntity : null;
        Assert.Throws<ReleaseException>(() => Build());
        fixture.GitHub.Fail = request => null;
        fixture.Git.Run("checkout", "--quiet", "master");
        Run("1.4.0");
        Reset(source);

        var result = Build();

        Assert.Equal("1.2.3-next.1", result.Version.ToString());
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
        Assert.DoesNotContain("v1.4.1-next.1", fixture.Git.Git.RemoteTags("origin", "v*").Keys);
    }

    [Fact]
    public void BuildsAMaintenanceBranchAfterItsOwnReleases()
    {
        var config = Next with { Branches = ["master", "1-3-stable"] };
        SetVersion("0.0.0");
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.3.0", config);
        Reset(source);
        fixture.Git.Run("push", "--quiet", "origin", "HEAD:refs/heads/1-3-stable");
        fixture.Commit("master.txt", "New work.\n");
        var master = fixture.Git.Git.Commit("HEAD")!;
        Run("1.4.0", config);
        Reset(master);
        fixture.Git.Run("fetch", "--quiet", "origin");
        fixture.Git.Run("switch", "--quiet", "-c", "1-3-stable", source);

        Assert.Equal("1.3.1-next.1", Build(config).Version.ToString());
        fixture.Git.Run("checkout", "--quiet", "master");
        Assert.Equal("1.4.1-next.1", Build(config).Version.ToString());
    }

    [Fact]
    public void NumbersABuildInACloneThatHasOnlySomeTags()
    {
        Build();
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("one.txt", "one");
        fixture.Git.Run("push", "--quiet", "origin", "master");
        Build();
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "--delete", "v1.2.3-next.1");
        fixture.Git.Run("reflog", "expire", "--expire=now", "--all");
        fixture.Git.Run("gc", "--quiet", "--prune=now");
        fixture.Commit("two.txt", "two");
        fixture.Git.Run("push", "--quiet", "origin", "master");

        Assert.Equal("1.2.3-next.3", Build().Version.ToString());
    }

    [Fact]
    public void LeavesTheVersionOfASemanticBuildToTheCommits()
    {
        var config = Next with { Workflow = ReleaseWorkflow.Semantic, ChangelogFormat = ChangelogFormat.Disabled };
        fixture.Commit("feature.txt", "feature", "feat: Add a feature.");
        fixture.Git.Run("push", "--quiet", "origin", "master");
        fixture.Git.Run("checkout", "--quiet", "--orphan", "other");
        fixture.Git.Run("commit", "--quiet", "-m", "Another line.");
        fixture.Git.Run("push", "--quiet", "origin", "HEAD:refs/tags/v1.0.0");
        fixture.Git.Run("checkout", "--quiet", "master");

        Assert.Equal("1.0.0-next.1", Build(config).Version.ToString());
    }

    [Fact]
    public void RefusesABuildOfAVersionThatAnotherBranchReleased()
    {
        fixture.Git.Run("checkout", "--quiet", "--orphan", "other");
        fixture.Git.Run("commit", "--quiet", "-m", "Another line.");
        fixture.Git.Run("push", "--quiet", "origin", "HEAD:refs/tags/v1.2.3");
        fixture.Git.Run("checkout", "--quiet", "master");

        Assert.Equal("1.2.3 is already released from another branch, so a next prerelease of master cannot come before it. Set Directory.Build.props to a higher version.", Assert.Throws<ReleaseException>(() => Build()).Message);
    }

    [Fact]
    public void RefusesANextVersion()
    {
        var error = Assert.Throws<ReleaseException>(() => Run("1.3.0", None with { NextVersion = NextVersion.Patch }));

        Assert.Equal("The configuration sets \"next-version\" to \"patch\", but a release with \"branch-updates\" set to \"none\" does not change the branch. Remove \"next-version\", or set it to \"disabled\".", error.Message);
    }

    // The first version is that of the version file, and the second is released before the job chose the build.
    [Theory]
    [InlineData("1.3.0", null, "1.3.0-next.1", "1.3.0", "1.3.1-next.1")]
    [InlineData("0.0.0", "1.3.0", "1.3.1-next.1", "1.4.0", "1.4.1-next.1")]
    public void BuildsAnExactVersionThatAnEarlierJobChoseBeforeAStableRelease(string file, string? before, string chosen, string released, string later)
    {
        SetVersion(file);
        var source = fixture.Git.Git.Commit("HEAD")!;
        if (before is not null)
        {
            Run(before);
            Reset(source);
        }

        fixture.Commit("feature.txt", "New.\n");
        var newer = fixture.Git.Git.Commit("HEAD")!;
        Run(released);
        Reset(newer);
        Assert.Equal(later, Build().Version.ToString());
        fixture.Git.Run("checkout", "--quiet", source);

        // Neither would have been the next build before the release.
        Assert.Throws<ReleaseException>(() => Run(chosen.Replace("next.1", "next.2", StringComparison.Ordinal), Next));
        Assert.Throws<ReleaseException>(() => Run("1.2.9-next.1", Next));
        var result = Run(chosen, Next);

        Assert.Equal("next", result.PrereleaseChannel);
        Assert.Equal(chosen, result.Version.ToString());
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", $"v{chosen}"));
        Assert.True(fixture.GitHub.Releases[$"v{chosen}"].Prerelease);
        Assert.DoesNotContain(("example.widget", chosen), fixture.Feed.Packages.Keys);
        Assert.Equal(newer, RemoteMaster);
    }

    [Fact]
    public void RefusesAnExactBuildBeforeAReleaseOfAnotherBranch()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.4.0");
        Reset(source);
        fixture.Git.Run("checkout", "--quiet", "--orphan", "other");
        fixture.Git.Run("commit", "--quiet", "-m", "Another line.");
        fixture.Git.Run("push", "--quiet", "origin", "HEAD:refs/tags/v1.2.3");
        fixture.Git.Run("checkout", "--quiet", "master");

        Assert.Equal("The version 1.2.3-next.1 is not the build of the next channel to release, which is 1.4.1-next.1. Release 1.4.1-next.1, or give only the name of the channel.", Assert.Throws<ReleaseException>(() => Run("1.2.3-next.1", Next)).Message);
    }

    [Fact]
    public void RefusesAnExactBuildOfACommitWithoutTheReleaseBeforeIt()
    {
        SetVersion("0.0.0");
        var late = fixture.Git.Git.Commit("HEAD")!;
        fixture.Commit("feature.txt", "New.\n");
        var source = fixture.Git.Git.Commit("HEAD")!;
        Run("1.3.0");
        Reset(source);
        Run("1.4.0");
        fixture.Git.Run("checkout", "--quiet", late);

        Assert.Equal($"v1.3.0 was released from {source}, which {late} does not contain, so a prerelease of {late} would be numbered after newer code. Release a newer commit.", Assert.Throws<ReleaseException>(() => Run("1.3.1-next.1", Next)).Message);
    }

    [Fact]
    public void ReleasesAndVerifiesFromTheCommandLine()
    {
        fixture.Commit("npr.json", "{\"branch-updates\": \"none\", \"validation\": []}\n");
        fixture.Commit("CHANGELOG.md", Dated.Replace("1.3.0", "1.3.0-rc.1", StringComparison.Ordinal));

        var (missing, _, needs) = fixture.Cli("release", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));
        var (code, output, error) = fixture.Cli("release", "--release-version", "1.3.0-rc.1", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));

        Assert.Equal(1, missing);
        Assert.Contains("needs an exact version", needs, StringComparison.Ordinal);
        Assert.True(code == 0, error);
        Assert.Contains("1.3.0-rc.1", output, StringComparison.Ordinal);

        // With a channel declared since, the version looks like a build of it, which publishes nothing to nuget.org, but the release did.
        fixture.Write("npr.json", "{\"branch-updates\": \"none\", \"validation\": [], \"channels\": {\"rc\": {\"destinations\": [\"github\"]}}}\n");
        var (verified, _, problem) = fixture.Cli("verify", "--release-version", "1.3.0-rc.1", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));
        Assert.True(verified == 0, problem);
    }

    public void Dispose() => fixture.Dispose();

    private string? RemoteMaster => fixture.Git.Git.RemoteBranch("origin", "master");

    private void Reset(string commit) => fixture.Git.Run("reset", "--quiet", "--keep", commit);

    private ReleaseResult Run(string version, Configuration? config = null) => new ReleaseEngine(fixture.Options(config ?? None) with { Version = ReleaseVersion.Parse(version) }).Run(ReleaseMode.Release);

    private ReleaseResult Build(Configuration? config = null) => new ReleaseEngine(fixture.Options(config ?? Next) with { PrereleaseChannel = "next" }).Run(ReleaseMode.Release);

    private void SetVersion(string version) => fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", version, StringComparison.Ordinal));

    private ReleaseException Fails(string version) => Assert.Throws<ReleaseException>(() => Run(version));

    private sealed class RecordedNotes : IReleaseNotesProvider
    {
        public List<string?> Previous { get; } = [];

        public string Generate(ReleaseNotesRequest request)
        {
            Previous.Add(request.PreviousTag);
            return $"Notes of {request.Version}.";
        }
    }
}
