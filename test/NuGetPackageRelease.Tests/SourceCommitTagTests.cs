namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases with <c>tag-updates</c> set to <c>none</c>, which commit nothing and tag the source commit.
/// </summary>
public sealed class SourceCommitTagTests : IDisposable
{
    private const string Dated = "# Changelog\n\n## 1.4.0 (2026/12/02)\n\n- A door.\n\n## 1.3.0 (2026/12/01)\n\n- A wheel.\n";

    private const string Changes = "\"tag-updates\" set to \"none\" releases the source commit as it is, but preparing the release changes ";

    private static readonly Configuration Source = new() { Validation = [], BranchUpdates = BranchUpdates.None, TagUpdates = TagUpdates.None };

    private static readonly Configuration Next = Source with { Channels = new Dictionary<string, Channel> { ["next"] = new() } };

    private static readonly Configuration Undated = Source with { Changelog = "none", ChangelogFormat = ChangelogFormat.Disabled };

    private readonly ReleaseFixture fixture = new(Dated);

    public SourceCommitTagTests() => fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("1.2.3", "0.0.0", StringComparison.Ordinal));

    [Fact]
    public void TagsTheSourceCommitWithAPlaceholderVersion()
    {
        var source = Head;

        var first = Run("1.3.0");
        var again = Run("1.3.0");

        Assert.Equal(source, first.Commit);
        Assert.Equal(source, again.Commit);
        Assert.Equal(source, Head);
        Assert.Equal(source, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.Equal(source, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Contains(("example.widget", "1.3.0"), fixture.Feed.Packages.Keys);
        Assert.Contains("A wheel.", fixture.GitHub.Releases["v1.3.0"].Body, StringComparison.Ordinal);
        Assert.All(again.Packages, package => Assert.Equal("reused", package.Outcome));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void PublishesAPreparedRelease()
    {
        var options = fixture.Options(Source) with { Version = ReleaseVersion.Parse("1.3.0") };
        var prepared = new ReleaseEngine(options).Run(ReleaseMode.PreparePhase);
        fixture.Git.PushElsewhere();

        var result = new ReleaseEngine(options with { Version = null }).Run(ReleaseMode.PublishPhase);

        Assert.Equal(Head, prepared.Commit);
        Assert.Equal(Head, result.Commit);
        Assert.Equal(Head, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
    }

    [Fact]
    public void ReleasesSeveralVersionsFromOneCommit()
    {
        Run("1.3.0");
        Run("1.4.0");

        Assert.Equal(Head, fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.Equal(Head, fixture.Git.Git.RemoteTag("origin", "v1.4.0"));
    }

    [Fact]
    public void ReleasesTheReleaseCommitOfAnotherVersion()
    {
        fixture.Commit("merged.txt", "Merged.\n", "Release 1.3.0.\n\nBranch-Updates: pull-request");

        var first = Run("1.4.0");
        var again = Run("1.4.0");

        Assert.Equal(Head, first.Commit);
        Assert.Equal(first.Packages.Select(package => package.ContentDigest), again.Packages.Select(package => package.ContentDigest));
    }

    [Fact]
    public void GivesTheVersionToTheCommandsThatBuild()
    {
        var check = Command("test \"$NPR_RELEASE_VERSION\" = 1.3.0");
        var config = Source with
        {
            Validation = [check],
            Pack = ["dotnet", "pack", "--configuration", "Release", "-p:Version={release-version}", "Widget"],
            PackageCommand = Command("test \"$NPR_RELEASE_VERSION\" = 1.3.0 && mkdir -p obj && echo widget > obj/widget.txt"),
            ArtifactCheckCommand = check,
            Assets = ["obj/widget.txt"],
        };

        Assert.Equal("1.3.0", Run("1.3.0", config).Version.ToString());
        Assert.Contains("widget.txt", fixture.GitHub.Releases["v1.3.0"].Assets.Keys);
    }

    [Fact]
    public void GivesTheVersionToThePackCommand()
    {
        var pack = Command("dotnet pack --configuration Release -p:Version=$NPR_RELEASE_VERSION \"$@\"");

        Assert.Equal("1.3.0", Run("1.3.0", Source with { Pack = pack }).Version.ToString());
    }

    [Fact]
    public void StopsBeforeTheTagWhenAPackageHasAnotherVersion()
    {
        var error = Fails("1.3.0", Source with { Pack = ["dotnet", "pack", "--configuration", "Release"] });

        Assert.Contains("0.0.0", error.Message, StringComparison.Ordinal);
        Assert.Contains("1.3.0", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.3.0"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.3.0"));
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void RefusesAReferenceThatWouldChange()
    {
        fixture.Commit("README.md", "Install 1.2.0.\n");
        var reference = new Reference("README.md", @"Install (\S+)\.$");
        foreach (var config in new[] { Source with { ReleaseReferences = [reference] }, Source with { VersionReferences = [reference] } })
        {
            Assert.Equal($"{Changes}README.md.", Fails("1.3.0", config).Message);
            var preflight = Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(config) with { Version = ReleaseVersion.Parse("1.3.0") }).Preflight());
            Assert.Contains($"{Changes}README.md.", preflight.Message, StringComparison.Ordinal);
        }

        Assert.Equal("Install 1.2.0.\n", fixture.Read("README.md"));

        // A reference that has the version changes nothing, and a channel leaves the release references alone.
        fixture.Commit("README.md", "Install 1.3.0.\n");
        Assert.Equal(Head, Run("1.3.0", Source with { ReleaseReferences = [reference] }).Commit);
        Assert.Equal(Head, Build(Next with { ReleaseReferences = [reference] }).Commit);
    }

    [Theory]
    [InlineData("Widget/Widget.cs", "")]
    [InlineData("generated.txt", "?? generated.txt")]
    public void RefusesTheChangesOfAHook(string file, string left)
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Prepare, context => File.WriteAllText(Path.Combine(context.Root, file), "changed"));
        var options = fixture.Options(Source, hooks) with { Version = ReleaseVersion.Parse("1.3.0") };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Equal($"{Changes}{file}.", error.Message);

        // npr restores the files that Git tracks, and deletes none.
        Assert.Equal(left, string.Join("\n", fixture.Git.Git.Status()));
        Assert.Null(fixture.Git.Git.LocalTag("v1.3.0"));
    }

    [Fact]
    public void RefusesAChangelogWithoutADatedSection()
    {
        fixture.Commit("CHANGELOG.md", "# Changelog\n\n## 1.3.0 (Next)\n\n- A wheel.\n");

        Assert.StartsWith("CHANGELOG.md has no dated section for 1.3.0, and", Fails("1.3.0").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesToPushTheBranch()
    {
        var error = Fails("1.3.0", Source with { BranchUpdates = BranchUpdates.Push });

        Assert.Equal("The configuration sets \"tag-updates\" to \"none\", which releases the source commit as it is, so \"branch-updates\" must be \"none\".", error.Message);
    }

    [Fact]
    public void ChoosesASemanticVersion()
    {
        var config = Source with { Workflow = ReleaseWorkflow.Semantic, Changelog = "none", ChangelogFormat = ChangelogFormat.Disabled };
        Run("1.3.0", config);
        fixture.Commit("door.txt", "Door.\n", "feat: a door");

        var result = new ReleaseEngine(fixture.Options(config)).Run(ReleaseMode.Release);

        Assert.Equal("1.4.0", result.Version.ToString());
        Assert.Equal(Head, result.Commit);
        Assert.Equal("1.4.0", new ReleaseEngine(fixture.Options(config)).Run(ReleaseMode.Release).Version.ToString());
    }

    [Fact]
    public void TagsTheTestedCommitOfAChannelBuild()
    {
        Run("1.3.0");
        var source = Head;

        var first = Build();
        var again = Build();

        Assert.Equal("1.3.1-next.1", first.Version.ToString());
        Assert.Equal("1.3.1-next.1", again.Version.ToString());
        Assert.Equal(source, first.Commit);
        Assert.Equal(source, fixture.Git.Git.RemoteTag("origin", "v1.3.1-next.1"));

        // Another checkout finds the build too.
        fixture.Git.Run("tag", "--delete", "v1.3.1-next.1");
        Assert.Equal("1.3.1-next.1", Build().Version.ToString());

        fixture.Git.Run("checkout", "--quiet", "master");
        fixture.Commit("later.txt", "Later.\n");
        Assert.Equal("1.3.1-next.2", Build().Version.ToString());

        // An older commit is not built after a newer one.
        fixture.Git.Run("checkout", "--quiet", $"{source}^");
        Assert.Contains("v1.3.1-next.2 was built from", Assert.Throws<ReleaseException>(() => Build()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.0.0")]
    [InlineData("1.5.0")]
    public void RefusesToBuildACommitOlderThanTheLastRelease(string version)
    {
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("0.0.0", version, StringComparison.Ordinal) + "\n");
        var late = Head;
        fixture.Commit("feature.txt", "New.\n");
        Run("1.4.0", Next with { ChangelogFormat = ChangelogFormat.Disabled });
        var source = Head;
        fixture.Git.Run("checkout", "--quiet", late);

        Assert.StartsWith($"v1.4.0 was released from {source}, which {late} does not contain,", Assert.Throws<ReleaseException>(() => Build()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishesAPreparedChannelBuild()
    {
        Run("1.3.0");
        var options = fixture.Options(Next) with { PrereleaseChannel = "next" };
        var prepared = new ReleaseEngine(options).Run(ReleaseMode.PreparePhase);

        var result = new ReleaseEngine(options).Run(ReleaseMode.PublishPhase);

        Assert.Equal(prepared.Commit, result.Commit);
        Assert.Equal(Head, fixture.Git.Git.RemoteTag("origin", "v1.3.1-next.1"));
    }

    [Fact]
    public void BuildsAgainWhenTheSettingChanged()
    {
        Run("1.3.0");
        var source = Head;
        var commits = Next with { TagUpdates = TagUpdates.Commit };

        Assert.Equal("1.3.1-next.1", Build().Version.ToString());
        var committed = Build(commits);
        Assert.Equal("1.3.1-next.2", committed.Version.ToString());
        Assert.Equal(source, fixture.Git.Git.Commit($"{committed.Commit}^"));

        // Each setting finds its own build of the commit.
        fixture.Git.Run("checkout", "--quiet", "master");
        Assert.Equal("1.3.1-next.1", Build().Version.ToString());
        fixture.Git.Run("checkout", "--quiet", "master");
        Assert.Equal("1.3.1-next.2", Build(commits).Version.ToString());
    }

    [Fact]
    public void ReleasesALowerVersionThanABuild()
    {
        var config = Next with { ChangelogFormat = ChangelogFormat.Disabled };
        Run("1.3.0", config);
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("0.0.0", "2.0.0", StringComparison.Ordinal));
        Assert.Equal("2.0.0-next.1", Build(config).Version.ToString());
        fixture.Git.Run("checkout", "--quiet", "master");

        Assert.Equal("1.3.1", Run("1.3.1", config).Version.ToString());

        // Without the channel, the build counts as a prerelease of the branch.
        var error = Fails("1.3.2", config with { Channels = new Dictionary<string, Channel>() });
        Assert.StartsWith("The version 1.3.2 must be higher than 2.0.0-next.1, which v2.0.0-next.1 released in the history of master.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StartsTheNotesBeforeTheCommitOfAMergedRelease()
    {
        fixture.Commit("merged.txt", "Merged.\n", "Release 1.3.0.\n\nBranch-Updates: pull-request");
        var notes = new RecordedNotes();

        foreach (var version in new[] { "1.4.0", "1.5.0" })
        {
            new ReleaseEngine(fixture.Options(Undated) with { Version = ReleaseVersion.Parse(version), ReleaseNotes = notes }).Run(ReleaseMode.Release);
        }

        Assert.Equal([null, null], notes.Previous);
    }

    [Fact]
    public void ReleasesAnOlderLineBesideAMergedReleaseCommit()
    {
        fixture.Commit("merged.txt", "Merged.\n", "Release 1.3.0.\n\nBranch-Updates: pull-request");
        Run("1.4.0", Undated);
        fixture.Git.Run("checkout", "--quiet", "-b", "1.3", "HEAD~1");
        fixture.Git.Run("push", "--quiet", "origin", "1.3");

        Assert.Equal("1.3.1", Run("1.3.1", Undated with { Branches = ["master", "1.3"] }).Version.ToString());
    }

    [Fact]
    public void ComparesAManualPrereleaseThatChangedNothing()
    {
        // The channel is declared after the first prerelease, which is therefore an ordinary one.
        var config = Undated with { TagUpdates = TagUpdates.Commit };
        fixture.Commit("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("0.0.0", "1.3.0-next.4", StringComparison.Ordinal));
        Assert.Equal(Head, Run("1.3.0-next.4", config).Commit);
        fixture.Commit("later.txt", "Later.\n");

        Assert.StartsWith("The version 1.3.0-beta.1 must be higher than 1.3.0-next.4,", Fails("1.3.0-beta.1", config with { Channels = Next.Channels }).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesToBuildAnOlderCommitWithALocalTag()
    {
        Run("1.3.0");
        fixture.Git.Run("tag", "v1.3.1-next.1");
        fixture.Commit("later.txt", "Later.\n");
        fixture.Git.Run("push", "--quiet", "origin", "HEAD:refs/tags/v1.3.1-next.2");
        fixture.Git.Run("checkout", "--quiet", "HEAD~1");

        Assert.StartsWith("v1.3.1-next.2 was built from", Assert.Throws<ReleaseException>(() => Build()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NamesALocalTagLeftByAnEarlierRun()
    {
        Run("1.3.0");
        fixture.Git.Run("tag", "v1.3.1-next.1");

        Assert.Equal("The local tag v1.3.1-next.1 is not on origin. Delete it with git tag -d v1.3.1-next.1.", Assert.Throws<ReleaseException>(() => Build()).Message);
    }

    [Fact]
    public void ReleasesAndVerifiesFromTheCommandLine()
    {
        fixture.Commit("npr.json", "{\"branch-updates\": \"none\", \"tag-updates\": \"none\", \"validation\": [], \"channels\": {\"next\": {\"destinations\": [\"github\"]}}}\n");
        foreach (var (version, released) in new[] { ("1.3.0", "1.3.0"), ("next", "1.3.1-next.1") })
        {
            var artifacts = Path.Combine(fixture.Git.Temporary, version);
            var (code, _, error) = fixture.Cli("release", "--release-version", version, "--artifact-directory", artifacts);
            Assert.True(code == 0, error);

            // The channel publishes nothing to nuget.org, so its verification must not look there.
            var (verified, _, problem) = fixture.Cli("verify", "--release-version", released, "--artifact-directory", artifacts);
            Assert.True(verified == 0, problem);
        }
    }

    public void Dispose() => fixture.Dispose();

    private string Head => fixture.Git.Git.Commit("HEAD")!;

    // Git runs an alias with its own shell, on Windows too.
    private static string[] Command(string script) => ["git", "-c", $"alias.npr-test=!f() {{ {script}; }}; f", "npr-test"];

    private ReleaseResult Run(string version, Configuration? config = null) => new ReleaseEngine(fixture.Options(config ?? Source) with { Version = ReleaseVersion.Parse(version) }).Run(ReleaseMode.Release);

    private ReleaseResult Build(Configuration? config = null) => new ReleaseEngine(fixture.Options(config ?? Next) with { PrereleaseChannel = "next" }).Run(ReleaseMode.Release);

    private ReleaseException Fails(string version, Configuration? config = null) => Assert.Throws<ReleaseException>(() => Run(version, config));

    private sealed class RecordedNotes : IReleaseNotesProvider
    {
        public List<string?> Previous { get; } = [];

        public string Generate(ReleaseNotesRequest request)
        {
            Previous.Add(request.PreviousTag);
            return "- A change.";
        }
    }
}
