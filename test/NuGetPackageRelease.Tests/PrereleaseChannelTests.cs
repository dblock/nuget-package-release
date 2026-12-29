using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Channel prereleases, such as <c>1.2.3-next.4</c>: built from a commit of the default branch, tagged on a release commit that is on no branch, published only as a GitHub prerelease, and never committed back.
/// </summary>
public sealed class PrereleaseChannelTests : IDisposable
{
    private static readonly Configuration Channel = new() { Validation = [], Channels = new Dictionary<string, Channel> { ["next"] = new() } };

    private static readonly Configuration NuGetChannel = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.GitHub, Destination.NuGet] } } };

    private readonly ReleaseFixture fixture = new();

    [Theory]
    [InlineData("next", true)]
    [InlineData("nightly-2", true)]
    [InlineData("a", true)]
    [InlineData("Next", false)]
    [InlineData("2next", false)]
    [InlineData("-next", false)]
    [InlineData("next.1", false)]
    [InlineData("next_1", false)]
    [InlineData("major", false)]
    [InlineData("minor", false)]
    [InlineData("patch", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ChecksChannelNames(string? name, bool valid) => Assert.Equal(valid, PrereleaseChannel.IsValidName(name));

    [Fact]
    public void BuildsChannelVersions()
    {
        Assert.Equal("0.2.0-next.14", PrereleaseChannel.Version(ReleaseVersion.Parse("0.2.0"), "next", 14).ToString());
        Assert.Equal("A channel prerelease needs a stable base version, not 0.2.0-rc.1.", Assert.Throws<ReleaseException>(() => PrereleaseChannel.Version(ReleaseVersion.Parse("0.2.0-rc.1"), "next", 1)).Message);
        Assert.Equal("The prerelease channel \"Next\" must be lowercase letters, digits, and hyphens, starting with a letter, and not major, minor, patch.", Assert.Throws<ReleaseException>(() => PrereleaseChannel.Version(ReleaseVersion.Parse("0.2.0"), "Next", 1)).Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => PrereleaseChannel.Version(ReleaseVersion.Parse("0.2.0"), "next", 0));
    }

    [Theory]
    [InlineData("v0.2.0-next.14", "0.2.0", 14)]
    [InlineData("v10.20.30-next.1", "10.20.30", 1)]
    [InlineData("v0.2.0", null, 0)]
    [InlineData("v0.2.0-rc.1", null, 0)]
    [InlineData("v0.2.0-nightly.1", null, 0)]
    [InlineData("v0.2.0-next-2.1", null, 0)]
    [InlineData("v0.2.0-next.0", null, 0)]
    [InlineData("v0.2.0-next.01", null, 0)]
    [InlineData("v0.2.0-next.1.2", null, 0)]
    [InlineData("v0.2.0-next", null, 0)]
    [InlineData("0.2.0-next.1", null, 0)]
    [InlineData("v0.2.0-next.1 ", null, 0)]
    [InlineData("v0.2.0-next.99999999999", null, 0)]
    [InlineData("v99999999999.2.0-next.1", null, 0)]
    public void ReadsChannelTags(string tag, string? stable, int number)
    {
        var parsed = PrereleaseChannel.Parse(tag, "next");

        Assert.Equal(stable, parsed?.Stable.ToString());
        Assert.Equal(number, parsed?.Number ?? 0);
    }

    [Fact]
    public void ReadsNoTagsOfAnInvalidChannel() => Assert.Null(PrereleaseChannel.Parse("v0.2.0-Next.1", "Next"));

    [Fact]
    public void ReadsTheChannels()
    {
        Assert.Equal(["next", "nightly"], Configuration.Parse("""{ "channels": { "next": {}, "nightly": {} } }""").Channels.Keys);
        Assert.Empty(Configuration.Parse("{}").Channels);
        Assert.Equal("npr.json setting \"channels\" has the channel \"Next\", but a channel name must be lowercase letters, digits, and hyphens, starting with a letter, and not major, minor, patch.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "Next": {} } }""")).Message);
        Assert.Equal("npr.json setting \"channels\" has the channel \"patch\", but a channel name must be lowercase letters, digits, and hyphens, starting with a letter, and not major, minor, patch.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "patch": {} } }""")).Message);
        Assert.Equal("npr.json setting \"channels\" has the channel \"next\" more than once.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "next": {}, "next": {} } }""")).Message);
        Assert.Equal("npr.json setting \"channels\" must be an object of channels, such as {\"next\": {}}.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": ["next"] }""")).Message);
        Assert.Equal("npr.json setting \"channels\" channel \"next\" must be an object, such as {}.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "next": true } }""")).Message);
        Assert.Equal("npr.json setting \"channels\" channel \"next\" has an unknown setting \"latest\".", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "next": { "latest": true } } }""")).Message);
        Assert.Equal("npr.json sets the channel \"next\", which releases on GitHub, so it needs \"github\" in \"destinations\", or the channel's \"destinations\" [\"nuget\"].", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "next": {} }, "destinations": ["nuget"] }""")).Message);
    }

    [Fact]
    public void ReadsTheDestinations()
    {
        Assert.Equal([Destination.GitHub], Configuration.Parse("""{ "channels": { "next": {} } }""").Channels["next"].Destinations);
        Assert.Equal([Destination.GitHub, Destination.NuGet], Configuration.Parse("""{ "channels": { "next": { "destinations": ["github", "nuget"] } } }""").Channels["next"].Destinations);
        Assert.Equal([Destination.NuGet], Configuration.Parse("""{ "channels": { "next": { "destinations": ["nuget"] } }, "destinations": ["nuget"] }""").Channels["next"].Destinations);
        Assert.Equal("npr.json sets the channel \"nightly\", which releases on GitHub, so it needs \"github\" in \"destinations\", or the channel's \"destinations\" [\"nuget\"].", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "next": { "destinations": ["nuget"] }, "nightly": { "destinations": ["nuget", "github"] } }, "destinations": ["nuget"] }""")).Message);
        foreach (var invalid in new[] { "[]", "\"github\"", "[\"npm\"]", "[1]" })
        {
            Assert.Equal("npr.json setting \"channels\" channel \"next\" setting \"destinations\" must list one or more of \"nuget\" and \"github\", such as [\"github\"].", Assert.Throws<ReleaseException>(() => Configuration.Parse($$"""{ "channels": { "next": { "destinations": {{invalid}} } } }""")).Message);
        }

        Assert.Equal("npr.json setting \"channels\" channel \"next\" setting \"destinations\" lists \"nuget\" more than once.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "next": { "destinations": ["nuget", "nuget"] } } }""")).Message);
    }

    [Fact]
    public void ReadsTheRetention()
    {
        Assert.Null(Configuration.Parse("""{ "channels": { "next": {} } }""").Channels["next"].Keep);
        Assert.Equal(10, Configuration.Parse("""{ "channels": { "next": { "keep": 10 } } }""").Channels["next"].Keep);
        foreach (var invalid in new[] { "0", "1001", "1.5", "\"10\"" })
        {
            Assert.Equal("npr.json setting \"channels\" channel \"next\" setting \"keep\" must be a whole number from 1 to 1000.", Assert.Throws<ReleaseException>(() => Configuration.Parse($$"""{ "channels": { "next": { "keep": {{invalid}} } } }""")).Message);
        }

        Assert.Equal("npr.json setting \"channels\" channel \"next\" sets \"keep\", which deletes GitHub prereleases, so its \"destinations\" must include \"github\".", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{ "channels": { "next": { "destinations": ["nuget"], "keep": 2 } } }""")).Message);
    }

    [Fact]
    public void KeepsTheNewestPrereleasesOfTheChannel()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Keep = 2 } } };
        var head = fixture.Git.Git.Commit("HEAD")!;

        // Releases that are not builds of this channel stay.
        foreach (var (tag, prerelease, draft) in new[] { ("v1.2.3-nightly.1", true, false), ("v1.2.3-rc.1", true, false), ("v1.2.2", false, false), ("v1.2.3-next.0", true, false), ("v1.2.3-next.9", false, false), ("v1.2.3-next.8", true, true), ("v1.2.2-next.9", false, false) })
        {
            if (!tag.StartsWith("v1.2.3-next.", StringComparison.Ordinal))
            {
                Tag(tag, head);
            }

            fixture.GitHub.Releases[tag] = new SimulatedReleaseHost.Release(1000 + fixture.GitHub.Releases.Count, tag, tag, string.Empty, true) { Prerelease = prerelease, Draft = draft };
        }

        for (var build = 1; build <= 4; build++)
        {
            fixture.Git.Run("checkout", "--quiet", "master");
            fixture.Commit($"{build}.md", $"{build}.\n");
            Assert.Equal($"v1.2.3-next.{build}", Run(config: config).Tag);
        }

        Assert.Equal(["v1.2.2", "v1.2.2-next.9", "v1.2.3-next.0", "v1.2.3-next.3", "v1.2.3-next.4", "v1.2.3-next.8", "v1.2.3-next.9", "v1.2.3-nightly.1", "v1.2.3-rc.1"], fixture.GitHub.Releases.Keys.Order(StringComparer.Ordinal));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.2"));
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.3"));
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3-nightly.1"));
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.2-next.9"));
        Assert.Contains("Deleted the GitHub prerelease v1.2.3-next.2, keeping the highest 2 builds of the next channel.", fixture.Progress);
        Assert.Contains("Deleted the tag v1.2.3-next.2 from origin.", fixture.Progress);
    }

    [Fact]
    public void PrunesAgainAfterAFailure()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Keep = 1 } } };
        var first = fixture.Git.Git.Commit("HEAD")!;
        Assert.Equal("v1.2.3-next.1", Run(config: config).Tag);

        // Retention runs last, so a failed deletion leaves a complete release.
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Delete ? System.Net.HttpStatusCode.InternalServerError : null;
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("A.md", "A.\n");
        var failures = new List<Exception>();
        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options(config) with { Hooks = new LifecycleHooks().OnFailure(failures.Add) }).Run(ReleaseMode.Release));
        Assert.StartsWith("The release of v1.2.3-next.2 succeeded, but pruning the older builds of the next channel failed. The next build prunes again.", error.Message, StringComparison.Ordinal);
        Assert.Empty(failures);
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.2"].Prerelease);
        Assert.NotNull(fixture.GitHub.Releases["v1.2.3-next.1"]);

        // A rerun of the older build reconciles it and keeps the current build, as well as the highest one.
        fixture.GitHub.Fail = _ => null;
        fixture.Git.Run("checkout", "--quiet", "--detach", first);
        Assert.Equal("v1.2.3-next.1", Run(config: config).Tag);
        Assert.Equal(["v1.2.3-next.1", "v1.2.3-next.2"], fixture.GitHub.Releases.Keys.Order(StringComparer.Ordinal));

        // The next build prunes both.
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("B.md", "B.\n");
        Assert.Equal("v1.2.3-next.3", Run(config: config).Tag);
        Assert.Equal(["v1.2.3-next.3"], fixture.GitHub.Releases.Keys);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.2"));
    }

    [Fact]
    public void SkipsTheRetentionWithoutAGitHubRelease()
    {
        var config = Channel with { Destinations = [Destination.NuGet], Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.NuGet], Keep = 1 } } };

        Run(config: config);

        Assert.Contains("Skipped the retention of the next channel, because the top-level \"destinations\" do not include \"github\".", fixture.Progress);
    }

    [Fact]
    public void PrunesATagWithoutARelease()
    {
        // A tag whose release is gone, such as after its deletion failed halfway, goes too.
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Keep = 1 } } };
        Tag("v1.2.3-next.1", fixture.Git.Git.Commit("HEAD")!);
        fixture.Commit("A.md", "A.\n");

        Assert.Equal("v1.2.3-next.2", Run(config: config).Tag);

        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
    }

    [Fact]
    public void KeepsTheTagsOfBuildsOnNuGetOrg()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.GitHub, Destination.NuGet], Keep = 1 } } };
        Assert.Equal("v1.2.3-next.1", Run(config: config).Tag);
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("A.md", "A.\n");

        Assert.Equal("v1.2.3-next.2", Run(config: config).Tag);

        Assert.Equal(["v1.2.3-next.2"], fixture.GitHub.Releases.Keys);
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
        Assert.DoesNotContain(fixture.Progress, line => line.StartsWith("Deleted the tag", StringComparison.Ordinal));
    }

    [Fact]
    public void LooksOnlyAtTheHighestOlderBuildsOfAChannelOnNuGetOrg()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.GitHub, Destination.NuGet], Keep = 1 } } };
        var head = fixture.Git.Git.Commit("HEAD")!;
        for (var build = 1; build <= 22; build++)
        {
            Tag($"v1.2.3-next.{build}", head);
            fixture.GitHub.Releases[$"v1.2.3-next.{build}"] = new SimulatedReleaseHost.Release(1000 + build, $"v1.2.3-next.{build}", string.Empty, string.Empty, true) { Prerelease = true };
        }

        fixture.Commit("A.md", "A.\n");
        Assert.Equal("v1.2.3-next.23", Run(config: config).Tag);

        Assert.False(fixture.GitHub.Releases.ContainsKey("v1.2.3-next.3"));
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.2.3-next.2"));
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.3"));
        Assert.Contains("Looked at the 20 highest older builds of the next channel, which keeps its tags for nuget.org, so retention looks no further.", fixture.Progress);
    }

    [Fact]
    public void PrunesAtMostTwentyBuildsAtATime()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Keep = 1 } } };
        var head = fixture.Git.Git.Commit("HEAD")!;
        for (var build = 1; build <= 22; build++)
        {
            Tag($"v1.2.3-next.{build}", head);
        }

        fixture.Commit("A.md", "A.\n");
        Assert.Equal("v1.2.3-next.23", Run(config: config).Tag);

        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.22"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.3"));
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.2"));
        Assert.Contains("Left 2 older builds of the next channel for later builds, which prune 20 at most.", fixture.Progress);
    }

    [Fact]
    public void ChecksTheTagDeletionRulesOfTheRetention()
    {
        fixture.GitHub.AddRuleset("Keep tags", "tag", ["refs/tags/v*"], "deletion");
        var options = Options(Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Keep = 1 } } });

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options with { Rulesets = options.Host }).Preflight());

        Assert.Contains("The ruleset \"Keep tags\" of the tag v1.2.3-next.1 restricts deletion.", error.Message, StringComparison.Ordinal);
        Assert.Equal("v1.2.3-next.1", new ReleaseEngine(Options() with { Rulesets = options.Host }).Preflight().Tag);
    }

    [Fact]
    public void PublishesToNuGetOrg()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.GitHub, Destination.NuGet] } } };

        var result = Run(config: config);

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.All(result.Packages, package => Assert.Equal("published", package.Outcome));
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Contains(("example.widget", "1.2.3-next.1"), fixture.Feed.Packages.Keys);
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
        Assert.Null(result.NextVersion);
    }

    [Fact]
    public void PublishesOnlyToNuGetOrg()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.NuGet] } } };

        var result = Run(config: config);

        Assert.Contains(("example.widget", "1.2.3-next.1"), fixture.Feed.Packages.Keys);
        Assert.All(result.Packages, package => Assert.Equal("published", package.Outcome));
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Empty(fixture.GitHub.Releases);
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
    }

    [Fact]
    public void PushesTheTagBeforePublishingToNuGetOrg()
    {
        var steps = new List<string>();
        var hooks = new LifecycleHooks()
            .Before(ReleaseStep.Push, _ => steps.Add("push"))
            .After(ReleaseStep.Push, _ => steps.Add($"pushed {fixture.Feed.Packages.Count}"))
            .Before(ReleaseStep.Publish, _ => steps.Add($"publish {fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1") is not null}"))
            .Before(ReleaseStep.Verify, _ => steps.Add("verify"));

        new ReleaseEngine(Options(NuGetChannel) with { Hooks = hooks }).Run(ReleaseMode.Release);

        Assert.Equal(["push", "pushed 0", "publish True", "verify"], steps);
    }

    [Fact]
    public void ReconcilesARerunAfterPublishingToNuGetOrgFailed()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        var hooks = new LifecycleHooks().Before(ReleaseStep.Publish, _ => throw new InvalidOperationException("nuget.org is down."));
        Assert.Throws<InvalidOperationException>(() => new ReleaseEngine(Options(NuGetChannel) with { Hooks = hooks }).Run(ReleaseMode.Release));
        var tagged = fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1");
        Assert.NotNull(tagged);
        Assert.Empty(fixture.Feed.Packages);

        // A newer commit takes the next number before the failed build runs again.
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "-d", "v1.2.3-next.1");
        fixture.Commit("A.md", "A.\n");
        Assert.Equal("v1.2.3-next.2", Run(config: NuGetChannel).Tag);

        fixture.Git.Run("checkout", "--quiet", "--detach", source);
        var result = Run(config: NuGetChannel);

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal(tagged, result.Commit);
        Assert.Contains(("example.widget", "1.2.3-next.1"), fixture.Feed.Packages.Keys);
        Assert.Equal(source, fixture.Git.Git.Commit("HEAD^"));
    }

    [Fact]
    public void ReusesPackagesOnARerunAfterPublishing()
    {
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal) ? System.Net.HttpStatusCode.InternalServerError : null;
        Assert.Throws<ReleaseException>(() => Run(config: NuGetChannel));
        Assert.Contains(("example.widget", "1.2.3-next.1"), fixture.Feed.Packages.Keys);

        fixture.GitHub.Fail = _ => null;
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "-d", "v1.2.3-next.1");
        var result = Run(config: NuGetChannel);

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.All(result.Packages, package => Assert.Equal("reused", package.Outcome));
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
    }

    [Fact]
    public void PublishesToNuGetOrgInTwoPhasesThroughTheCommandLine()
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": { "destinations": ["nuget"] } } }""");
        var artifacts = Path.Combine(fixture.Git.Temporary, "cli");
        Assert.Equal(0, fixture.Cli("release", "--phase", "prepare", "--release-version", "next", "--artifact-directory", artifacts).Code);

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--release-version", "next", "--artifact-directory", artifacts);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("verified", json.RootElement.GetProperty("verification").GetString());
        Assert.All(json.RootElement.GetProperty("packages").EnumerateArray(), package => Assert.Equal("published", package.GetProperty("outcome").GetString()));
        Assert.Contains(("example.widget", "1.2.3-next.1"), fixture.Feed.Packages.Keys);
    }

    [Fact]
    public void ChecksTheCredentialsOfAChannelThatPublishesToNuGetOrg()
    {
        var config = Channel with { Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.GitHub, Destination.NuGet] } } };

        var result = new ReleaseEngine(Options(config) with { CredentialsCheck = () => "Checked the credentials." }).Preflight();

        Assert.Contains("Checked the credentials.", result.Checks);
    }

    [Fact]
    public void ReleasesTheFirstChannelPrerelease()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;

        var result = Run();

        Assert.Equal("1.2.3-next.1", result.Version.ToString());
        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal("next", result.PrereleaseChannel);
        Assert.Null(result.NextVersion);
        Assert.Null(result.DevelopmentCommit);
        Assert.Equal(VerificationStatus.Pending, result.Verification);
        Assert.Equal(["Example.Widget.1.2.3-next.1.nupkg", "Example.Widget.1.2.3-next.1.snupkg"], result.Packages.Select(package => package.FileName));
        Assert.All(result.Packages, package => Assert.Equal("skipped", package.Outcome));

        // Nothing goes to nuget.org, and the GitHub Release is a prerelease that is never the latest.
        Assert.Empty(fixture.Feed.Packages);
        Assert.Equal(0, fixture.ApiKeyCalls);
        var release = fixture.GitHub.Releases["v1.2.3-next.1"];
        Assert.True(release.Prerelease);
        Assert.False(release.Latest);
        Assert.Equal(["Example.Widget.1.2.3-next.1.nupkg", "Example.Widget.1.2.3-next.1.snupkg"], release.Assets.Keys.Order(StringComparer.Ordinal));

        // The tag is on a release commit with the channel version, whose parent is the source, and no branch moved.
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
        Assert.Equal(source, fixture.Git.Git.Commit($"{result.Commit}^"));
        Assert.Equal(source, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Equal(source, fixture.Git.Git.Commit("refs/heads/master"));
        Assert.Equal(["master"], fixture.Git.Runner.Check(["git", "--git-dir", fixture.Git.Remote, "branch", "--format=%(refname:short)"], fixture.Git.Temporary).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("<Version>1.2.3-next.1</Version>", fixture.Remote("v1.2.3-next.1", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Equal("Release 1.2.3-next.1.", fixture.Subject("v1.2.3-next.1"));

        // The changelog is never rewritten.
        Assert.Equal(ReleaseFixture.Changelog.TrimEnd(), fixture.Remote("v1.2.3-next.1", "CHANGELOG.md"));
        Assert.Equal(ReleaseFixture.Changelog.TrimEnd(), fixture.Remote("master", "CHANGELOG.md"));
        Assert.Contains("Pushed v1.2.3-next.1 to origin, without pushing a branch.", fixture.Progress);
    }

    [Fact]
    public void NumbersAfterTheHighestTagOfTheChannel()
    {
        var head = fixture.Git.Git.Commit("HEAD")!;
        foreach (var tag in new[] { "v1.2.3-next.1", "v1.2.3-next.4", "v1.2.3-nightly.9", "v1.2.3-rc.1", "v1.2.3-next.4.1", "v1.2.2", "v1.2.2-next.12", "v1.2.4-next.20" })
        {
            Tag(tag, head);
        }

        var result = Run();

        Assert.Equal("v1.2.3-next.5", result.Tag);
        Assert.True(fixture.GitHub.Releases.ContainsKey("v1.2.3-next.5"));
    }

    [Fact]
    public void ListsTheCommitsSinceTheLastStableRelease()
    {
        StableTag("v1.2.2");
        fixture.Commit("A.md", "A.\n");
        fixture.Commit("B.md", "B.\n");

        Run();

        var notes = fixture.GitHub.Releases["v1.2.3-next.1"].Body;
        var source = fixture.Git.Git.RemoteBranch("origin", "master")!;
        Assert.StartsWith($"A next prerelease of {source}, with the commits since v1.2.2:\n\n- Add B.md. ({source[..7]})\n- Add A.md. (", notes, StringComparison.Ordinal);
        Assert.Equal(4, notes.Split('\n').Length);
        Assert.Equal($"Release 1.2.3-next.1.\n\n{notes}\n", fixture.Git.Git.TagMessage("v1.2.3-next.1"));
    }

    [Fact]
    public void ListsOnlyTheNewestCommits()
    {
        for (var index = 0; index < 51; index++)
        {
            fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", $"Change {index}.");
        }

        fixture.Git.Git.Push("origin", "master");
        var count = int.Parse(fixture.Git.Run("rev-list", "--count", "HEAD"), System.Globalization.CultureInfo.InvariantCulture);

        Run();

        var notes = fixture.GitHub.Releases["v1.2.3-next.1"].Body;
        Assert.Contains("with the commits since the first commit:\n\n- Change 50. (", notes, StringComparison.Ordinal);
        Assert.EndsWith($"\n- And {count - 50} more.", notes, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribesABuildOfTheLastStableRelease()
    {
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "1.2.4", StringComparison.Ordinal));
        StableTag("v1.2.3");

        Run();

        Assert.Equal($"A next prerelease of {fixture.Git.Git.RemoteBranch("origin", "master")}.", fixture.GitHub.Releases["v1.2.4-next.1"].Body);
    }

    [Fact]
    public void GeneratesGitHubNotesSinceThePreviousChannelOrStableTag()
    {
        var head = fixture.Git.Git.Commit("HEAD")!;
        StableTag("v1.2.2");
        Tag("v1.2.3-next.2", head);
        Tag("v1.2.3-rc.1", head);
        fixture.Commit("A.md", "A.\n");
        fixture.GitHub.PullRequestNotes = string.Empty;
        var options = Options();

        new ReleaseEngine(options with { ReleaseNotes = new GitHubReleaseNotes(options.Host!, requirePullRequests: false) }).Run(ReleaseMode.Release);

        var request = Assert.Single(fixture.GitHub.GeneratedNotesRequests);
        Assert.Equal("v1.2.3-next.3", request["tag_name"]!.GetValue<string>());
        Assert.Equal(fixture.Git.Git.RemoteBranch("origin", "master"), request["target_commitish"]!.GetValue<string>());
        Assert.Equal("v1.2.3-next.2", request["previous_tag_name"]!.GetValue<string>());
        Assert.Equal("**Full Changelog**: https://github.com/example/widget/compare/v1.2.3-next.2...v1.2.3-next.3", fixture.GitHub.Releases["v1.2.3-next.3"].Body);
    }

    [Fact]
    public void GeneratesGitHubNotesSinceTheLastStableRelease()
    {
        var head = fixture.Git.Git.Commit("HEAD")!;
        StableTag("v1.2.2");
        Tag("v1.2.2-next.7", head);
        var options = Options();

        new ReleaseEngine(options with { ReleaseNotes = new GitHubReleaseNotes(options.Host!, requirePullRequests: false) }).Run(ReleaseMode.Release);

        Assert.Equal("v1.2.2", Assert.Single(fixture.GitHub.GeneratedNotesRequests)["previous_tag_name"]!.GetValue<string>());
    }

    [Fact]
    public void RejectsEmptyNotes()
    {
        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { ReleaseNotes = new EmptyNotes() }).Run(ReleaseMode.Release));

        Assert.Equal("The generated release notes of v1.2.3-next.1 are empty.", error.Message);
    }

    [Fact]
    public void SetsVersionReferencesButNotReleaseReferences()
    {
        fixture.Commit("README.md", "Version 1.2.3.\nInstall 1.2.2.\n");
        var config = Channel with
        {
            VersionReferences = [Reference.Parse(JsonDocument.Parse("""{ "file": "README.md", "pattern": "Version (\\S+)\\." }""").RootElement, "test")],
            ReleaseReferences = [Reference.Parse(JsonDocument.Parse("""{ "file": "README.md", "pattern": "Install (\\S+)\\." }""").RootElement, "test")],
        };

        Run(config: config);

        Assert.Equal("Version 1.2.3-next.1.\nInstall 1.2.2.", fixture.Remote("v1.2.3-next.1", "README.md"));
        Assert.Equal("Version 1.2.3.\nInstall 1.2.2.", fixture.Remote("master", "README.md"));
    }

    [Fact]
    public void ReleasesTheCommitThatCiTestedWhenTheBranchMoved()
    {
        var tested = fixture.Git.Git.Commit("HEAD")!;
        var newer = fixture.Git.PushElsewhere();
        fixture.Git.Run("checkout", "--quiet", "--detach", tested);

        var result = Run();

        Assert.Equal(tested, fixture.Git.Git.Commit($"{result.Commit}^"));
        Assert.Equal(newer, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Fact]
    public void ReleasesFromAListedMaintenanceBranch()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Git.Push("origin", "1-2-stable");

        var result = Run(config: Channel with { Branches = ["master", "1-2-stable"] });

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal(fixture.Git.Git.Commit("refs/heads/1-2-stable"), fixture.Git.Git.Commit($"{result.Commit}^"));
    }

    [Fact]
    public void ReleasesFromAMaintenanceBranchBelowAStableReleaseOfMaster()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Git.Push("origin", "1-2-stable");
        fixture.Git.Run("switch", "--quiet", "master");
        fixture.Commit("LATER.md", "Later.\n");
        StableTag("v2.0.0");
        fixture.Git.Run("switch", "--quiet", "1-2-stable");

        Assert.Equal("v1.2.3-next.1", Run(config: Channel with { Branches = ["master", "1-2-stable"] }).Tag);
    }

    [Fact]
    public void ReleasesADetachedCommitOfAListedMaintenanceBranch()
    {
        var config = Channel with { Branches = ["master", "1-2-stable"] };
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Fix an older line.");
        fixture.Git.Git.Push("origin", "1-2-stable");
        var maintenance = fixture.Git.Git.Commit("HEAD")!;

        // The default branch has moved to the next major version, and has a build of it.
        fixture.Git.Run("switch", "--quiet", "master");
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("<Version>1.2.3<", "<Version>2.0.0<", StringComparison.Ordinal));
        Assert.Equal("v2.0.0-next.1", Run(config: config).Tag);
        fixture.Git.Run("checkout", "--quiet", "--force", "--detach", maintenance);

        var result = new ReleaseEngine(Options(config) with { SourceBranch = "1-2-stable" }).Run(ReleaseMode.Release);

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal(maintenance, fixture.Git.Git.Commit($"{result.Commit}^"));
    }

    [Fact]
    public void PublishesAPreparedMaintenanceBuildWithoutASourceBranch()
    {
        // Outside GitHub Actions, only the prepare phase can tell the branch, because it detaches HEAD.
        var config = Channel with { Branches = ["master", "1-2-stable"] };
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Fix an older line.");
        fixture.Git.Git.Push("origin", "1-2-stable");
        var options = Options(config);
        new ReleaseEngine(options).Run(ReleaseMode.PreparePhase);

        var result = new ReleaseEngine(options).Run(ReleaseMode.PublishPhase);

        Assert.Equal("v1.2.3-next.1", result.Tag);
    }

    [Theory]
    [InlineData("1-2-stable", null)]
    [InlineData(null, "The version 1.2.3-next.1 must be higher than 2.0.0, which v2.0.0 released")]
    [InlineData("feature", "The version 1.2.3-next.1 must be higher than 2.0.0, which v2.0.0 released")]
    public void ComparesADetachedCommitWithTheReleasesOfTheBranchThatCiRanOn(string? sourceBranch, string? refusal)
    {
        // The maintenance branch is cut at a commit that the default branch has too.
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Git.Push("origin", "1-2-stable");
        var shared = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("switch", "--quiet", "master");
        fixture.Commit("LATER.md", "Later.\n");
        StableTag("v2.0.0");
        fixture.Git.Run("checkout", "--quiet", "--detach", shared);
        var engine = new ReleaseEngine(Options(Channel with { Branches = ["master", "1-2-stable"] }) with { SourceBranch = sourceBranch });

        if (refusal is null)
        {
            Assert.Equal("v1.2.3-next.1", engine.Run(ReleaseMode.Release).Tag);
        }
        else
        {
            Assert.StartsWith(refusal, Assert.Throws<ReleaseException>(() => engine.Run(ReleaseMode.Release)).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RefusesADetachedCommitOfNoReleaseBranch()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Git.Push("origin", "1-2-stable");
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Not pushed.");
        fixture.Git.Run("checkout", "--quiet", "--detach");

        var head = fixture.Git.Git.Commit("HEAD");

        Assert.Equal($"{head} is not on origin/master. A channel prerelease releases only commits that master already has.", Fails(Channel with { Branches = ["master", "1-2-stable"] }).Message);
    }

    [Fact]
    public void RefusesOtherBranches()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "feature");
        fixture.Git.Git.Push("origin", "feature");

        Assert.Equal("Channel prereleases run on the default branch master, not on feature.", Fails().Message);
        Assert.Equal("Channel prereleases run on the branches master, 1-2-stable, not on feature.", Fails(Channel with { Branches = ["master", "1-2-stable"] }).Message);
    }

    [Fact]
    public void RefusesACommitThatIsNotOnTheDefaultBranch()
    {
        fixture.Git.Run("commit", "--quiet", "--allow-empty", "-m", "Not pushed.");
        var head = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("checkout", "--quiet", "--detach");

        Assert.Equal($"{head} is not on origin/master. A channel prerelease releases only commits that master already has.", Fails().Message);
        Assert.Empty(fixture.GitHub.Releases);
    }

    [Fact]
    public void RefusesAProjectWithoutTheChannel()
    {
        Assert.Equal("npr.json declares no channels, so npr releases no next prereleases. Add \"channels\": {\"next\": {}} to opt in.", Fails(new Configuration { Validation = [] }).Message);
        Assert.Equal("npr.json declares no channel next. The declared channels are beta, nightly.", Fails(Channel with { Channels = new Dictionary<string, Channel> { ["nightly"] = new(), ["beta"] = new() } }).Message);
        Assert.Equal("The version 1.2.3 is not a build of the next channel, such as 1.2.3-next.1. Give only the name of the channel.", Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { Version = ReleaseVersion.Parse("1.2.3") }).Run(ReleaseMode.Release)).Message);
    }

    [Fact]
    public void RefusesAPrereleaseVersionFile()
    {
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "1.2.3-rc.1", StringComparison.Ordinal));

        Assert.Equal("A channel prerelease needs a stable version in Directory.Build.props, not 1.2.3-rc.1.", Fails().Message);
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("v1.3.0", "1.3.0")]
    public void RefusesAVersionNotHigherThanAStableReleaseOfTheBranch(string tag, string released)
    {
        Tag(tag, fixture.Git.Git.Commit("HEAD")!);

        Assert.Equal($"The version 1.2.3-next.1 must be higher than {released}, which {tag} released in the history of master. Build a newer commit, or set Directory.Build.props to a higher version.", Fails().Message);
    }

    [Fact]
    public void ComparesAnOlderCommitWithTheReleasesOfTheWholeBranch()
    {
        var tested = fixture.Git.Git.Commit("HEAD")!;
        fixture.Commit("LATER.md", "Later.\n");
        StableTag("v2.0.0");
        fixture.Git.Run("checkout", "--quiet", "--detach", tested);

        Assert.StartsWith("The version 1.2.3-next.1 must be higher than 2.0.0, which v2.0.0 released in the history of master.", Fails().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAStableTagThatOnlyTheCheckoutHas()
    {
        fixture.Git.Run("tag", "v2.0.0");

        Assert.StartsWith("The version 1.2.3-next.1 must be higher than 2.0.0, which v2.0.0 released", Fails().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NamesTheReleaseToContainInASemanticWorkflow()
    {
        var tested = fixture.Git.Git.Commit("HEAD")!;
        fixture.Commit("LATER.md", "Later.\n");
        StableTag("v2.0.0");
        fixture.Git.Run("checkout", "--quiet", "--detach", tested);

        Assert.EndsWith("released in the history of master. Build a commit that contains v2.0.0.", Fails(Channel with { Workflow = ReleaseWorkflow.Semantic }).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IgnoresStableReleasesOfOtherBranchesAndPrereleases()
    {
        var elsewhere = fixture.Git.Run("commit-tree", "HEAD^{tree}", "-m", "Elsewhere.").Trim();
        Tag("v1.2.3", elsewhere);
        Tag("v2.0.0", elsewhere);
        StableTag("v1.3.0-rc.1");

        Assert.Equal("v1.2.3-next.1", Run().Tag);
    }

    [Fact]
    public void RefusesAStaleLocalTag()
    {
        fixture.Git.Run("tag", "v1.2.3-next.1", fixture.Git.Run("commit-tree", "HEAD^{tree}", "-m", "Elsewhere.").Trim());

        Assert.Equal("The local tag v1.2.3-next.1 is not on origin. Delete it with git tag -d v1.2.3-next.1.", Fails().Message);
    }

    [Fact]
    public void RefusesALocalChannelTagWithoutAReleaseCommit()
    {
        fixture.Git.Run("tag", "v1.2.3-next.1");

        Assert.Equal("The local tag v1.2.3-next.1 is not on origin. Delete it with git tag -d v1.2.3-next.1.", Fails().Message);
    }

    [Fact]
    public void FailsWhenAnotherRunTookTheTag()
    {
        var hooks = new LifecycleHooks().Before(ReleaseStep.Push, _ => Tag("v1.2.3-next.1", fixture.Git.Git.Commit("refs/heads/master")!));

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { Hooks = hooks }).Run(ReleaseMode.Release));

        Assert.Equal($"The tag v1.2.3-next.1 appeared on origin at {fixture.Git.Git.Commit("refs/heads/master")} while this release ran, so another channel prerelease took its number. Run the release again, and keep channel prereleases in one concurrency group.", error.Message);
        Assert.Empty(fixture.GitHub.Releases);
    }

    [Fact]
    public void FailsWhenTheRemoteRejectsATakenTag()
    {
        // The hook pushes the tag after the check and before the push, as a concurrent run would.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Git for Windows runs the hook with its own shell.");
        var master = fixture.Git.Git.Commit("refs/heads/master")!;
        var hook = Path.Combine(fixture.Git.Remote, "hooks", "pre-receive");
        File.WriteAllText(hook, $"#!/bin/sh\nunset GIT_QUARANTINE_PATH\ngit update-ref refs/tags/v1.2.3-next.1 {master}\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var error = Fails();

        Assert.StartsWith($"The tag v1.2.3-next.1 appeared on origin at {master} while this release ran", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReconcilesARerunAfterTheTagWasPushed()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal) ? System.Net.HttpStatusCode.InternalServerError : null;
        Assert.Throws<ReleaseException>(() => Run());
        var tagged = fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1");

        // A rerun starts from a fresh checkout of the same commit.
        fixture.GitHub.Fail = _ => null;
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "-d", "v1.2.3-next.1");
        var result = Run();

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal(tagged, result.Commit);
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.2"));
        Assert.Contains($"origin already has v1.2.3-next.1, which a previous run released from {source}, so this run reconciles it.", fixture.Progress);
        Assert.Contains("origin already has v1.2.3-next.1.", fixture.Progress);
        Assert.StartsWith($"A next prerelease of {source}", fixture.GitHub.Releases["v1.2.3-next.1"].Body, StringComparison.Ordinal);

        // The next build of a new commit takes the next number.
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("A.md", "A.\n");
        Assert.Equal("v1.2.3-next.2", Run().Tag);
    }

    [Fact]
    public void RefusesADifferentLocalTagOnARerun()
    {
        Run();
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "-f", "v1.2.3-next.1", fixture.Git.Run("commit-tree", "master^{tree}", "-m", "Elsewhere.").Trim());

        Assert.Equal("The local tag v1.2.3-next.1 is not the tag on origin. Delete it with git tag -d v1.2.3-next.1.", Fails().Message);
    }

    [Fact]
    public void FetchesTheTagCommitsOfAnotherClone()
    {
        // The other clone released a prerelease of the same commit, and this clone has none of its objects.
        var other = Path.Combine(fixture.Git.Temporary, "other");
        fixture.Git.Runner.Check(["git", "clone", "--quiet", fixture.Git.Remote, other], fixture.Git.Temporary);
        new ReleaseEngine(Options() with { Root = other }).Run(ReleaseMode.Release);

        var result = Run();

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"), result.Commit);
    }

    [Fact]
    public void ReconcilesATagWithoutNotes()
    {
        // Another tool tagged a release commit of the same commit without notes.
        var source = fixture.Git.Git.Commit("HEAD")!;
        fixture.Write("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "1.2.3-next.1", StringComparison.Ordinal));
        fixture.Git.Run("commit", "--quiet", "--all", "-m", "Release 1.2.3-next.1.");
        Tag("v1.2.3-next.1", fixture.Git.Git.Commit("HEAD")!);
        fixture.Git.Run("reset", "--quiet", "--hard", source);

        var result = Run();

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal("Release 1.2.3-next.1.", fixture.GitHub.Releases["v1.2.3-next.1"].Body);
    }

    [Fact]
    public void RefusesAMissingBranch()
    {
        fixture.Git.Run("checkout", "--quiet", "--detach");

        Assert.Equal("origin has no branch main.", Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { DefaultBranch = "main" }).Run(ReleaseMode.Release)).Message);
    }

    [Fact]
    public void ReleasesInTwoPhases()
    {
        Run(ReleaseMode.PreparePhase);
        var artifacts = fixture.Artifacts;
        Assert.Contains("\"channel\": \"next\"", File.ReadAllText(Path.Combine(artifacts, PreparedRelease.FileName)), StringComparison.Ordinal);
        Assert.Equal("next", PreparedRelease.Read(artifacts).Channel);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));

        var result = new ReleaseEngine(Options() with { ArtifactDirectory = artifacts }).Run(ReleaseMode.PublishPhase);

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
    }

    [Fact]
    public void RefusesToPublishAReleaseOfTheVersionFileAsAChannel()
    {
        // A manual prerelease that happens to have the version of a channel prerelease.
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "1.2.3-next.1", StringComparison.Ordinal));
        fixture.Run(ReleaseMode.PreparePhase, Channel);
        var artifacts = fixture.Artifacts;
        fixture.Git.Run("checkout", "--quiet", "--detach");

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { ArtifactDirectory = artifacts }).Run(ReleaseMode.PublishPhase));

        Assert.Equal($"The artifact directory {artifacts} was prepared without a channel, so publish it without the channel.", error.Message);
    }

    [Fact]
    public void RefusesToPublishAChannelPrereleaseAsARelease()
    {
        Run(ReleaseMode.PreparePhase);
        var artifacts = fixture.Artifacts;
        Assert.Equal("Releases run on the default branch master, not on a detached HEAD.", Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { ArtifactDirectory = artifacts, PrereleaseChannel = null }).Run(ReleaseMode.PublishPhase)).Message);
        fixture.Git.Run("checkout", "--quiet", "-B", "master");

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { ArtifactDirectory = artifacts, PrereleaseChannel = null }).Run(ReleaseMode.PublishPhase));

        Assert.Equal($"The artifact directory {artifacts} was prepared for the channel next, so publish it with --release-version next.", error.Message);
    }

    [Fact]
    public void ReleasesAPreparedChannelPrerelease()
    {
        Run(ReleaseMode.Prepare);
        var prepared = fixture.Git.Git.Commit("HEAD");

        var result = Run();

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal(prepared, result.Commit);
        Assert.Contains($"Reusing the release commit {prepared} of v1.2.3-next.1.", fixture.Progress);
    }

    [Fact]
    public void RefusesAPreparedTagThatIsTaken()
    {
        Run(ReleaseMode.Prepare);
        Tag("v1.2.3-next.1", fixture.Git.Git.Commit("refs/heads/master")!);

        Assert.StartsWith($"The tag v1.2.3-next.1 appeared on origin at {fixture.Git.Git.Commit("refs/heads/master")} while this release ran", Fails().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ChoosesTheBaseFromConventionalCommits()
    {
        var config = Channel with { Workflow = ReleaseWorkflow.Semantic };
        Assert.Equal("v1.0.0-next.1", Run(config: config).Tag);
        fixture.Git.Run("checkout", "--quiet", "master");
        StableTag("v1.2.2");
        fixture.Commit("A.md", "A.\n");
        Assert.Equal("v1.2.3-next.1", Run(config: config).Tag);

        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Write("B.md", "B.\n");
        fixture.Git.Run("add", "B.md");
        fixture.Git.Run("commit", "--quiet", "-m", "feat: add B");
        fixture.Git.Git.Push("origin", "master");
        Assert.Equal("v1.3.0-next.1", Run(config: config).Tag);
    }

    [Fact]
    public void ChecksAChannelPrereleaseWithoutChangingAnything()
    {
        fixture.GitHub.AddRuleset("Protect master", "branch", ["~DEFAULT_BRANCH"], "pull_request");
        Tag("v1.2.3-next.2", fixture.Git.Git.Commit("HEAD")!);
        var head = fixture.Git.Git.Commit("HEAD");

        var options = Options();
        var result = new ReleaseEngine(options with { Rulesets = options.Host, CredentialsCheck = () => throw new InvalidOperationException("A channel checks no credentials.") }).Preflight();

        Assert.Equal("v1.2.3-next.3", result.Tag);
        Assert.Equal(
            [
                "The checkout is clean and on origin/master, and the next prerelease of the next channel is v1.2.3-next.3.",
                "A channel prerelease leaves the changelog unchanged.",
                "origin would accept pushing v1.2.3-next.3.",
                "The next channel publishes nothing to nuget.org, so it needs no nuget.org credentials.",
                "No ruleset of example/widget blocks creating v1.2.3-next.3.",
            ],
            result.Checks);
        Assert.Equal(head, fixture.Git.Git.Commit("HEAD"));
        Assert.Equal("master", fixture.Git.Git.CurrentBranch());
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3-next.3"));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void ChecksARerun()
    {
        Run();
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "-d", "v1.2.3-next.1");

        var result = new ReleaseEngine(Options()).Preflight();

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Contains("The checkout is clean and on origin/master.", result.Checks);
        Assert.Contains("v1.2.3-next.1 was already released from HEAD, so a release reuses its commit.", result.Checks);
        Assert.Contains("origin already has v1.2.3-next.1, so a release pushes nothing.", result.Checks);
        Assert.Equal("master", fixture.Git.Git.CurrentBranch());
    }

    [Fact]
    public void ChecksAClosedRemote()
    {
        fixture.Git.Run("config", "remote.origin.pushurl", Path.Combine(fixture.Git.Temporary, "missing.git"));

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options()).Preflight());

        Assert.Contains("origin would reject pushing v1.2.3-next.1. The release pushes its tag", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAnOlderCommitThanTheNewestBuild()
    {
        var older = fixture.Git.Git.Commit("HEAD")!;
        fixture.Commit("A.md", "A.\n");
        Run();
        fixture.Git.Run("checkout", "--quiet", "--detach", older);

        var error = Fails();

        Assert.Equal($"v1.2.3-next.1 was built from {fixture.Git.Git.RemoteBranch("origin", "master")}, which {older} does not contain, so a prerelease of {older} would be numbered after newer code. Release a newer commit.", error.Message);
    }

    [Fact]
    public void RefusesAnOlderCommitThanTheNewestBuildOfAHigherBase()
    {
        var older = fixture.Git.Git.Commit("HEAD")!;
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "1.3.0", StringComparison.Ordinal));
        Assert.Equal("v1.3.0-next.1", Run().Tag);
        fixture.Git.Run("checkout", "--quiet", "--detach", older);

        Assert.StartsWith("v1.3.0-next.1 was built from ", Fails().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReconcilesARerunAfterTheStableRelease()
    {
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal) ? System.Net.HttpStatusCode.InternalServerError : null;
        Assert.Throws<ReleaseException>(() => Run());
        fixture.GitHub.Fail = _ => null;
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "-d", "v1.2.3-next.1");
        StableTag("v1.2.3");

        Assert.Equal("v1.2.3-next.1", Run().Tag);
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
    }

    [Fact]
    public void ReconcilesARerunInTwoPhases()
    {
        fixture.GitHub.Fail = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal) ? System.Net.HttpStatusCode.InternalServerError : null;
        Assert.Throws<ReleaseException>(() => Run());
        var tagged = fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1");
        fixture.GitHub.Fail = _ => null;
        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Git.Run("tag", "-d", "v1.2.3-next.1");

        Run(ReleaseMode.PreparePhase);
        var artifacts = fixture.Artifacts;
        Assert.Equal(tagged, fixture.Git.Git.Commit("HEAD"));
        var result = new ReleaseEngine(Options() with { ArtifactDirectory = artifacts }).Run(ReleaseMode.PublishPhase);

        Assert.Equal("v1.2.3-next.1", result.Tag);
        Assert.Equal(tagged, result.Commit);
        Assert.Equal(tagged, fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.2"));
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
    }

    [Fact]
    public void RefusesADetachedHeadWhenTheDefaultBranchIsNotListed()
    {
        fixture.Git.Run("checkout", "--quiet", "--detach");

        Assert.Equal("origin has no branch 1-2-stable.", Fails(Channel with { Branches = ["1-2-stable"] }).Message);
    }

    [Fact]
    public void RunsHooksAndCallbacksOnNoBranchWithTheChannel()
    {
        var log = Path.Combine(fixture.Git.Temporary, "callback.txt");
        string? branch = "unknown";
        var hooks = new LifecycleHooks().Before(ReleaseStep.Prepare, _ => branch = fixture.Git.Git.CurrentBranch());
        var config = Channel with { SuccessCommand = ["git", "-c", $"alias.record=!f() {{ echo \"$NPR_CHANNEL $NPR_RELEASE_VERSION\" > '{log.Replace('\\', '/')}'; }}; f", "record"] };

        new ReleaseEngine(Options(config) with { Hooks = hooks }).Run(ReleaseMode.Release);

        Assert.Null(branch);
        Assert.Equal("next 1.2.3-next.1", File.ReadAllText(log).Trim());
        Assert.Equal(fixture.Git.Git.RemoteBranch("origin", "master"), fixture.Git.Git.Commit("refs/heads/master"));
    }

    [Fact]
    public void ReleasesThroughTheCommandLine()
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";

        var (code, output, error) = fixture.Cli("release", "--release-version", "next", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("next", json.RootElement.GetProperty("channel").GetString());
        Assert.Equal("v1.2.3-next.1", json.RootElement.GetProperty("tag").GetString());
        Assert.Equal("pending", json.RootElement.GetProperty("verification").GetString());
        Assert.Null(json.RootElement.GetProperty("next-version").GetString());
        Assert.All(json.RootElement.GetProperty("packages").EnumerateArray(), package => Assert.Equal("skipped", package.GetProperty("outcome").GetString()));
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);

        // GitHub generates the notes, also without a merged pull request.
        Assert.Single(fixture.GitHub.GeneratedNotesRequests);
    }

    [Fact]
    public void BuildsAnExactVersionOfAChannelThroughTheCommandLine()
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        var tip = fixture.Git.Git.RemoteBranch("origin", "master");
        fixture.Git.Run("checkout", "--quiet", "--detach");

        var (checkedCode, checks, checkedError) = fixture.Cli("preflight", "--release-version", "1.2.3-next.1");
        var (code, output, error) = fixture.Cli("release", "--release-version", "1.2.3-next.1", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));

        Assert.True(checkedCode == 0, checkedError);
        using var preflight = JsonDocument.Parse(checks);
        Assert.Equal("next", preflight.RootElement.GetProperty("channel").GetString());
        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("next", json.RootElement.GetProperty("channel").GetString());
        Assert.Equal("v1.2.3-next.1", json.RootElement.GetProperty("tag").GetString());
        Assert.True(fixture.GitHub.Releases["v1.2.3-next.1"].Prerelease);
        Assert.Empty(fixture.Feed.Packages);
        Assert.Equal(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Theory]
    [InlineData("1.2.3-next.1", "1.2.3-next.1")]
    [InlineData("1.2.3-next.1", "next")]
    [InlineData("next", "1.2.3-next.1")]
    public void PublishesAnExactVersionOfAChannelInTwoPhases(string prepared, string published)
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");
        var artifacts = Path.Combine(fixture.Git.Temporary, "cli");
        var (prepareCode, _, prepareError) = fixture.Cli("release", "--phase", "prepare", "--release-version", prepared, "--artifact-directory", artifacts);
        Assert.True(prepareCode == 0, prepareError);

        var (other, _, refused) = fixture.Cli("release", "--phase", "publish", "--release-version", "1.2.3-next.2", "--artifact-directory", artifacts);
        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--release-version", published, "--artifact-directory", artifacts);

        Assert.Equal(1, other);
        Assert.Contains("The version 1.2.3-next.2 is not the build of the next channel to release, which is 1.2.3-next.1.", refused, StringComparison.Ordinal);
        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("next", json.RootElement.GetProperty("channel").GetString());
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void PublishesNoOrdinaryPrereleaseByItsVersion()
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");

        var (code, _, error) = fixture.Cli("release", "--phase", "publish", "--release-version", "1.2.3-rc.1", "--artifact-directory", "a");

        Assert.Equal(NprCli.UsageError, code);
        Assert.StartsWith("release --phase publish needs the --artifact-directory of the prepare phase, and takes no --release-version other than a channel or a build of one.", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.2.3-rc.1")]
    [InlineData("1.2.3-next")]
    [InlineData("1.2.3-next.1.2")]
    public void ReleasesAPrereleaseOfNoChannelAsAnOrdinaryOne(string version)
    {
        var tip = fixture.Git.Git.RemoteBranch("origin", "master");

        var result = Exact(version);

        Assert.Null(result.PrereleaseChannel);
        Assert.Contains(("example.widget", version), fixture.Feed.Packages.Keys);
        Assert.NotEqual(tip, fixture.Git.Git.RemoteBranch("origin", "master"));
    }

    [Fact]
    public void FinishesTheBuildOfAnExactVersion()
    {
        Run();
        fixture.Git.Run("checkout", "--quiet", "master");

        Assert.Equal("1.2.3-next.1", Exact("1.2.3-next.1").Version.ToString());

        fixture.Git.Run("checkout", "--quiet", "master");
        Assert.Equal("The version 1.2.3-next.2 is not the build of the next channel to release, which is 1.2.3-next.1. Release 1.2.3-next.1, or give only the name of the channel.", Assert.Throws<ReleaseException>(() => Exact("1.2.3-next.2")).Message);
    }

    [Theory]
    [InlineData("1.2.3-next.2")]
    [InlineData("1.2.4-next.1")]
    public void RefusesAnExactVersionThatIsNotTheNextBuild(string version)
    {
        Assert.Equal($"The version {version} is not the build of the next channel to release, which is 1.2.3-next.1. Release 1.2.3-next.1, or give only the name of the channel.", Assert.Throws<ReleaseException>(() => Exact(version)).Message);
        Assert.Empty(fixture.Git.Git.RemoteTags("origin", "v*"));
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void ChecksThroughTheCommandLine()
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");
        fixture.Environment["NUGET_API_KEY"] = null;

        var (code, output, error) = fixture.Cli("preflight", "--release-version", "next");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("next", json.RootElement.GetProperty("channel").GetString());
        Assert.Equal("v1.2.3-next.1", json.RootElement.GetProperty("tag").GetString());
        Assert.Contains("The next channel publishes nothing to nuget.org, so it needs no nuget.org credentials.", json.RootElement.GetProperty("checks").EnumerateArray().Select(check => check.GetString()));
    }

    [Fact]
    public void PublishesInTwoPhasesThroughTheCommandLine()
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {}, "nightly": {} } }""");
        var artifacts = Path.Combine(fixture.Git.Temporary, "cli");
        var (prepareCode, _, prepareError) = fixture.Cli("release", "--phase", "prepare", "--release-version", "next", "--artifact-directory", artifacts);
        Assert.True(prepareCode == 0, prepareError);

        // The release commit of next is no build of nightly, so the publish phase of nightly refuses it.
        Assert.Equal(1, fixture.Cli("release", "--phase", "publish", "--release-version", "nightly", "--artifact-directory", artifacts).Code);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));

        var (code, output, error) = fixture.Cli("release", "--phase", "publish", "--release-version", "next", "--artifact-directory", artifacts);

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        Assert.Equal("next", json.RootElement.GetProperty("channel").GetString());
        Assert.Equal("v1.2.3-next.1", json.RootElement.GetProperty("tag").GetString());
        Assert.Equal(json.RootElement.GetProperty("commit").GetString(), fixture.Git.Git.RemoteTag("origin", "v1.2.3-next.1"));
    }

    [Fact]
    public void ListsRemoteTags()
    {
        var head = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("tag", "--annotate", "-m", "Annotated.", "v1.0.0");
        fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.0.0");
        Tag("v1.0.1", head);
        Tag("other", head);

        var tags = fixture.Git.Git.RemoteTags("origin", "v*");

        Assert.Equal(new Dictionary<string, string> { ["v1.0.0"] = head, ["v1.0.1"] = head }, tags.OrderBy(tag => tag.Key, StringComparer.Ordinal).ToDictionary());
        fixture.Git.Git.FetchTagCommits("origin", []);
    }

    public void Dispose() => fixture.Dispose();

    // An exact version, as an earlier job passes it on, without the name of the channel.
    private ReleaseResult Exact(string version) => new ReleaseEngine(fixture.Options(Channel) with { Version = ReleaseVersion.Parse(version) }).Run(ReleaseMode.Release);

    [Fact]
    public void RestoresTheFilesWhenValidationOfAChannelFails()
    {
        var manifest = fixture.Read("Directory.Build.props");

        Fails(Channel with { Validation = [["git", "no-such-command"]] });

        Assert.Equal(manifest, fixture.Read("Directory.Build.props"));
        Assert.Empty(fixture.Git.Git.Status());
        Assert.Empty(fixture.Git.Git.RemoteTags("origin", "v*"));
        Assert.EndsWith("-next.1", Run().Tag, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("workflow_run", """{ "workflow_run": { "head_branch": "1-2-stable" } }""", "refs/heads/master", "1-2-stable")]
    [InlineData("workflow_run", """{ "workflow_run": {} }""", "refs/heads/1-2-stable", "master")]
    [InlineData("workflow_run", "[]", "refs/heads/1-2-stable", "master")]
    [InlineData("workflow_run", null, "refs/heads/1-2-stable", "master")]
    [InlineData("push", null, "refs/heads/1-2-stable", "1-2-stable")]
    [InlineData("push", null, "refs/tags/v1", "master")]
    public void ReadsTheBranchThatCiRanOnInGitHubActions(string name, string? payload, string reference, string branch)
    {
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Git.Push("origin", "1-2-stable");
        fixture.Git.Run("switch", "--quiet", "master");
        fixture.Commit("npr.json", """{ "validation": [], "branches": ["master", "1-2-stable"], "channels": { "next": {} } }""");
        fixture.Git.Run("switch", "--quiet", "1-2-stable");
        fixture.Git.Run("merge", "--quiet", "--ff-only", "master");
        fixture.Git.Git.Push("origin", "1-2-stable");
        fixture.Git.Run("checkout", "--quiet", "--detach");
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "event.json");
        if (payload is not null)
        {
            File.WriteAllText(path, payload);
            fixture.Environment["GITHUB_EVENT_PATH"] = path;
        }

        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_EVENT_NAME"] = name;
        fixture.Environment["GITHUB_REF"] = reference;
        fixture.Environment["GITHUB_REPOSITORY"] = "owner/name";

        var (code, output, error) = fixture.Cli("preflight", "--release-version", "next");

        Assert.True(code == 0, error);
        Assert.Contains($"\"branch\":\"{branch}\"", output, StringComparison.Ordinal);
    }

    [Fact]
    public void PreparesTheReleaseFromTheBranchThatCiRanOn()
    {
        fixture.Commit("npr.json", """{ "validation": [], "branches": ["master", "1-2-stable"], "channels": { "next": {} } }""");
        fixture.Git.Run("switch", "--quiet", "-c", "1-2-stable");
        fixture.Git.Git.Push("origin", "1-2-stable");
        var shared = fixture.Git.Git.Commit("HEAD")!;
        fixture.Git.Run("switch", "--quiet", "master");
        fixture.Commit("LATER.md", "Later.\n");
        StableTag("v2.0.0");
        fixture.Git.Run("checkout", "--quiet", "--detach", shared);
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "event.json");
        File.WriteAllText(path, """{ "workflow_run": { "head_branch": "1-2-stable" } }""");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_EVENT_NAME"] = "workflow_run";
        fixture.Environment["GITHUB_EVENT_PATH"] = path;
        fixture.Environment["GITHUB_REF"] = "refs/heads/master";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        var artifacts = Path.Combine(directory.Path, "release");

        var (code, _, error) = fixture.Cli("release", "--phase", "prepare", "--release-version", "next", "--artifact-directory", artifacts);

        Assert.True(code == 0, error);
    }

    [Theory]
    [InlineData("preflight", null, null)]
    [InlineData("prepare", null, null)]
    [InlineData("release", null, null)]
    [InlineData("release", "preflight", null)]
    [InlineData("release", "prepare", null)]
    [InlineData("release", null, "1.2.3")]
    [InlineData("release", null, "1.2.3-rc.1")]
    public void ReleasesOnlyAChannelAfterCi(string command, string? phase, string? version)
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");
        StartedBy("workflow_run");
        var head = fixture.Git.Git.Commit("HEAD");
        var artifacts = Path.Combine(fixture.Git.Temporary, "cli");
        string[] arguments = [command, .. phase is null ? Array.Empty<string>() : ["--phase", phase], .. version is null ? Array.Empty<string>() : ["--release-version", version], .. command == "preflight" || phase == "preflight" ? Array.Empty<string>() : ["--artifact-directory", artifacts]];

        var (code, output, error) = fixture.Cli(arguments);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal("A workflow_run can only release a prerelease channel. Set the version to a channel of npr.json, such as next, or to a build of one, such as 1.2.0-next.4. Start any other release by hand, with workflow_dispatch.", error.Trim());
        Assert.Empty(fixture.Feed.Packages);
        Assert.Empty(fixture.GitHub.Releases);
        Assert.Empty(fixture.Git.Git.RemoteTags("origin", "v*"));
        Assert.Equal(head, fixture.Git.Git.Commit("HEAD"));
        Assert.False(Directory.Exists(artifacts));
    }

    [Theory]
    [InlineData("next")]
    [InlineData("1.2.3-next.1")]
    public void ReleasesAChannelAfterCi(string version)
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");
        StartedBy("workflow_run");

        var (code, _, error) = fixture.Cli("release", "--phase", "prepare", "--release-version", version, "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));

        Assert.True(code == 0, error);
    }

    [Theory]
    [InlineData("workflow_dispatch")]
    [InlineData("push")]
    [InlineData("schedule")]
    public void ReleasesAStableVersionInAnyOtherEvent(string name)
    {
        fixture.Commit("npr.json", """{ "validation": [], "channels": { "next": {} } }""");
        StartedBy(name);

        var (code, _, error) = fixture.Cli("release", "--phase", "prepare", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));

        Assert.True(code == 0, error);
    }

    [Fact]
    public void RefusesAnUnreadableWorkflowRunEvent()
    {
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_EVENT_NAME"] = "workflow_run";
        fixture.Environment["GITHUB_EVENT_PATH"] = Path.Combine(fixture.Git.Path, "no-such-event.json");
        fixture.Environment["GITHUB_REPOSITORY"] = "owner/name";

        var (code, _, error) = fixture.Cli("preflight", "--release-version", "next");

        Assert.NotEqual(0, code);
        Assert.Contains("Could not read the workflow_run event in ", error, StringComparison.Ordinal);
    }

    private void StartedBy(string name)
    {
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_EVENT_NAME"] = name;
        fixture.Environment["GITHUB_REF"] = "refs/heads/master";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
    }

    private ReleaseOptions Options(Configuration? config = null) => fixture.Options(config ?? Channel) with { PrereleaseChannel = "next" };

    private ReleaseResult Run(ReleaseMode mode = ReleaseMode.Release, Configuration? config = null) => new ReleaseEngine(Options(config)).Run(mode);

    private ReleaseException Fails(Configuration? config = null) => Assert.Throws<ReleaseException>(() => Run(config: config));

    // Creates a lightweight tag on the remote only, as another clone would.
    private void Tag(string tag, string commit) => fixture.Git.Run("push", "--quiet", "origin", $"{commit}:refs/tags/{tag}");

    // Creates a stable tag at HEAD, locally and on the remote, as a release does.
    private void StableTag(string tag)
    {
        fixture.Git.Run("tag", tag);
        fixture.Git.Run("push", "--quiet", "origin", $"refs/tags/{tag}");
    }

    private sealed class EmptyNotes : IReleaseNotesProvider
    {
        public string Generate(ReleaseNotesRequest request) => " ";
    }
}
