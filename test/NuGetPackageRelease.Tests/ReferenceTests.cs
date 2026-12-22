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

        Assert.True(reference.Apply(fixture.Git.Path, ReleaseVersion.Parse("2.0.0"), "version-references"));
        Assert.Equal("a = \"2.0.0\"\r\nb = \"2.0.0\"\nc\r\n", File.ReadAllText(path));
        Assert.False(reference.Apply(fixture.Git.Path, ReleaseVersion.Parse("2.0.0"), "version-references"));
    }

    [Fact]
    public void KeepsTheByteOrderMark()
    {
        var path = Path.Combine(fixture.Git.Path, "Widget/Constants.cs");
        File.WriteAllText(path, "V = \"1.0.0\"; // é\n", new System.Text.UTF8Encoding(true));

        new Reference("Widget/Constants.cs", "V = \"([^\"]+)\"").Apply(fixture.Git.Path, ReleaseVersion.Parse("2.0.0"), "version-references");

        Assert.Equal([0xEF, 0xBB, 0xBF, .. "V = \"2.0.0\"; // é\n"u8.ToArray()], File.ReadAllBytes(path));
    }

    [Fact]
    public void ReplacesAGroupInALookaround()
    {
        var path = fixture.Write("notes.txt", "--version 1.0.0 and v1x\n");

        new Reference("notes.txt", @"--version (?=(\d+\.\d+\.\d+))").Apply(fixture.Git.Path, ReleaseVersion.Parse("2.0.0"), "release-references");
        new Reference("notes.txt", @"(?<=v(\d+))x").Apply(fixture.Git.Path, ReleaseVersion.Parse("3.0.0"), "release-references");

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

        new Reference("notes.txt", "^version: (.+)$").Apply(fixture.Git.Path, ReleaseVersion.Parse("2.0.0"), "release-references");

        Assert.Equal("version: 2.0.0\nother version: 1.0.0\n", File.ReadAllText(path));
    }

    [Fact]
    public void RejectsAMatchWithoutAVersion()
    {
        fixture.Write("notes.txt", "version 1.0.0\nversion\n");

        var error = Assert.Throws<ReleaseException>(() => new Reference("notes.txt", "version( [0-9.]+)?").Apply(fixture.Git.Path, ReleaseVersion.Parse("2.0.0"), "release-references"));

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
}
