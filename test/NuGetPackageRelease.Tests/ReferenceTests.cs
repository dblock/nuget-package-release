namespace NuGetPackageRelease.Tests;

/// <summary>
/// Version and release references in other files.
/// </summary>
public sealed class ReferenceTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void SetsTheVersionInTheReleaseCommitAndTheNextVersionInTheDevelopmentCommit()
    {
        fixture.Commit("Widget/Constants.cs", "namespace Example;\r\n\r\npublic static class Constants\r\n{\r\n    public const string Version = \"1.2.3\";\r\n}\r\n");
        fixture.Commit("README.md", "# Widget\n\n    dotnet add package Example.Widget --version 1.2.2\n\nOr `--version 1.2.2`, and --version 1.2.2 --version 1.2.2.\n");
        var config = new Configuration
        {
            Validation = [],
            VersionReferences = [new("Widget/Constants.cs", "const string Version = \"([^\"]+)\"")],
            ReleaseReferences = [new("README.md", @"--version (\d+\.\d+\.\d+)")],
        };

        var result = fixture.Run(config: config);

        Assert.Contains("    public const string Version = \"1.2.3\";", fixture.Remote("v1.2.3", "Widget/Constants.cs"), StringComparison.Ordinal);
        Assert.Contains("    public const string Version = \"1.2.4\";\r\n}\r\n", File.ReadAllText(Path.Combine(fixture.Git.Path, "Widget/Constants.cs")), StringComparison.Ordinal);
        Assert.Equal("# Widget\n\n    dotnet add package Example.Widget --version 1.2.3\n\nOr `--version 1.2.3`, and --version 1.2.3 --version 1.2.3.", fixture.Remote("v1.2.3", "README.md"));
        Assert.Contains("const string Version = \"1.2.4\";", fixture.Remote("master", "Widget/Constants.cs"), StringComparison.Ordinal);
        Assert.Contains("--version 1.2.3", fixture.Remote("master", "README.md"), StringComparison.Ordinal);
        Assert.Equal(ReleaseVersion.Parse("1.2.4"), result.NextVersion);
    }

    [Fact]
    public void KeepsLineEndings()
    {
        var path = fixture.Write("Widget/Constants.cs", "a = \"1.0.0\"\r\nb = \"1.0.0\"\nc\r\n");
        var reference = new Reference("Widget/Constants.cs", "= \"([^\"]+)\"");

        Assert.True(reference.Apply(fixture.Git.Git, ReleaseVersion.Parse("2.0.0"), "version-references"));
        Assert.Equal("a = \"2.0.0\"\r\nb = \"2.0.0\"\nc\r\n", File.ReadAllText(path));
        Assert.False(reference.Apply(fixture.Git.Git, ReleaseVersion.Parse("2.0.0"), "version-references"));
    }

    [Fact]
    public void KeepsTheByteOrderMark()
    {
        var path = Path.Combine(fixture.Git.Path, "Widget/Constants.cs");
        File.WriteAllText(path, "V = \"1.0.0\"; // é\n", new System.Text.UTF8Encoding(true));

        new Reference("Widget/Constants.cs", "V = \"([^\"]+)\"").Apply(fixture.Git.Git, ReleaseVersion.Parse("2.0.0"), "version-references");

        Assert.Equal([0xEF, 0xBB, 0xBF, .. "V = \"2.0.0\"; // é\n"u8.ToArray()], File.ReadAllBytes(path));
    }

    [Fact]
    public void ReplacesAGroupInALookaround()
    {
        var path = fixture.Write("notes.txt", "--version 1.0.0 and v1x\n");

        new Reference("notes.txt", @"--version (?=(\d+\.\d+\.\d+))").Apply(fixture.Git.Git, ReleaseVersion.Parse("2.0.0"), "release-references");
        new Reference("notes.txt", @"(?<=v(\d+))x").Apply(fixture.Git.Git, ReleaseVersion.Parse("3.0.0"), "release-references");

        Assert.Equal("--version 2.0.0 and v3.0.0x\n", File.ReadAllText(path));
    }

    [Fact]
    public void RestoresTheReferencesWhenValidationFails()
    {
        fixture.Commit("Widget/Constants.cs", "const string Version = \"1.2.2\";\n");
        fixture.Commit("README.md", "--version 1.2.2\n");
        var config = new Configuration
        {
            Validation = [["git", "no-such-command"]],
            VersionReferences = [new("Widget/Constants.cs", "const string Version = \"([^\"]+)\"")],
            ReleaseReferences = [new("README.md", @"--version (\d+\.\d+\.\d+)")],
        };

        fixture.Fails(config: config);

        Assert.Equal("const string Version = \"1.2.2\";\n", fixture.Read("Widget/Constants.cs"));
        Assert.Equal("--version 1.2.2\n", fixture.Read("README.md"));
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void NamesTheSettingForAnInvalidReferenceBuiltInCode()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [], VersionReferences = [new("README.md", "(a)(b)")] });

        Assert.Equal("version-references pattern (a)(b) must have exactly one capture group, which holds the version.", error.Message);
    }

    [Fact]
    public void KeepsVersionReferencesWithoutANextVersion()
    {
        fixture.Commit("notes.txt", "Version=1.2.2\n");

        fixture.Run(config: new Configuration { Validation = [], NextVersion = NextVersion.Disabled, VersionReferences = [new("notes.txt", "Version=(.+)")] });

        Assert.Equal("Version=1.2.3", fixture.Remote("master", "notes.txt"));
    }

    [Fact]
    public void ChecksReferencesOnARerun()
    {
        fixture.Commit("notes.txt", "Version=1.2.2\n");
        fixture.Run(ReleaseMode.Prepare, new Configuration { Validation = [], VersionReferences = [new("notes.txt", "Version=(.+)")] });

        var error = fixture.Fails(config: new Configuration { Validation = [], VersionReferences = [new("notes.txt", "Version: (.+)")] });

        Assert.Equal("The version-references pattern Version: (.+) matches nothing in notes.txt.", error.Message);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void MatchesEachLineOnItsOwn()
    {
        var path = fixture.Write("notes.txt", "version: 1.0.0\nother version: 1.0.0\n");

        new Reference("notes.txt", "^version: (.+)$").Apply(fixture.Git.Git, ReleaseVersion.Parse("2.0.0"), "release-references");

        Assert.Equal("version: 2.0.0\nother version: 1.0.0\n", File.ReadAllText(path));
    }

    [Fact]
    public void RejectsAMatchWithoutAVersion()
    {
        fixture.Write("notes.txt", "version 1.0.0\nversion\n");

        var error = Assert.Throws<ReleaseException>(() => new Reference("notes.txt", "version( [0-9.]+)?").Apply(fixture.Git.Git, ReleaseVersion.Parse("2.0.0"), "release-references"));

        Assert.Equal("The release-references pattern version( [0-9.]+)? matched \"version\" in notes.txt without capturing a version.", error.Message);
    }

    [Fact]
    public void StopsBeforeAnyChangeWhenAPatternMatchesNothing()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [], ReleaseReferences = [new("README.md", "--version ([0-9.]+)")] });

        Assert.Equal("The release-references pattern --version ([0-9.]+) matches nothing in README.md.", error.Message);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void StopsWhenAFileIsMissing()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [], VersionReferences = [new("Widget/Missing.cs", "\"(.+)\"")] });

        Assert.Equal("The version-references file Widget/Missing.cs does not exist.", error.Message);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void ReportsAPatternThatMatchesNothingInAPreflight()
    {
        var options = fixture.Options(new Configuration { Validation = [], VersionReferences = [new("README.md", "Version=\"(.+)\"")] });

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options with { Rulesets = options.Host }).Preflight());

        Assert.Contains("The version-references pattern Version=\"(.+)\" matches nothing in README.md.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetsEveryFileOfAGlob()
    {
        fixture.Commit("samples/a/pin.txt", "Version=1.2.2\r\nname\n");
        fixture.Commit("samples/b/c/pin.txt", "Version=1.2.2\n");
        fixture.Commit("samples/é/pin.txt", "none\n");
        fixture.Commit("docs/a.md", "--version 1.2.2\n");
        fixture.Commit("docs/b.md", "--version 1.2.2 --version 1.2.1\n");
        fixture.Commit("docs/nested/c.md", "--version 1.2.2\n");
        var config = new Configuration
        {
            Validation = [],
            VersionReferences = [new("samples/**/pin.txt", "^Version=(.+)$")],
            ReleaseReferences = [new("docs/*.md", @"--version (\d+\.\d+\.\d+)")],
        };

        fixture.Run(config: config);

        Assert.Equal("Version=1.2.3\nname", fixture.Remote("v1.2.3", "samples/a/pin.txt"));
        Assert.Equal("Version=1.2.3", fixture.Remote("v1.2.3", "samples/b/c/pin.txt"));
        Assert.Equal("--version 1.2.3", fixture.Remote("v1.2.3", "docs/a.md"));
        Assert.Equal("--version 1.2.3 --version 1.2.3", fixture.Remote("v1.2.3", "docs/b.md"));
        Assert.Equal("--version 1.2.2", fixture.Remote("v1.2.3", "docs/nested/c.md"));
        Assert.Equal("Version=1.2.4\r\nname\n", File.ReadAllText(Path.Combine(fixture.Git.Path, "samples/a/pin.txt")));
        Assert.Equal("--version 1.2.3\n", fixture.Read("docs/a.md"));
        Assert.Equal(
            [
                "The version-references glob samples/**/pin.txt sets 1.2.3 in samples/a/pin.txt, samples/b/c/pin.txt.",
                "The version-references glob samples/**/pin.txt skips files that the pattern does not match: samples/é/pin.txt.",
                "The release-references glob docs/*.md sets 1.2.3 in docs/a.md, docs/b.md.",
                "The version-references glob samples/**/pin.txt sets 1.2.4 in samples/a/pin.txt, samples/b/c/pin.txt.",
                "The version-references glob samples/**/pin.txt skips files that the pattern does not match: samples/é/pin.txt.",
            ],
            fixture.Progress.Where(line => line.Contains(" glob ", StringComparison.Ordinal)));
    }

    [Fact]
    public void NamesTheFilesOfAGlobInAPreflight()
    {
        fixture.Commit("docs/a.md", "--version 1.2.2\n");
        fixture.Commit("docs/b.md", "none\n");

        Preflight(new Configuration { Validation = [], ReleaseReferences = [new("docs/*.md", "--version ([0-9.]+)")] });

        Assert.Contains("The release-references glob docs/*.md sets 1.2.3 in docs/a.md.", fixture.Progress);
        Assert.Contains("The release-references glob docs/*.md skips files that the pattern does not match: docs/b.md.", fixture.Progress);
        Assert.Equal("--version 1.2.2\n", fixture.Read("docs/a.md"));
    }

    [Fact]
    public void NamesOnlyVersionReferencesInAPreflightOfAChannel()
    {
        fixture.Commit("docs/a.md", "--version 1.2.2\n");
        var config = new Configuration
        {
            Validation = [],
            Channels = new Dictionary<string, Channel> { ["next"] = new() },
            VersionReferences = [new("docs/*.md", "--version ([0-9.]+)")],
            ReleaseReferences = [new("docs/*.md", "--version ([0-9.]+)")],
        };
        var options = fixture.Options(config);

        new ReleaseEngine(options with { Rulesets = options.Host, PrereleaseChannel = "next" }).Preflight();

        Assert.Equal(["The version-references glob docs/*.md sets 1.2.3-next.1 in docs/a.md."], fixture.Progress.Where(line => line.Contains(" glob ", StringComparison.Ordinal)));
    }

    [Fact]
    public void SkipsFilesThatAreNotUtf8()
    {
        fixture.Write("pins/a.txt", "Version=1.0.0\n");
        byte[] latin = [.. "Version=1.0.0 "u8, 0xE9];
        File.WriteAllBytes(Path.Combine(fixture.Git.Path, "pins/b.txt"), latin);
        File.WriteAllText(Path.Combine(fixture.Git.Path, "pins/c.txt"), "Version=1.0.0\n", new System.Text.UTF8Encoding(true));
        fixture.Git.Run("add", "--all");

        Assert.True(Apply("pins/*", "^Version=([0-9.]+)"));

        Assert.Equal(latin, File.ReadAllBytes(Path.Combine(fixture.Git.Path, "pins/b.txt")));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "Version=2.0.0\n"u8], File.ReadAllBytes(Path.Combine(fixture.Git.Path, "pins/c.txt")));
        Assert.Equal(["The version-references glob pins/* sets 2.0.0 in pins/a.txt, pins/c.txt.", "The version-references glob pins/* skips files that are not UTF-8 text: pins/b.txt."], fixture.Progress);
        Assert.False(Apply("pins/*", "^Version=([0-9.]+)"));
    }

    [Fact]
    public void MatchesOnlyTrackedFilesWithAGlob()
    {
        fixture.Commit("pins/a.txt", "Version=1.0.0\n");
        fixture.Write("pins/b.txt", "Version=1.0.0\n");

        Apply("pins/*.txt", "Version=(.+)");

        Assert.Equal("Version=2.0.0\n", fixture.Read("pins/a.txt"));
        Assert.Equal("Version=1.0.0\n", fixture.Read("pins/b.txt"));
        Assert.Equal("The version-references glob pins/b* matches no file that Git tracks.", Refuses("pins/b*", "Version=(.+)"));
    }

    [Fact]
    public void SkipsAFileThatAHookDeletesBeforeNext()
    {
        fixture.Commit("pins/a.txt", "Version=1.2.2\n");
        fixture.Commit("pins/b.txt", "Version=1.2.2\n");
        var hooks = new LifecycleHooks().Before(ReleaseStep.Next, _ => File.Delete(Path.Combine(fixture.Git.Path, "pins/b.txt")));

        fixture.Run(config: new Configuration { Validation = [], VersionReferences = [new("pins/*.txt", "Version=(.+)")] }, hooks: hooks);

        Assert.Equal("Version=1.2.3", fixture.Remote("v1.2.3", "pins/b.txt"));
        Assert.Equal("Version=1.2.4", fixture.Remote("master", "pins/a.txt"));
        Assert.False(File.Exists(Path.Combine(fixture.Git.Path, "pins/b.txt")));
        Assert.Contains("The version-references glob pins/*.txt sets 1.2.4 in pins/a.txt.", fixture.Progress);
    }

    [Fact]
    public void SkipsAFileThatAHookDeletesBeforeTheReleaseReferences()
    {
        fixture.Commit("docs/a.md", "--version 1.2.2\n");
        fixture.Commit("docs/b.md", "--version 1.2.2\n");
        var hooks = new LifecycleHooks().Before(ReleaseStep.Prepare, _ => File.Delete(Path.Combine(fixture.Git.Path, "docs/b.md")));

        fixture.Run(config: new Configuration { Validation = [], ReleaseReferences = [new("docs/*.md", "--version ([0-9.]+)")] }, hooks: hooks);

        Assert.Equal("--version 1.2.3", fixture.Remote("v1.2.3", "docs/a.md"));
        Assert.Contains("The release-references glob docs/*.md sets 1.2.3 in docs/a.md.", fixture.Progress);
    }

    [Fact]
    public void MatchesAFileThatAHookAddsToGit()
    {
        fixture.Commit("docs/a.md", "--version 1.2.2\n");
        var hooks = new LifecycleHooks().Before(ReleaseStep.Prepare, _ =>
        {
            fixture.Write("docs/b.md", "--version 1.2.2\n");
            fixture.Write("docs/c.md", "--version 1.2.2\n");
            fixture.Git.Run("add", "docs/b.md");
        });

        fixture.Run(config: new Configuration { Validation = [], ReleaseReferences = [new("docs/*.md", "--version ([0-9.]+)")] }, hooks: hooks);

        Assert.Equal("--version 1.2.3", fixture.Remote("v1.2.3", "docs/b.md"));
        Assert.Equal("--version 1.2.2", fixture.Remote("v1.2.3", "docs/c.md"));
    }

    [Fact]
    public void StopsWhenEveryFileOfAGlobIsDeleted()
    {
        fixture.Commit("pins/a.txt", "Version=1.0.0\n");
        File.Delete(Path.Combine(fixture.Git.Path, "pins/a.txt"));

        Assert.Equal("The version-references glob pins/* matches no file that Git tracks.", Refuses("pins/*", "Version=(.+)"));
    }

    [Fact]
    public void StopsWhenASparseCheckoutLeavesOutAFileOfAGlob()
    {
        fixture.Commit("pins/a.txt", "Version=1.0.0\n");
        fixture.Commit("sparse/b.txt", "Version=1.0.0\n");
        fixture.Git.Run("sparse-checkout", "set", "pins");

        Assert.False(File.Exists(Path.Combine(fixture.Git.Path, "sparse/b.txt")));
        Assert.Equal("The version-references file sparse/b.txt does not exist.", Refuses("**/*.txt", "Version=(.+)"));
        Assert.Equal("Version=1.0.0\n", fixture.Read("pins/a.txt"));
    }

    [Theory]
    [InlineData("missing/*.txt", "The version-references glob missing/*.txt matches no file that Git tracks.")]
    [InlineData("*.cs", "The version-references glob *.cs matches no file that Git tracks.")]
    [InlineData("widget/*.cs", "The version-references glob widget/*.cs matches no file that Git tracks.")]
    [InlineData("**/*.cs", "The version-references pattern Version=(.+) matches nothing in any file of the glob **/*.cs.")]
    [InlineData("Widget/**.cs", "version-references \"Widget/**.cs\" may use ** only as a whole path segment.")]
    [InlineData("Widget/[a.cs", "version-references \"Widget/[a.cs\" has a [ without a matching ].")]
    [InlineData("Widget/{a,b.cs", "version-references \"Widget/{a,b.cs\" has unbalanced or nested braces.")]
    [InlineData("../*.cs", "The version-references glob ../*.cs must be a relative path inside the repository with forward slashes, without . or .. segments.")]
    [InlineData("./*.cs", "The version-references glob ./*.cs must be a relative path inside the repository with forward slashes, without . or .. segments.")]
    [InlineData("/no-such-directory/*.cs", "The version-references glob /no-such-directory/*.cs must be a relative path inside the repository with forward slashes, without . or .. segments.")]
    [InlineData("Widget\\*.cs", "The version-references glob Widget\\*.cs must be a relative path inside the repository with forward slashes, without . or .. segments.")]
    public void StopsBeforeAnyChangeWhenAGlobSetsNothing(string glob, string message)
    {
        var error = fixture.Fails(config: new Configuration { Validation = [], VersionReferences = [new(glob, "Version=(.+)")] });

        Assert.Equal(message, error.Message);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void ChecksEveryFileOfAGlobBeforeTheFirstWrite()
    {
        fixture.Commit("pins/a.txt", "version 1.0.0\n");
        fixture.Commit("pins/b.txt", "version\n");

        Assert.Equal("The version-references pattern version( [0-9.]+)? matched \"version\" in pins/b.txt without capturing a version.", Refuses("pins/*.txt", "version( [0-9.]+)?"));
        Assert.Equal("version 1.0.0\n", fixture.Read("pins/a.txt"));
    }

    [Theory]
    [InlineData("pins/a.txt")]
    [InlineData("no-such-file")]
    [InlineData("pins")]
    public void RefusesASymbolicLinkThatAGlobMatches(string target)
    {
        fixture.Write("pins/a.txt", "Version=1.0.0\n");
        try
        {
            File.CreateSymbolicLink(Path.Combine(fixture.Git.Path, "pins", "link"), Path.Combine(fixture.Git.Path, target));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not allow creating symbolic links.");
        }

        fixture.Git.Run("add", "--all");

        Assert.Equal("version-references must not pass through a symbolic link, but \"pins/link\" does.", Refuses("pins/*", "Version=(.+)"));
        Assert.Equal("Version=1.0.0\n", fixture.Read("pins/a.txt"));
    }

    [Fact]
    public void LeavesSubmodulesOutOfAGlob()
    {
        fixture.Commit("pins/a", "Version=1.0.0\n");
        fixture.Git.Run("update-index", "--add", "--cacheinfo", $"160000,{fixture.Git.Git.Commit("HEAD")},pins/module");
        Directory.CreateDirectory(Path.Combine(fixture.Git.Path, "pins", "module"));

        Apply("pins/*", "Version=(.+)");

        Assert.Equal(["The version-references glob pins/* sets 2.0.0 in pins/a."], fixture.Progress);
    }

    [Fact]
    public void ReadsAnExistingNameWithGlobCharactersLiterally()
    {
        fixture.Commit("pages/[id].md", "Version=1.0.0\n");
        fixture.Commit("pages/i.md", "Version=1.0.0\n");

        Apply("pages/[id].md", "Version=(.+)");

        Assert.Equal("Version=2.0.0\n", fixture.Read("pages/[id].md"));
        Assert.Equal("Version=1.0.0\n", fixture.Read("pages/i.md"));
        Assert.Empty(fixture.Progress);
    }

    [Theory]
    [InlineData("1.2.2", ".github/workflows/publish.yml", "The release-references file .github/workflows/publish.yml is a workflow, which the token of a workflow cannot push. Remove the reference.")]
    [InlineData("1.2.3", ".github/workflows/publish.yml", "The release-references file .github/workflows/publish.yml is a workflow, which the token of a workflow cannot push. Remove the reference.")]
    [InlineData("1.2.3", "./.github//workflows/publish.yml", "The release-references file ./.github//workflows/publish.yml is a workflow, which the token of a workflow cannot push. Remove the reference.")]
    [InlineData("1.2.2", "**/*.yml", "The release-references glob **/*.yml sets a version in .github/workflows/publish.yml, which the token of a workflow cannot push. Use a glob that does not match it.")]
    [InlineData("1.2.3", "**/*.yml", "The release-references glob **/*.yml sets a version in .github/workflows/publish.yml, which the token of a workflow cannot push. Use a glob that does not match it.")]
    public void RefusesAVersionInAWorkflow(string version, string file, string message)
    {
        fixture.Commit(".github/workflows/publish.yml", $"# widget {version}\n");
        fixture.Commit("a.yml", "# widget 1.2.2\n");
        var config = new Configuration { Validation = [], ReleaseReferences = [new(file, "widget (.+)")] };

        Assert.Equal(message, fixture.Fails(config: config).Message);
        Assert.Contains(message, Assert.Throws<ReleaseException>(() => Preflight(config)).Message, StringComparison.Ordinal);
        Assert.Equal("# widget 1.2.2\n", fixture.Read("a.yml"));
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Feed.Packages);
    }

    [Theory]
    [InlineData(".GitHub/Workflows/publish.yml")]
    [InlineData("**/*.yml")]
    public void RefusesAVersionInAWorkflowInAnyCase(string file)
    {
        fixture.Commit(".GitHub/Workflows/publish.yml", "# widget 1.2.2\n");
        var config = new Configuration { Validation = [], ReleaseReferences = [new(file, "widget (.+)")] };

        Assert.Contains(".GitHub/Workflows/publish.yml", fixture.Fails(config: config).Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Theory]
    [InlineData(".github/workflows/publish.yml")]
    [InlineData("**/*.yml")]
    public void AllowsAReleaseReferenceInAWorkflowInAChannel(string file)
    {
        fixture.Commit(".github/workflows/publish.yml", "# widget 1.2.2\n");
        var config = new Configuration { Validation = [], Channels = new Dictionary<string, Channel> { ["next"] = new() }, ReleaseReferences = [new(file, "widget (.+)")] };
        var options = fixture.Options(config) with { PrereleaseChannel = "next" };

        var applied = options with { Config = config with { ReleaseReferences = [], VersionReferences = config.ReleaseReferences }, Rulesets = options.Host };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(applied).Preflight());
        new ReleaseEngine(options with { Rulesets = options.Host }).Preflight();
        new ReleaseEngine(options).Run(ReleaseMode.Release);

        Assert.Contains("which the token of a workflow cannot push", error.Message, StringComparison.Ordinal);
        Assert.Equal("# widget 1.2.2", fixture.Remote("v1.2.3-next.1", ".github/workflows/publish.yml"));
    }

    [Fact]
    public void RefusesAReleaseReferenceInAWorkflowInAPrereleaseVersion()
    {
        fixture.Commit(".github/workflows/publish.yml", "# widget 1.2.2\n");
        var options = fixture.Options(new Configuration { Validation = [], ReleaseReferences = [new(".github/workflows/publish.yml", "widget (.+)")] });

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options with { Version = ReleaseVersion.Parse("1.2.3-rc.1") }).Run(ReleaseMode.Release));

        Assert.Contains("which the token of a workflow cannot push", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void SkipsAWorkflowWithoutAVersion()
    {
        fixture.Commit(".github/workflows/publish.yml", "name: Publish\n");
        fixture.Commit(".github/dependabot.yml", "# widget 1.2.2\n");

        fixture.Run(config: new Configuration { Validation = [], ReleaseReferences = [new("**/*.yml", "widget (.+)")] });

        Assert.Equal("# widget 1.2.3", fixture.Remote("v1.2.3", ".github/dependabot.yml"));
        Assert.Contains("The release-references glob **/*.yml skips files that the pattern does not match: .github/workflows/publish.yml.", fixture.Progress);
    }

    [Fact]
    public void ReleasesWithAGlobInTheConfigurationFile()
    {
        fixture.Commit("docs/a.md", "--version 1.2.2\n");
        fixture.Commit("npr.json", """{ "validation": [], "release-references": [{ "file": "docs/**", "pattern": "--version ([0-9.]+)" }] }""");

        var (code, _, error) = fixture.Cli("release");

        Assert.True(code == 0, error);
        Assert.Contains("The release-references glob docs/** sets 1.2.3 in docs/a.md.", error, StringComparison.Ordinal);
        Assert.Equal("--version 1.2.3", fixture.Remote("v1.2.3", "docs/a.md"));
    }

    [Fact]
    public void ReadsReferences()
    {
        var config = Configuration.Parse("""{"version-references": [{"file": "a.cs", "pattern": "V = \"(.+)\""}], "release-references": [{"pattern": "x (\\d+)", "file": "README.md"}]}""");

        Assert.Equal([new Reference("a.cs", "V = \"(.+)\"")], config.VersionReferences);
        Assert.Equal([new Reference("README.md", "x (\\d+)")], config.ReleaseReferences);
    }

    [Theory]
    [InlineData("""{"version-references": []}""", "npr.json setting \"version-references\" must be a non-empty array of references, such as [{\"file\": \"README.md\", \"pattern\": \"--version (\\\\d+\\\\.\\\\d+\\\\.\\\\d+)\"}].")]
    [InlineData("""{"version-references": ["a.cs"]}""", "npr.json setting \"version-references\" item 1 must be an object with \"file\" and \"pattern\".")]
    [InlineData("""{"version-references": [{"file": "a.cs"}]}""", "npr.json setting \"version-references\" item 1 must have \"file\" and \"pattern\".")]
    [InlineData("""{"release-references": [{"file": "a.cs", "pattern": "(.)", "flags": "i"}]}""", "npr.json setting \"release-references\" item 1 has an unknown or repeated key \"flags\".")]
    [InlineData("""{"release-references": [{"file": "a.cs", "file": "b.cs", "pattern": "(.)"}]}""", "npr.json setting \"release-references\" item 1 has an unknown or repeated key \"file\".")]
    [InlineData("""{"release-references": [{"file": "", "pattern": "(.)"}]}""", "npr.json setting \"release-references\" item 1 \"file\" must be a non-empty string.")]
    [InlineData("""{"release-references": [{"file": "a.cs", "pattern": "version"}]}""", "npr.json setting \"release-references\" item 1 pattern version must have exactly one capture group, which holds the version.")]
    [InlineData("""{"release-references": [{"file": "a.cs", "pattern": "(a)(b)"}]}""", "npr.json setting \"release-references\" item 1 pattern (a)(b) must have exactly one capture group, which holds the version.")]
    public void RejectsInvalidReferences(string json, string message) =>
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Configuration.Parse(json)).Message);

    [Fact]
    public void RejectsAnInvalidPattern() =>
        Assert.StartsWith("npr.json setting \"release-references\" item 1 has an invalid pattern ((: ", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{"release-references": [{"file": "a.cs", "pattern": "(("}]}""")).Message, StringComparison.Ordinal);

    public void Dispose() => fixture.Dispose();

    private bool Apply(string file, string pattern) => new Reference(file, pattern).Apply(fixture.Git.Git, ReleaseVersion.Parse("2.0.0"), "version-references", fixture.Progress.Add);

    private string Refuses(string file, string pattern) => Assert.Throws<ReleaseException>(() => Apply(file, pattern)).Message;

    private void Preflight(Configuration config)
    {
        var options = fixture.Options(config);
        new ReleaseEngine(options with { Rulesets = options.Host }).Preflight();
    }
}
