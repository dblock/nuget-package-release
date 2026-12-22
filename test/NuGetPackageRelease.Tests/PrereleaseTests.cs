namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases of SemVer prerelease versions, such as <c>1.2.3-rc.1</c>: published to nuget.org, which lists them as prereleases, marked as GitHub prereleases that are never the latest, with their own changelog section, and followed by the next prerelease.
/// </summary>
public sealed class PrereleaseTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    private string Props(string version) => $"<Project>\n  <PropertyGroup>\n    <Version>{version}</Version>\n    <TargetFramework>{ReleaseFixture.Framework.Value}</TargetFramework>\n    <Authors>Example</Authors>\n    <Description>An example.</Description>\n  </PropertyGroup>\n</Project>\n";

    [Fact]
    public void ReleasesAPrerelease()
    {
        UsePrerelease();

        var result = fixture.Run();

        Assert.Equal("v1.2.3-rc.1", result.Tag);
        Assert.Equal("1.2.3-rc.2", result.NextVersion?.ToString());
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.True(fixture.Feed.Packages.ContainsKey(("example.widget", "1.2.3-rc.1")));
        Assert.Equal(["Example.Widget.1.2.3-rc.1.nupkg", "Example.Widget.1.2.3-rc.1.snupkg"], result.Packages.Select(package => package.FileName));
        var release = fixture.GitHub.Releases["v1.2.3-rc.1"];
        Assert.True(release.Prerelease);
        Assert.False(release.Latest);
        Assert.Contains("<Version>1.2.3-rc.2</Version>", fixture.Remote("master", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.StartsWith("# Changelog\n\n## 1.2.3-rc.2 (Next)\n\n- Your contribution here.\n\n## 1.2.3-rc.1 (2026/12/07)\n\n- A release candidate.\n", fixture.Remote("master", "CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void ReleasesTheFinalVersionAfterAPrerelease()
    {
        UsePrerelease();
        fixture.Run();
        fixture.Git.Run("pull", "--quiet", "--ff-only", "origin", "master");
        CommitAll(Props("1.2.3"), fixture.Read("CHANGELOG.md").Replace("## 1.2.3-rc.2 (Next)\n\n- Your contribution here.", "## 1.2.3 (Next)\n\n- The final release.\n- Your contribution here.", StringComparison.Ordinal));

        var result = fixture.Run();

        Assert.Equal("v1.2.3", result.Tag);
        Assert.Equal("1.2.4", result.NextVersion?.ToString());
        var release = fixture.GitHub.Releases["v1.2.3"];
        Assert.False(release.Prerelease);
        Assert.True(release.Latest);
        Assert.Contains("## 1.2.3 (2026/12/07)\n\n- The final release.\n\n## 1.2.3-rc.1 (2026/12/07)", fixture.Remote("master", "CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void DatesTheSectionOfThePendingFinalVersion()
    {
        CommitAll(Props("1.2.3-rc.1"), ReleaseFixture.Changelog);

        fixture.Run();

        Assert.StartsWith("# Changelog\n\n## 1.2.3-rc.2 (Next)\n\n- Your contribution here.\n\n## 1.2.3-rc.1 (2026/12/07)\n\n- A widget.\n", fixture.Remote("master", "CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void ReleasesTheFinalVersionWithoutRenamingTheSection()
    {
        UsePrerelease();
        fixture.Run();
        fixture.Git.Run("pull", "--quiet", "--ff-only", "origin", "master");
        CommitAll(Props("1.2.3"), fixture.Read("CHANGELOG.md").Replace("- Your contribution here.", "- The final release.\n- Your contribution here.", StringComparison.Ordinal));

        fixture.Run();

        Assert.StartsWith("# Changelog\n\n## 1.2.4 (Next)\n\n- Your contribution here.\n\n## 1.2.3 (2026/12/07)\n\n- The final release.\n\n## 1.2.3-rc.1 (2026/12/07)", fixture.Remote("master", "CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void PublishesAPrereleaseInTwoPhases()
    {
        UsePrerelease();
        fixture.Run(ReleaseMode.PreparePhase);
        var artifacts = fixture.Artifacts;

        var result = new ReleaseEngine(fixture.Options() with { ArtifactDirectory = artifacts }).Run(ReleaseMode.PublishPhase);

        Assert.Equal("v1.2.3-rc.1", result.Tag);
        Assert.True(fixture.GitHub.Releases["v1.2.3-rc.1"].Prerelease);
        Assert.False(fixture.GitHub.Releases["v1.2.3-rc.1"].Latest);
    }

    [Fact]
    public void ReleasesAGivenPrerelease()
    {
        fixture.Commit("CHANGELOG.md", "# Changelog\n\n## 1.2.3-beta.1 (Next)\n\n- A beta.\n");

        var result = new ReleaseEngine(fixture.Options() with { Version = ReleaseVersion.Parse("1.2.3-beta.1") }).Run(ReleaseMode.Prepare);

        Assert.Equal("v1.2.3-beta.1", result.Tag);
        Assert.Contains("<Version>1.2.3-beta.1</Version>", fixture.Read("Directory.Build.props"), StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAPrereleaseInTheSemanticWorkflow()
    {
        UsePrerelease();

        var error = fixture.Fails(ReleaseMode.Prepare, new Configuration { Workflow = ReleaseWorkflow.Semantic, Validation = [] });

        Assert.Equal("The semantic workflow releases only stable versions, not 1.2.3-rc.1. Set a stable version in Directory.Build.props, or release prereleases with the numeric workflow.", error.Message);
    }

    [Fact]
    public void RejectsAGivenPrereleaseInTheSemanticWorkflow()
    {
        var options = fixture.Options(new Configuration { Workflow = ReleaseWorkflow.Semantic, Validation = [] }) with { Version = ReleaseVersion.Parse("1.3.0-rc.1") };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Prepare));

        Assert.StartsWith("The semantic workflow releases only stable versions, not 1.3.0-rc.1.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAPrereleaseNextVersionInTheSemanticWorkflow() =>
        Assert.Equal("npr.json sets \"next-version\" to the prerelease 1.3.0-rc.1, and a semantic workflow releases only stable versions.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "workflow": "semantic", "next-version": "1.3.0-rc.1" }""")).Message);

    [Fact]
    public void AcceptsAPrereleaseNextVersion() =>
        Assert.Equal("1.3.0-rc.1", Configuration.Parse("""{ "next-version": "1.3.0-rc.1" }""").NextVersion.ToString());

    [Fact]
    public void ReleasesAPrereleaseInAKeepAChangelog()
    {
        CommitAll(Props("1.2.3-rc.1"), "# Changelog\n\n## [Unreleased]\n\n- A release candidate.\n\n## [1.2.2] - 2026-01-02\n\n- Initial release.\n\n[Unreleased]: https://github.com/example/widget/compare/v1.2.2...HEAD\n[1.2.2]: https://github.com/example/widget/compare/v1.2.1...v1.2.2\n");

        fixture.Run();

        var changelog = fixture.Remote("master", "CHANGELOG.md");
        Assert.StartsWith("# Changelog\n\n## [Unreleased]\n\n## [1.2.3-rc.1] - 2026-12-07\n\n- A release candidate.\n", changelog, StringComparison.Ordinal);
        Assert.Contains("[Unreleased]: https://github.com/example/widget/compare/v1.2.3-rc.1...HEAD\n[1.2.3-rc.1]: https://github.com/example/widget/compare/v1.2.2...v1.2.3-rc.1\n", changelog, StringComparison.Ordinal);
    }

    public void Dispose() => fixture.Dispose();

    private void UsePrerelease() =>
        CommitAll(Props("1.2.3-rc.1"), "# Changelog\n\n## 1.2.3-rc.1 (Next)\n\n- A release candidate.\n- Your contribution here.\n\n## 1.2.2 (2026/01/02)\n\n- Initial release.\n");

    private void CommitAll(string props, string changelog)
    {
        fixture.Write("Directory.Build.props", props);
        fixture.Write("CHANGELOG.md", changelog);
        fixture.Git.Run("add", "--all");
        fixture.Git.Run("commit", "--quiet", "-m", "Set the version.");
        fixture.Git.Git.Push("origin", "master");
    }
}
