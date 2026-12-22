namespace NuGetPackageRelease.Tests;

/// <summary>
/// Choosing a version from Conventional Commits.
/// </summary>
public sealed class ConventionalCommitsTests
{
    private static readonly ReleaseVersion Previous = ReleaseVersion.Parse("1.2.3");

    [Theory]
    [InlineData("fix: correct the widget", ReleaseType.Patch)]
    [InlineData("perf(widget): draw faster", ReleaseType.Patch)]
    [InlineData("revert: undo the widget", ReleaseType.Patch)]
    [InlineData("feat: add a widget", ReleaseType.Minor)]
    [InlineData("feat(api): add a widget", ReleaseType.Minor)]
    [InlineData("Feat: add a widget", ReleaseType.None)]
    [InlineData("feat():  empty scope", ReleaseType.None)]
    [InlineData("feat:  two spaces", ReleaseType.Minor)]
    [InlineData("fix: a fix\n\nBREAKING CHANGE:\n  the details", ReleaseType.Major)]
    [InlineData("Revert \"feat: a\"\n\nThis reverts commit abcdef1.", ReleaseType.Patch)]
    [InlineData("feat!: replace a\n\nThis reverts commit abcdef1.", ReleaseType.Major)]
    [InlineData("feat: replace a\r\n\r\nThis reverts commit abcdef1.\r\n", ReleaseType.Minor)]
    [InlineData("feat!: change the widget format", ReleaseType.Major)]
    [InlineData("fix(api)!: drop a method", ReleaseType.Major)]
    [InlineData("feat: add a widget\n\nBREAKING CHANGE: the widget moved", ReleaseType.Major)]
    [InlineData("fix: a fix\r\n\r\nBREAKING-CHANGE: it broke", ReleaseType.Major)]
    [InlineData("chore: update a tool\n\nBREAKING CHANGE: the tool needs .NET 11", ReleaseType.Major)]
    [InlineData("docs: explain the widget", ReleaseType.None)]
    [InlineData("Add a widget.", ReleaseType.None)]
    [InlineData("feat:no space", ReleaseType.None)]
    [InlineData("feat(: broken scope", ReleaseType.None)]
    [InlineData("fix: x\n\nnot BREAKING CHANGE: inline", ReleaseType.Patch)]
    public void ClassifiesACommit(string message, ReleaseType expected) => Assert.Equal(expected, ConventionalCommits.Classify(message));

    [Theory]
    [InlineData("fix: a", "1.2.4")]
    [InlineData("feat: a", "1.3.0")]
    [InlineData("feat!: a", "2.0.0")]
    public void IncrementsThePreviousRelease(string message, string expected) =>
        Assert.Equal(ReleaseVersion.Parse(expected), ConventionalCommits.Next(Previous, [new("a1", "docs: a"), new("b2", message), new("c3", "fix: b")]));

    [Fact]
    public void MakesABreakingChangeMajorFromZero() =>
        Assert.Equal(new ReleaseVersion(1, 0, 0), ConventionalCommits.Next(new ReleaseVersion(0, 4, 2), [new("a1", "feat!: a")]));

    [Fact]
    public void ReleasesNothingWithoutAFeatureOrAFix()
    {
        Assert.Null(ConventionalCommits.Next(Previous, [new("a1", "docs: a"), new("b2", "Release 1.2.3.")]));
        Assert.Null(ConventionalCommits.Next(Previous, []));
    }

    [Fact]
    public void CancelsACommitAndItsRevert() =>
        Assert.Equal(Previous.NextPatch, ConventionalCommits.Next(Previous, [new("aaaa1111", "feat: a"), new("bbbb2222", "fix: b"), new("cccc3333", "Revert \"feat: a\"\n\nThis reverts commit aaaa1111.")]));

    [Fact]
    public void RestoresACommitWhenItsRevertIsReverted() =>
        Assert.Equal(new ReleaseVersion(1, 3, 0), ConventionalCommits.Next(Previous, [new("aaaa1111", "feat: a"), new("bbbb2222", "Revert \"feat: a\"\n\nThis reverts commit aaaa1111."), new("cccc3333", "Revert \"Revert \"feat: a\"\"\n\nThis reverts commit bbbb2222.")]));

    [Fact]
    public void ReleasesAFixForARevertOfAnOlderCommit() =>
        Assert.Equal(Previous.NextPatch, ConventionalCommits.Next(Previous, [new("aaaa1111", "Revert \"feat: a\"\n\nThis reverts commit 99999999.")]));

    [Fact]
    public void CancelsACommitOnceWhenTwoRevertsNameIt() =>
        Assert.Equal(Previous.NextPatch, ConventionalCommits.Next(Previous, [new("aaaa1111", "feat: a"), new("bbbb2222", "Revert\n\nThis reverts commit aaaa1111."), new("cccc3333", "Revert\n\nThis reverts commit aaaa1111.")]));

    [Fact]
    public void IgnoresCancelledCommitsWhenMatchingAnAbbreviatedId() =>
        Assert.Null(ConventionalCommits.Next(Previous, [new("abcdef01", "feat: a"), new("abcdef03", "fix: b"), new("cccc3333", "Revert\n\nThis reverts commit abcdef0."), new("bbbb2222", "Revert\n\nThis reverts commit abcdef01.")]));

    [Fact]
    public void RejectsAnAmbiguousRevert()
    {
        var error = Assert.Throws<ReleaseException>(() => ConventionalCommits.Next(Previous, [new("abcdef01", "feat: a"), new("abcdef02", "feat: b"), new("cccc3333", "Revert\n\nThis reverts commit abcdef0.")]));

        Assert.Equal("Commit cccc3333 reverts abcdef0, which matches more than one commit.", error.Message);
    }
}

/// <summary>
/// Semantic releases of a whole repository.
/// </summary>
public sealed class SemanticReleaseTests : IDisposable
{
    private static readonly Configuration Semantic = new() { Workflow = ReleaseWorkflow.Semantic, Validation = [] };

    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void ChoosesTheVersionFromTheCommitsSinceTheLastTag()
    {
        fixture.Git.Run("tag", "v1.2.2");
        Commit("Widget/Feature.cs", "feat(widget): add a feature");

        var result = fixture.Run(ReleaseMode.Prepare, Semantic);

        Assert.Equal("v1.3.0", result.Tag);
        Assert.Contains("<Version>1.3.0</Version>", fixture.Read("Directory.Build.props"), StringComparison.Ordinal);
        Assert.StartsWith("# Changelog\n\n## 1.3.0 (2026/12/07)\n\n- A widget.\n", fixture.Read("CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("Chose 1.3.0 from 1 commit since v1.2.2.", fixture.Progress);
    }

    [Fact]
    public void ReleasesOnePointZeroFirst()
    {
        fixture.Write("CHANGELOG.md", "# Changelog\n\n## [Unreleased]\n\n- A widget.\n");
        fixture.Git.Run("add", "CHANGELOG.md");
        Commit("Widget/First.cs", "feat: start the widget");

        var result = fixture.Run(config: Semantic);

        Assert.Equal("v1.0.0", result.Tag);
        Assert.Null(result.NextVersion);
        Assert.Contains("<Version>1.0.0</Version>", fixture.Remote("master", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Contains("Found no release tag, so the first release is 1.0.0.", fixture.Progress);
    }

    [Fact]
    public void ReleasesAGivenVersionFirst()
    {
        var options = fixture.Options(Semantic with { ChangelogFormat = ChangelogFormat.Disabled }) with { Version = ReleaseVersion.Parse("0.1.0") };

        Assert.Equal("v0.1.0", new ReleaseEngine(options).Run(ReleaseMode.Prepare).Tag);
    }

    [Fact]
    public void ReleasesTheDevelopmentVersionForAFix()
    {
        // With a next version, the first release starts the 1.0.1 section.
        var config = Semantic with { NextVersion = NextVersion.Patch };
        fixture.Git.Run("tag", "v1.2.2", "HEAD~1");
        Commit("Widget/Feature.cs", "fix: start");
        fixture.Run(config: config);
        fixture.Write("CHANGELOG.md", fixture.Read("CHANGELOG.md").Replace("- Your contribution here.", "- A fix.\n- Your contribution here.", StringComparison.Ordinal));
        fixture.Git.Run("add", "CHANGELOG.md");
        Commit("Widget/Fix.cs", "fix: correct the widget");

        var result = fixture.Run(config: config);

        Assert.Equal("v1.2.4", result.Tag);
        Assert.Equal(ReleaseVersion.Parse("1.2.5"), result.NextVersion);
    }

    [Fact]
    public void StopsWhenNoCommitReleases()
    {
        fixture.Git.Run("tag", "v1.2.2");

        var error = fixture.Fails(ReleaseMode.Prepare, Semantic);

        Assert.Equal("No commit since v1.2.2 is a feature, a fix, or a breaking change, so there is nothing to release. Use Conventional Commits, such as \"fix: ...\", or pass a version.", error.Message);
    }

    [Fact]
    public void ReleasesAGivenVersionAboveTheLastRelease()
    {
        fixture.Git.Run("tag", "v1.2.2");
        var options = fixture.Options(Semantic) with { Version = ReleaseVersion.Parse("2.0.0") };

        Assert.Equal("v2.0.0", new ReleaseEngine(options).Run(ReleaseMode.Prepare).Tag);
    }

    [Fact]
    public void RejectsAGivenVersionAtOrBelowTheLastRelease()
    {
        fixture.Git.Run("tag", "v1.2.2", "HEAD~1");
        var options = fixture.Options(Semantic) with { Version = ReleaseVersion.Parse("1.2.2") };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Prepare));

        Assert.Equal("The version 1.2.2 must be greater than the last release 1.2.2.", error.Message);
    }

    [Fact]
    public void KeepsTheVersionOfTheReleaseCommitOnARerun()
    {
        fixture.Git.Run("tag", "v1.2.2");
        Commit("Widget/Feature.cs", "feat: add a feature");
        fixture.Run(ReleaseMode.Prepare, Semantic);

        var result = fixture.Run(config: Semantic);

        Assert.Equal("v1.3.0", result.Tag);
        Assert.Contains(("example.widget", "1.3.0"), fixture.Feed.Packages.Keys);
    }

    [Fact]
    public void RejectsAShallowClone()
    {
        fixture.Git.Run("tag", "v1.2.2", "HEAD~1");
        fixture.Git.Run("push", "--quiet", "origin", "v1.2.2");
        var shallow = Path.Combine(fixture.Git.Temporary, "shallow");
        fixture.Git.Runner.Check(["git", "clone", "--quiet", "--depth", "1", "--no-tags", $"file://{fixture.Git.Remote.Replace('\\', '/')}", shallow], fixture.Git.Temporary);
        var options = fixture.Options(Semantic) with { Root = shallow };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Prepare));

        Assert.Equal("The clone is shallow, so its commits and tags are incomplete. Fetch the full history, with fetch-depth: 0 in actions/checkout.", error.Message);
    }

    [Fact]
    public void ReadsRevertsAndMergesFromGit()
    {
        fixture.Git.Run("tag", "v1.2.2");
        Commit("Widget/Feature.cs", "feat: add a feature");
        fixture.Git.Run("revert", "--no-edit", "HEAD");
        fixture.Git.Run("switch", "--quiet", "-c", "topic");
        Commit("Widget/Fix.cs", "fix: correct the widget\r\n\r\nWith a CRLF body.", push: false);
        fixture.Git.Run("switch", "--quiet", "master");
        fixture.Git.Run("merge", "--quiet", "--no-ff", "-m", "Merge the topic.", "topic");
        fixture.Git.Git.Push("origin", "master");

        var commits = fixture.Git.Git.CommitsSince("v1.2.2", "HEAD");

        Assert.Equal(["feat: add a feature", "Revert \"feat: add a feature\"", "fix: correct the widget", "Merge the topic."], commits.Select(commit => commit.Message.Split('\n')[0].TrimEnd('\r')));
        Assert.Equal("v1.2.3", fixture.Run(ReleaseMode.Prepare, Semantic).Tag);
    }

    [Fact]
    public void ShowsTheChosenVersionInAPreflight()
    {
        fixture.Git.Run("tag", "v1.2.2");
        Commit("Widget/Feature.cs", "feat: add a feature");

        var options = fixture.Options(Semantic);

        Assert.Equal(ReleaseVersion.Parse("1.3.0"), new ReleaseEngine(options with { Rulesets = options.Host }).Preflight().Version);
    }

    public void Dispose() => fixture.Dispose();

    private void Commit(string relative, string message, bool push = true)
    {
        fixture.Write(relative, "namespace Example;\n");
        fixture.Git.Run("add", relative);
        fixture.Git.Run("commit", "--quiet", "-m", message);
        if (push)
        {
            fixture.Git.Git.Push("origin", "master");
        }
    }
}
