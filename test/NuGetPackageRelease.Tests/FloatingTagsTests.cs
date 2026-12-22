using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// The <c>floating-tags</c> setting, which moves <c>vX</c> and <c>vX.Y</c> to each stable release.
/// </summary>
public sealed class FloatingTagsTests : IDisposable
{
    private const string Stable = "1-2-stable";

    private static readonly Configuration Both = new() { Validation = [], FloatingTags = [FloatingTag.Major, FloatingTag.Minor] };

    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void CreatesTheFloatingTagsAtTheReleaseCommit()
    {
        var result = fixture.Run(config: Both);

        Assert.Equal(["v1", "v1.2"], result.FloatingTags);
        Assert.Equal(result.Commit, Tag("v1"));
        Assert.Equal(result.Commit, Tag("v1.2"));
        Assert.Equal("commit", RemoteGit("cat-file", "-t", "refs/tags/v1"));
        Assert.Contains("Moved v1 and v1.2 to v1.2.3.", fixture.Progress);
    }

    [Fact]
    public void MovesNoTagWithoutTheSetting()
    {
        var result = fixture.Run();

        Assert.Empty(result.FloatingTags);
        Assert.Null(Tag("v1"));
        Assert.Null(Tag("v1.2"));
    }

    [Fact]
    public void ReusesTagsThatAreAlreadyAtTheReleaseCommit()
    {
        fixture.Run(ReleaseMode.Prepare, Both);
        fixture.Git.Git.Push("origin", "master");
        RemoteGit("update-ref", "refs/tags/v1", Head());
        fixture.Git.Run("push", "--quiet", "origin", "v1.2.3");
        fixture.Progress.Clear();

        var result = fixture.Run(config: Both);

        Assert.Equal(["v1", "v1.2"], result.FloatingTags);
        Assert.Contains("Moved v1.2 to v1.2.3.", fixture.Progress);
    }

    [Fact]
    public void MovesAnAnnotatedTagFromAnEarlierRelease()
    {
        var first = Head();
        fixture.Git.Run("tag", "v1.2.2");
        fixture.Git.Run("tag", "--annotate", "--message", "Version 1.", "v1");
        fixture.Git.Run("push", "--quiet", "origin", "v1.2.2", "v1");

        var result = fixture.Run(config: Both);

        Assert.NotEqual(first, result.Commit);
        Assert.Equal(result.Commit, Tag("v1"));
    }

    [Fact]
    public void NeverMovesATagBackFromALaterRelease()
    {
        var master = Head();
        fixture.Git.Run("switch", "--quiet", "-c", "later");
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Release 1.3.0.");
        var later = Head();
        fixture.Git.Run("tag", "v1.3.0");
        fixture.Git.Run("tag", "v1");
        fixture.Git.Run("push", "--quiet", "origin", "v1.3.0", "v1");
        fixture.Git.Run("switch", "--quiet", "-c", Stable, master);
        fixture.Git.Git.Push("origin", Stable);

        var result = fixture.Run(config: Both with { Branches = [Stable] });

        Assert.Equal(["v1.2"], result.FloatingTags);
        Assert.Equal(later, Tag("v1"));
        Assert.Equal(result.Commit, Tag("v1.2"));
        Assert.Contains("v1 stays at the later release 1.3.0.", fixture.Progress);
    }

    [Fact]
    public void RefusesToMoveATagFromACommitWithoutAReleaseOfItsLine()
    {
        var first = Head();
        fixture.Git.Run("tag", "v1");
        fixture.Git.Run("push", "--quiet", "origin", "v1");

        var error = fixture.Fails(config: Both);

        Assert.Equal($"The floating tag v1 of origin points at {first}, which has no v1 release tag. Check it, then delete or move it, and run the release again.", error.Message);
        Assert.Equal(first, Tag("v1"));
        Assert.Null(Tag("v1.2"));
    }

    [Fact]
    public void FailsWhenATagMovesDuringThePush()
    {
        fixture.Git.Run("tag", "v1.2.2");
        fixture.Git.Run("tag", "v1");
        fixture.Git.Run("push", "--quiet", "origin", "v1.2.2", "v1");
        var other = RemoteGit("commit-tree", "-m", "Elsewhere.", "HEAD^{tree}");

        // v1 moves after npr has read the release tag, as another release would move it, so the lease fails the push.
        var race = new LifecycleHooks().Before(ReleaseStep.FloatingTags, _ => AddPushHook($"#!/bin/sh\ngit --git-dir '{fixture.Git.Remote.Replace('\\', '/')}' update-ref refs/tags/v1 {other}\n"));

        var error = fixture.Fails(config: Both, hooks: race);

        Assert.StartsWith("Pushing to origin was rejected", error.Message, StringComparison.Ordinal);
        Assert.Equal(other, Tag("v1"));
        Assert.Null(Tag("v1.2"));
    }

    [Fact]
    public void MovesNoTagForAPrerelease()
    {
        const string version = "1.3.0-rc.1";
        fixture.Write("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", version, StringComparison.Ordinal));
        fixture.Write("CHANGELOG.md", fixture.Read("CHANGELOG.md").Replace("1.2.3", version, StringComparison.Ordinal));
        fixture.Git.Run("commit", "--quiet", "--all", "-m", "Prepare a candidate.");
        fixture.Git.Git.Push("origin", "master");

        var result = fixture.Run(config: Both);

        Assert.Empty(result.FloatingTags);
        Assert.Null(Tag("v1"));
        Assert.Contains($"{version} is a prerelease, so no floating tag moves.", fixture.Progress);
    }

    [Fact]
    public void ChecksTagRulesForEachFloatingTag()
    {
        fixture.GitHub.AddRuleset("Frozen", "tag", ["refs/tags/v1"], "update", "non_fast_forward");

        var error = Assert.Throws<ReleaseException>(() => Preflight(Both));

        Assert.Equal("The preflight found a problem:\nThe ruleset \"Frozen\" of the floating tag v1 restricts update, non_fast_forward.", error.Message);
    }

    [Fact]
    public void IgnoresFloatingTagRulesWithoutTheSetting()
    {
        fixture.GitHub.AddRuleset("Frozen", "tag", ["refs/tags/v1"], "update");

        Assert.Contains("No ruleset of example/widget blocks pushing master or creating v1.2.3.", Preflight(new Configuration { Validation = [] }).Checks);
    }

    [Fact]
    public void NamesTheFloatingTagsThatAPreflightChecked() =>
        Assert.Contains("No ruleset of example/widget blocks pushing master or creating v1.2.3 or moving v1 and v1.2.", Preflight(Both).Checks);

    [Fact]
    public void ReportsAndVerifiesTheFloatingTags()
    {
        fixture.Commit("npr.json", """{ "floating-tags": ["major", "minor"] }""");

        var released = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);
        var verified = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.True(released.Code == 0, released.Error);
        Assert.True(verified.Code == 0, verified.Error);
        Assert.Equal(["v1", "v1.2"], Tags(released.Output));
        Assert.Equal(["v1", "v1.2"], Tags(verified.Output));
    }

    [Fact]
    public void FailsVerificationWhenAFloatingTagIsGone()
    {
        fixture.Commit("npr.json", """{ "floating-tags": ["major"] }""");
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        RemoteGit("update-ref", "-d", "refs/tags/v1");

        var (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Contains("The floating tag v1 of origin does not point at 1.2.3 or a later v1 release.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifiesNoFloatingTagOfAReleaseFromBeforeTheSetting()
    {
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        fixture.Commit("npr.json", """{ "floating-tags": ["major"] }""");

        var (code, output, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.False(json.RootElement.TryGetProperty("floating-tags", out _));
    }

    [Theory]
    [InlineData("""{ "floating-tags": ["major"], "github-release": true }""", 1)]
    [InlineData("""{ "removed-setting": true }""", 0)]
    [InlineData("[]", 0)]
    public void ReadsOnlyTheFloatingTagsOfAnOlderConfiguration(string json, int count) => Assert.Equal(count, FloatingTags.RecordedKinds(json, "npr.json").Count);

    [Fact]
    public void ResolvesTheConfigurationOfARootInASubdirectory()
    {
        fixture.Commit("tools/npr.json", "{}");

        Assert.Equal("tools/npr.json", fixture.Git.Git.RepositoryPathOf(Path.Combine(fixture.Git.Path, "tools"), "npr.json"));
        Assert.Equal("npr.json", fixture.Git.Git.RepositoryPathOf(fixture.Git.Path, "npr.json"));
    }

    [Theory]
    [InlineData("\"major\"")]
    [InlineData("[]")]
    [InlineData("[1]")]
    [InlineData("[\"patch\"]")]
    [InlineData("[\"major\", \"major\"]")]
    public void RejectsOtherValues(string value) =>
        Assert.Equal(
            "npr.json setting \"floating-tags\" must be a nonempty list of distinct \"major\" and \"minor\".",
            Assert.Throws<ReleaseException>(() => Configuration.Parse($$"""{"floating-tags": {{value}}}""")).Message);

    public void Dispose() => fixture.Dispose();

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "cli-artifacts");

    private static IEnumerable<string?> Tags(string output)
    {
        using var json = JsonDocument.Parse(output);
        return [.. json.RootElement.GetProperty("floating-tags").EnumerateArray().Select(tag => tag.GetString())];
    }

    private PreflightResult Preflight(Configuration config)
    {
        var options = fixture.Options(config);
        return new ReleaseEngine(options with { Rulesets = options.Host }).Preflight();
    }

    private void AddPushHook(string script)
    {
        var path = fixture.Git.Write(".git/hooks/pre-push", script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private string Head() => fixture.Git.Git.Commit("HEAD")!;

    private string? Tag(string name) => fixture.Git.Git.RemoteTag("origin", name);

    private string RemoteGit(params string[] arguments) =>
        fixture.Git.Runner.Check(["git", "--git-dir", fixture.Git.Remote, .. arguments], fixture.Git.Temporary).Trim();
}
