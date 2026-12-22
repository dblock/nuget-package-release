namespace NuGetPackageRelease.Tests;

public sealed class ReleaseEngineTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void Releases()
    {
        var result = fixture.Run();

        Assert.Equal(ReleaseFixture.Version, result.Version);
        Assert.Equal("v1.2.3", result.Tag);
        Assert.Equal(ReleaseVersion.Parse("1.2.4"), result.NextVersion);
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Equal(1, result.Attempts);
        Assert.Equal(["example.widget.1.2.3.nupkg:published", "example.widget.1.2.3.snupkg:published"], result.Packages.Select(package => $"{package.FileName.ToLowerInvariant()}:{package.Outcome}"));
        Assert.All(result.Packages, package => Assert.Equal("Example.Widget", package.Id));
        Assert.Equal(1, fixture.ApiKeyCalls);
        Assert.Equal(["api-key", "api-key"], fixture.Feed.ApiKeys);
        Assert.Contains(("example.widget", "1.2.3"), fixture.Feed.Packages.Keys);
        Assert.Contains(("example.widget", "1.2.3"), fixture.Feed.Symbols.Keys);
        Assert.Empty(fixture.Sleeps);

        Assert.Equal(result.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(result.DevelopmentCommit, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Equal("Release 1.2.3.", fixture.Subject(result.Commit));
        Assert.Equal("Prepare for 1.2.4 development.", fixture.Subject(result.DevelopmentCommit!));
        Assert.Contains("<Version>1.2.3</Version>", fixture.Remote("v1.2.3", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Contains("## 1.2.3 (2026/12/07)\n\n- A widget.\n\n", fixture.Remote("v1.2.3", "CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("<Version>1.2.4</Version>", fixture.Remote("master", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.StartsWith("# Changelog\n\n## 1.2.4 (Next)\n\n- Your contribution here.\n\n## 1.2.3 (2026/12/07)", fixture.Remote("master", "CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Empty(fixture.Git.Git.Status());

        var release = fixture.GitHub.Releases["v1.2.3"];
        Assert.Equal("v1.2.3", release.Name);
        Assert.Equal("- A widget.", release.Body);
        Assert.True(release.Latest);
        Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg"], release.Assets.Keys.Order(StringComparer.Ordinal));

        Assert.True(File.Exists(Path.Combine(fixture.Artifacts, "release.bundle")));
        Assert.Contains("Created the GitHub Release v1.2.3.", fixture.Progress);
        Assert.Contains("Pushed master and v1.2.3 to origin.", fixture.Progress);
        Assert.Contains("Pushed the next development version 1.2.4.", fixture.Progress);
        Assert.Contains("nuget.org serves every package with the released contents.", fixture.Progress);
    }

    [Fact]
    public void PreparesWithoutPublishingOrPushing()
    {
        var remoteTip = fixture.Git.Git.RemoteBranch("origin", "master");

        var result = fixture.Run(ReleaseMode.Prepare);

        Assert.Equal(VerificationStatus.Pending, result.Verification);
        Assert.Equal(0, result.Attempts);
        Assert.Null(result.NextVersion);
        Assert.Null(result.DevelopmentCommit);
        Assert.All(result.Packages, package => Assert.Equal("pending", package.Outcome));
        Assert.Equal(0, fixture.ApiKeyCalls);
        Assert.Empty(fixture.Feed.Requests);
        Assert.Empty(fixture.GitHub.Requests);
        Assert.Equal(result.Commit, fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(remoteTip, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.True(File.Exists(Path.Combine(fixture.Artifacts, "release.bundle")));
    }

    [Fact]
    public void ReleasesAPreparedTagWithoutAnotherCommit()
    {
        var prepared = fixture.Run(ReleaseMode.Prepare);

        var result = fixture.Run();

        Assert.Equal(prepared.Commit, result.Commit);
        Assert.Equal(prepared.Commit, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal(prepared.Commit, fixture.Git.Run("rev-parse", "HEAD~1").Trim());
        Assert.Equal("- A widget.", fixture.GitHub.Releases["v1.2.3"].Body);
        Assert.Contains("Reusing the release commit " + prepared.Commit + " of v1.2.3.", fixture.Progress);
    }

    [Fact]
    public void PassesTheVersionsToValidation()
    {
        var output = Path.Combine(fixture.Git.Temporary, "versions.txt");
        IReadOnlyList<string> command = OperatingSystem.IsWindows()
            ? ["cmd", "/c", $"echo %NPR_RELEASE_VERSION% %NPR_NEXT_VERSION%> {output}"]
            : ["sh", "-c", "echo \"$NPR_RELEASE_VERSION $NPR_NEXT_VERSION\" > \"$0\"", output];

        fixture.Run(ReleaseMode.Prepare, new Configuration { Validation = [command] });

        Assert.Equal("1.2.3 1.2.4", File.ReadAllText(output).Trim());
        Assert.Contains($"Running {ProcessRunner.Display(command)}.", fixture.Progress);
    }

    [Fact]
    public void PassesAnEmptyNextVersionToValidationWhenDisabled()
    {
        var output = Path.Combine(fixture.Git.Temporary, "versions.txt");
        IReadOnlyList<string> command = OperatingSystem.IsWindows()
            ? ["cmd", "/c", $"echo [%NPR_RELEASE_VERSION%]> {output}"]
            : ["sh", "-c", "echo \"[$NPR_RELEASE_VERSION][$NPR_NEXT_VERSION]\" > \"$0\"", output];

        fixture.Run(ReleaseMode.Prepare, new Configuration { Validation = [command], NextVersion = NextVersion.Disabled });

        Assert.Equal(OperatingSystem.IsWindows() ? "[1.2.3]" : "[1.2.3][]", File.ReadAllText(output).Trim());
    }

    [Fact]
    public void StopsWhenValidationFails()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [["git", "no-such-command"]] });

        Assert.Contains("git no-such-command", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Contains("<Version>1.2.3</Version>", fixture.Read("Directory.Build.props"), StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Requests);
    }

    [Theory]
    [InlineData(ReleaseMode.Release)]
    [InlineData(ReleaseMode.Prepare)]
    [InlineData(ReleaseMode.PreparePhase)]
    public void ValidatesTheEditedFilesAndRestoresThemWhenValidationFails(ReleaseMode mode)
    {
        var head = fixture.Git.Git.Commit("HEAD");
        var seen = Path.Combine(fixture.Git.Temporary, "seen.md");
        IReadOnlyList<string> copy = OperatingSystem.IsWindows()
            ? ["cmd", "/c", $"copy CHANGELOG.md {seen}"]
            : ["cp", "CHANGELOG.md", seen];

        fixture.Fails(mode, new Configuration { Validation = [copy, ["git", "no-such-command"]] });

        Assert.Contains("## 1.2.3 (2026/12/07)", File.ReadAllText(seen), StringComparison.Ordinal);
        Assert.Equal(ReleaseFixture.Changelog, fixture.Read("CHANGELOG.md"));
        Assert.Empty(fixture.Git.Git.Status());
        Assert.Equal(head, fixture.Git.Git.Commit("HEAD"));
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Feed.Packages);

        fixture.Run(config: new Configuration { Validation = [] });
        Assert.Equal("Release 1.2.3.", fixture.Subject("v1.2.3"));
    }

    [Fact]
    public void RestoresAnOverriddenVersionWhenValidationFails()
    {
        var manifest = fixture.Read("Directory.Build.props");
        var options = fixture.Options(new Configuration { Validation = [["git", "no-such-command"]] }) with { Version = ReleaseVersion.Parse("1.3.0") };

        Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Equal(manifest, fixture.Read("Directory.Build.props"));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Theory]
    [InlineData("CHANGELOG.md")]
    [InlineData("Directory.Build.props")]
    public void StopsWhenValidationChangesAFile(string path)
    {
        var before = fixture.Read(path);
        IReadOnlyList<string> append = OperatingSystem.IsWindows()
            ? ["cmd", "/c", $"echo changed>> {path}"]
            : ["sh", "-c", "echo changed >> \"$0\"", path];

        var error = fixture.Fails(config: new Configuration { Validation = [append] });

        Assert.Contains($"M {path}", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        if (path == "CHANGELOG.md")
        {
            Assert.Equal(before, fixture.Read(path));
            Assert.Empty(fixture.Git.Git.Status());
        }
        else
        {
            // The release did not edit this file, so the change of validation stays for a person to look at.
            Assert.EndsWith("changed", fixture.Read(path).TrimEnd(), StringComparison.Ordinal);
            Assert.Equal([$" M {path}"], fixture.Git.Git.Status());
        }
    }

    [Fact]
    public void StopsWhenValidationRevertsAnEdit()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [["git", "checkout", "--", "CHANGELOG.md"]] });

        Assert.Contains("M CHANGELOG.md", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
    }

    [Fact]
    public void RestoresFilesOfPrepareHooksAndLeavesNewFiles()
    {
        var manifest = fixture.Read("Directory.Build.props");
        var hooks = new LifecycleHooks().After(ReleaseStep.Prepare, _ =>
        {
            fixture.Write("Directory.Build.props", manifest + "<!-- hook -->\n");
            fixture.Write("HOOK.md", "Hook.\n");
        });

        fixture.Fails(config: new Configuration { Validation = [["git", "no-such-command"]] }, hooks: hooks);

        Assert.Equal(manifest, fixture.Read("Directory.Build.props"));
        Assert.Equal(["?? HOOK.md"], fixture.Git.Git.Status());
        Assert.Contains(fixture.Progress, line => line.Contains("?? HOOK.md", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ReleaseStep.Prepare)]
    [InlineData(ReleaseStep.Validate)]
    [InlineData(ReleaseStep.Commit)]
    public void RestoresTheFilesWhenAHookFailsBeforeTheReleaseCommit(ReleaseStep step)
    {
        var hooks = new LifecycleHooks();
        _ = step == ReleaseStep.Prepare
            ? hooks.After(step, _ => throw new ReleaseException("Stopped."))
            : hooks.Before(step, _ => throw new ReleaseException("Stopped."));

        fixture.Fails(hooks: hooks);

        Assert.Equal(ReleaseFixture.Changelog, fixture.Read("CHANGELOG.md"));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Theory]
    [InlineData(ReleaseStep.Validate)]
    [InlineData(ReleaseStep.Commit)]
    public void RefusesHooksThatChangeAnEditedFileAfterPrepare(ReleaseStep step)
    {
        var hooks = new LifecycleHooks().Before(step, _ => fixture.Write("CHANGELOG.md", "Hook.\n"));

        var error = fixture.Fails(hooks: hooks);

        Assert.Contains("changed files", error.Message, StringComparison.Ordinal);
        Assert.Equal(ReleaseFixture.Changelog, fixture.Read("CHANGELOG.md"));
    }

    [Fact]
    public void StopsWhenValidationRemovesANewFileOfAHook()
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Prepare, _ => fixture.Write("HOOK.md", "Hook.\n"));

        var error = fixture.Fails(config: new Configuration { Validation = [["git", "clean", "--quiet", "--force"]] }, hooks: hooks);

        Assert.Contains(" D HOOK.md", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void KeepsTheReleaseCommitWhenValidationFailsOnARerun()
    {
        fixture.Run(ReleaseMode.Prepare, new Configuration { Validation = [] });
        var head = fixture.Git.Git.Commit("HEAD");

        fixture.Fails(config: new Configuration { Validation = [["git", "no-such-command"]] });

        Assert.Equal(head, fixture.Git.Git.Commit("HEAD"));
        Assert.Equal(head, fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void ReportsTheValidationFailureWhenRestoringFails()
    {
        // The lock of the index makes Git refuse to restore.
        var config = new Configuration { Validation = [["git", "config", "--file", ".git/index.lock", "a.b", "c"], ["git", "no-such-command"]] };

        var error = fixture.Fails(config: config);

        Assert.Contains("git no-such-command", error.Message, StringComparison.Ordinal);
        Assert.Contains(fixture.Progress, line => line.StartsWith("Restoring the release files failed.", StringComparison.Ordinal));
    }

    [Fact]
    public void ReleasesAnOverriddenVersion()
    {
        var options = fixture.Options() with { Version = ReleaseVersion.Parse("1.3.0") };

        var result = new ReleaseEngine(options).Run(ReleaseMode.Release);

        Assert.Equal("v1.3.0", result.Tag);
        Assert.Equal(ReleaseVersion.Parse("1.3.1"), result.NextVersion);
        Assert.Contains("<Version>1.3.0</Version>", fixture.Remote("v1.3.0", "Directory.Build.props"), StringComparison.Ordinal);
        Assert.Contains(("example.widget", "1.3.0"), fixture.Feed.Packages.Keys);
    }

    [Fact]
    public void SkipsTheNextVersionWhenDisabled()
    {
        var result = fixture.Run(config: new Configuration { Validation = [], NextVersion = NextVersion.Disabled });

        Assert.Null(result.NextVersion);
        Assert.Null(result.DevelopmentCommit);
        Assert.Equal(result.Commit, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Equal(VerificationStatus.Verified, result.Verification);
    }

    [Fact]
    public void SkipsTheGitHubReleaseWhenDisabled()
    {
        fixture.Run(config: new Configuration { Validation = [], Destinations = [Destination.NuGet] });

        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void SkipsTheGitHubReleaseWithoutAClient()
    {
        var options = fixture.Options() with { Host = null };

        new ReleaseEngine(options).Run(ReleaseMode.Release);

        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void ReleasesWithoutAChangelog()
    {
        using var other = new ReleaseFixture(changelog: null);
        other.Run(ReleaseMode.Prepare);

        var result = other.Run();

        Assert.Equal("Release 1.2.3.", other.GitHub.Releases["v1.2.3"].Body);
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Equal("Prepare for 1.2.4 development.", other.Subject("master"));
    }

    [Fact]
    public void WaitsUntilNuGetServesThePackages()
    {
        fixture.Feed.HiddenLookups = 2;

        var result = fixture.Run();

        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Equal(3, result.Attempts);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], fixture.Sleeps);
    }

    [Fact]
    public void ReportsPackagesThatNuGetDoesNotServeInTime()
    {
        fixture.Feed.HiddenLookups = 100;

        var result = fixture.Run(config: new Configuration { Validation = [], VerificationAttempts = 3, VerificationDelaySeconds = 2 });

        Assert.Equal(VerificationStatus.NotVisible, result.Verification);
        Assert.Equal(3, result.Attempts);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)], fixture.Sleeps);
        Assert.Contains("nuget.org did not serve Example.Widget 1.2.3 after 3 attempts.", fixture.Progress);
        Assert.NotNull(result.DevelopmentCommit);
    }

    [Fact]
    public void VerifiesTheReleasedVersionAfterTheManifestAdvances()
    {
        string? manifest = null;
        var hooks = new LifecycleHooks().Before(ReleaseStep.Verify, _ => manifest = fixture.Read("Directory.Build.props"));

        var result = fixture.Run(hooks: hooks);

        Assert.Contains("<Version>1.2.4</Version>", manifest, StringComparison.Ordinal);
        Assert.Equal(VerificationStatus.Verified, result.Verification);
        Assert.Contains("GET /flat/example.widget/1.2.3/example.widget.1.2.3.nupkg", fixture.Feed.Requests);
        Assert.DoesNotContain(fixture.Feed.Requests, request => request.Contains("1.2.4", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsPackagesThatTheConsumerCheckSkips()
    {
        fixture.Write("Templates/Example.Templates.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <PackageType>Template</PackageType>\n    <IncludeBuildOutput>false</IncludeBuildOutput>\n  </PropertyGroup>\n  <ItemGroup>\n    <Compile Remove=\"**\" />\n    <None Include=\"template.txt\" Pack=\"true\" PackagePath=\"content\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Templates/template.txt", "A template.\n");
        fixture.Write("Example.slnx", "<Solution>\n  <Project Path=\"Templates/Example.Templates.csproj\" />\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n</Solution>\n");
        fixture.Git.Run("add", "--all");
        fixture.Git.Run("commit", "--quiet", "-m", "Add templates.");
        fixture.Git.Run("push", "--quiet", "origin", "master");

        var result = fixture.Run(ReleaseMode.Prepare);

        Assert.Contains("Example.Templates", result.Packages.Select(package => package.Id));
        Assert.Contains("The consumer check skipped Example.Templates, which are neither libraries nor tools.", fixture.Progress);
    }

    [Fact]
    public void RunsWithDefaultOptions()
    {
        var all = fixture.Options();
        var options = new ReleaseOptions
        {
            Root = all.Root,
            ArtifactDirectory = all.ArtifactDirectory,
            Config = all.Config,
            Runner = all.Runner,
            Identity = all.Identity,
            Publisher = all.Publisher,
            ApiKey = all.ApiKey,
            ConsumerSources = [],
        };

        var result = new ReleaseEngine(options).Run(ReleaseMode.Prepare);

        Assert.Equal("v1.2.3", result.Tag);
        Assert.Empty(fixture.Progress);
    }

    [Fact]
    public void RequiresAnArtifactDirectoryOutsideTheRepository()
    {
        var options = fixture.Options() with { ArtifactDirectory = Path.Combine(fixture.Git.Path, "artifacts") };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Equal($"The artifact directory {Path.Combine(fixture.Git.Path, "artifacts")} must be outside the repository.", error.Message);
    }

    [Fact]
    public void RequiresAnArtifactDirectoryOutsideTheRepositoryRoot()
    {
        var options = fixture.Options() with { ArtifactDirectory = Path.Combine(fixture.Git.Git.Root, "artifacts") };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Contains("must be outside the repository.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresAnArtifactDirectoryOutsideTheRepositoryThroughALink()
    {
        var link = Path.Combine(fixture.Git.Temporary, "link");
        try
        {
            Directory.CreateSymbolicLink(link, fixture.Git.Git.Root);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            // Windows creates symbolic links only in developer mode or as an administrator.
            return;
        }

        var options = fixture.Options() with { ArtifactDirectory = Path.Combine(link, "artifacts") };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Equal($"The artifact directory {Path.Combine(link, "artifacts")} must be outside the repository.", error.Message);
    }

    [Fact]
    public void RequiresTheRepositoryRootNotToBeTheArtifactDirectory()
    {
        var options = fixture.Options() with { ArtifactDirectory = fixture.Git.Git.Root };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Contains("must be outside the repository.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresAnEmptyArtifactDirectory()
    {
        var options = fixture.Options();
        Directory.CreateDirectory(options.ArtifactDirectory);
        File.WriteAllText(Path.Combine(options.ArtifactDirectory, "old.nupkg"), "old");

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Equal($"The artifact directory {options.ArtifactDirectory} must be empty.", error.Message);
    }

    [Fact]
    public void AcceptsAnEmptyArtifactDirectory()
    {
        var options = fixture.Options();
        Directory.CreateDirectory(options.ArtifactDirectory);

        var result = new ReleaseEngine(options).Run(ReleaseMode.Prepare);

        Assert.Equal("v1.2.3", result.Tag);
    }

    public void Dispose() => fixture.Dispose();

    [Theory]
    [InlineData("v1.3.0")]
    [InlineData("v2.0.0-rc.1")]
    public void RefusesAVersionBelowAReleaseInItsHistory(string tag)
    {
        fixture.Git.Run("tag", tag, "HEAD~1");

        var error = fixture.Fails(ReleaseMode.Prepare);

        Assert.Equal($"The version 1.2.3 must be higher than {tag[1..]}, which {tag} released in the history of master. Release a higher version, or release an older line from a maintenance branch.", error.Message);
        Assert.Empty(fixture.Git.Git.Status());
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
    }

    [Fact]
    public void RefusesAVersionBelowAReleaseThatOnlyTheRemoteHasTagged()
    {
        fixture.Git.Run("tag", "v1.3.0", "HEAD~1");
        fixture.Git.Run("push", "--quiet", "origin", "v1.3.0");
        fixture.Git.Run("tag", "--delete", "v1.3.0");

        Assert.StartsWith("The version 1.2.3 must be higher than 1.3.0, which v1.3.0 released", fixture.Fails(ReleaseMode.Prepare).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RerunsAReleaseBelowAReleaseInItsHistory()
    {
        var prepared = fixture.Run(ReleaseMode.Prepare);
        fixture.Git.Run("tag", "v2.0.0", "v1.2.3~1");

        Assert.Equal(prepared.Commit, fixture.Run().Commit);
    }

    [Fact]
    public void RefusesANewVersionInAShallowClone()
    {
        var shallow = Path.Combine(fixture.Git.Temporary, "shallow");
        fixture.Git.Runner.Check(["git", "clone", "--quiet", "--depth", "1", $"file://{fixture.Git.Remote.Replace('\\', '/')}", shallow], fixture.Git.Temporary);
        var options = fixture.Options() with { Root = shallow };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Prepare));

        Assert.StartsWith("The clone is shallow", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleasesAnOlderLineThanAnotherBranch()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "next");
        fixture.Commit("Widget/Next.cs", "// next");
        fixture.Git.Run("tag", "v2.0.0");
        fixture.Git.Run("switch", "--quiet", "master");

        // Floating tags and other tags are not releases.
        fixture.Git.Run("tag", "v9", "HEAD");
        fixture.Git.Run("tag", "9.9.9", "HEAD");

        Assert.Equal("v1.2.3", fixture.Run(ReleaseMode.Prepare).Tag);
    }

    [Fact]
    public void BuildsWithTheSourceDateOfTheCommitTheReleaseStartedFrom()
    {
        var date = new Dictionary<string, string?> { ["GIT_COMMITTER_DATE"] = "2026-01-02T03:04:05Z" };
        fixture.Runner.Check(["git", "commit", "--quiet", "--allow-empty", "-m", "The source."], fixture.Git.Path, date);
        fixture.Git.Git.Push("origin", "master");
        var expected = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var log = Path.Combine(fixture.Git.Temporary, "epoch.txt");
        IReadOnlyList<string> record = ["git", "-c", $"alias.record=!f() {{ echo \"$SOURCE_DATE_EPOCH\" >> '{log.Replace('\\', '/')}'; }}; f", "record"];

        fixture.Run(config: new Configuration { Validation = [record] });

        // A rerun starts at the release commit, and builds with the same time.
        fixture.Git.Run("checkout", "--quiet", "-B", "master", "v1.2.3");
        fixture.Git.Run("push", "--quiet", "--force", "origin", "master");
        fixture.Run(config: new Configuration { Validation = [record] });

        Assert.Equal([expected, expected], File.ReadAllLines(log));
    }
}
