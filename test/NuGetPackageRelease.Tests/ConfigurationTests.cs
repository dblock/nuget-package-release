namespace NuGetPackageRelease.Tests;

public class ConfigurationTests
{
    [Fact]
    public void DefaultsWithoutAFile()
    {
        using var directory = new TemporaryDirectory();
        var config = Configuration.Load(directory.Path);
        Assert.Null(config.VersionFile);
        Assert.Equal("origin", config.Remote);
        Assert.Equal("UTC", config.Timezone);
        Assert.Equal("CHANGELOG.md", config.Changelog);
        Assert.Equal(ChangelogFormat.Automatic, config.ChangelogFormat);
        Assert.Null(config.Placeholder);
        Assert.Equal(NextVersion.Patch, config.NextVersion);
        Assert.Equal(["dotnet", "test", "--configuration", "Release"], Assert.Single(config.Validation));
        Assert.Equal(["dotnet", "pack", "--configuration", "Release"], config.Pack);
        Assert.Null(config.Runner);
        Assert.Null(config.PackageCommand);
        Assert.Null(config.ArtifactCheckCommand);
        Assert.Empty(config.Assets);
        Assert.Equal([Destination.NuGet, Destination.GitHub], config.Destinations);
        Assert.Null(config.DefaultBranch);
        Assert.Null(config.Branches);
        Assert.Null(config.GitHubRepository);
        Assert.Equal(6, config.VerificationAttempts);
        Assert.Equal(5, config.VerificationDelaySeconds);
    }

    [Fact]
    public void ReadsEverySetting()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("npr.json", """
            {
              "version-file": "build/Version.props",
              "remote": "upstream",
              "timezone": "America/New_York",
              "changelog": "docs/CHANGES.md",
              "changelog-format": "intridea",
              "placeholder": "* Your change.",
              "next-version": "2.0.0",
              "validation": [["dotnet", "build"], ["dotnet", "test"]],
              "pack": ["dotnet", "pack", "Widget.slnx"],
              "runner": ["dotnet", "run", "--project", "build/Release", "--"],
              "destinations": ["nuget"],
              "default-branch": "main",
              "branches": ["main", "1-2-stable"],
              "github-repository": "example/widget",
              "verification-attempts": 60,
              "verification-delay-seconds": 0
            }
            """);
        var config = Configuration.Load(directory.Path);
        Assert.Equal("build/Version.props", config.VersionFile);
        Assert.Equal("upstream", config.Remote);
        Assert.Equal("America/New_York", config.Timezone);
        Assert.Equal("docs/CHANGES.md", config.Changelog);
        Assert.Equal(ChangelogFormat.Intridea, config.ChangelogFormat);
        Assert.Equal("* Your change.", config.Placeholder);
        Assert.Equal(new NextVersion(NextVersionKind.Explicit, ReleaseVersion.Parse("2.0.0")), config.NextVersion);
        Assert.Equal(2, config.Validation.Count);
        Assert.Equal(["dotnet", "pack", "Widget.slnx"], config.Pack);
        Assert.Equal(["dotnet", "run", "--project", "build/Release", "--"], config.Runner);
        Assert.Equal([Destination.NuGet], config.Destinations);
        Assert.False(config.ReleasesOnGitHub);
        Assert.Equal("main", config.DefaultBranch);
        Assert.Equal(["main", "1-2-stable"], config.Branches);
        Assert.Equal("example/widget", config.GitHubRepository);
        Assert.Equal(60, config.VerificationAttempts);
        Assert.Equal(0, config.VerificationDelaySeconds);
    }

    [Theory]
    [InlineData("automatic", ChangelogFormat.Automatic)]
    [InlineData("intridea", ChangelogFormat.Intridea)]
    [InlineData("keep-a-changelog", ChangelogFormat.KeepAChangelog)]
    [InlineData("disabled", ChangelogFormat.Disabled)]
    public void ReadsChangelogFormats(string value, ChangelogFormat format) =>
        Assert.Equal(format, Configuration.Parse($$"""{"changelog-format": "{{value}}"}""").ChangelogFormat);

    [Fact]
    public void ReadsTheWorkflow()
    {
        Assert.Equal(ReleaseWorkflow.Numeric, Configuration.Parse("{}").Workflow);
        Assert.Equal(ReleaseWorkflow.Numeric, Configuration.Parse("""{"workflow": "numeric"}""").Workflow);
        Assert.Equal(ReleaseWorkflow.Semantic, Configuration.Parse("""{"workflow": "semantic"}""").Workflow);
        Assert.Equal("npr.json setting \"workflow\" must be \"numeric\" or \"semantic\".", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{"workflow": "calendar"}""")).Message);
        Assert.Equal("npr.json sets \"branches\", which a semantic workflow does not support.", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{"workflow": "semantic", "branches": ["master"]}""")).Message);
    }

    [Fact]
    public void ReadsOtherValues()
    {
        Assert.Equal(NextVersion.Patch, Configuration.Parse("""{"next-version": "patch"}""").NextVersion);
        Assert.Equal(NextVersion.Disabled, Configuration.Parse("""{"next-version": "disabled"}""").NextVersion);
        Assert.True(Configuration.Parse("""{"destinations": ["github", "nuget"]}""").ReleasesOnGitHub);
        Assert.Equal(BranchUpdates.Push, Configuration.Parse("{}").BranchUpdates);
        Assert.Equal(BranchUpdates.Push, Configuration.Parse("""{"branch-updates": "push"}""").BranchUpdates);
        Assert.Equal(BranchUpdates.None, Configuration.Parse("""{"branch-updates": "none"}""").BranchUpdates);
        Assert.Equal(TagUpdates.Commit, Configuration.Parse("{}").TagUpdates);
        Assert.Equal(TagUpdates.Commit, Configuration.Parse("""{"tag-updates": "commit"}""").TagUpdates);
        var source = Configuration.Parse("""{"tag-updates": "none", "branch-updates": "none"}""");
        Assert.Equal(TagUpdates.None, source.TagUpdates);
        Assert.Equal("-p:Version={release-version}", source.Pack[^1]);
        Assert.Equal(NextVersion.Disabled, Configuration.Parse("""{"branch-updates": "none"}""").NextVersion);
        Assert.Equal(NextVersion.Disabled, Configuration.Parse("""{"branch-updates": "none", "next-version": "disabled"}""").NextVersion);
    }

    [Fact]
    public void ReadsReleaseAssets()
    {
        var config = Configuration.Parse("""{"package-command": ["dotnet", "publish"], "artifact-check-command": ["dotnet", "run", "--", "{artifact-directory}"], "assets": ["artifacts/assets/*.zip", "artifacts/SHA256SUMS"]}""");
        Assert.Equal(["dotnet", "publish"], config.PackageCommand);
        Assert.Equal(["dotnet", "run", "--", "{artifact-directory}"], config.ArtifactCheckCommand);
        Assert.Equal(["artifacts/assets/*.zip", "artifacts/SHA256SUMS"], config.Assets);
    }

    [Theory]
    [InlineData("""{"assets": "a.zip"}""", "npr.json setting \"assets\" must be a non-empty array of globs, such as [\"artifacts/assets/*.zip\"].")]
    [InlineData("""{"assets": []}""", "npr.json setting \"assets\" must be a non-empty array of globs, such as [\"artifacts/assets/*.zip\"].")]
    [InlineData("""{"assets": [1]}""", "npr.json setting \"assets\" must be a non-empty array of globs, such as [\"artifacts/assets/*.zip\"].")]
    [InlineData("""{"assets": [""]}""", "npr.json setting \"assets\" must be a non-empty array of globs, such as [\"artifacts/assets/*.zip\"].")]
    [InlineData("""{"assets": ["/tmp/a.zip"]}""", "npr.json setting \"assets\" must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"/tmp/a.zip\".")]
    [InlineData("""{"assets": ["../a.zip"]}""", "npr.json setting \"assets\" must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"../a.zip\".")]
    [InlineData("""{"assets": ["out/./a.zip"]}""", "npr.json setting \"assets\" must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"out/./a.zip\".")]
    [InlineData("""{"assets": ["out//a.zip"]}""", "npr.json setting \"assets\" must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"out//a.zip\".")]
    [InlineData("""{"assets": ["out\\a.zip"]}""", "npr.json setting \"assets\" must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"out\\a.zip\".")]
    [InlineData("""{"assets": ["C:/a.zip"]}""", "npr.json setting \"assets\" must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"C:/a.zip\".")]
    [InlineData("""{"assets": ["out/[a.zip"]}""", "npr.json setting \"assets\" \"out/[a.zip\" has a [ without a matching ].")]
    [InlineData("""{"package-command": "dotnet"}""", "npr.json setting \"package-command\" must be a non-empty array of non-empty strings, such as [\"dotnet\", \"test\"].")]
    [InlineData("""{"artifact-check-command": []}""", "npr.json setting \"artifact-check-command\" must be a non-empty array of non-empty strings, such as [\"dotnet\", \"test\"].")]
    [InlineData("""{"package-command": ["make"]}""", "npr.json sets \"package-command\" without \"assets\", an \"sbom\" path, or an \"sbom\" with \"include\".")]
    [InlineData("""{"artifact-check-command": ["make"]}""", "npr.json sets \"artifact-check-command\" without \"assets\", an \"sbom\" path, or an \"sbom\" with \"include\".")]
    [InlineData("""{"assets": ["a.zip"], "artifact-check-command": ["make"]}""", "npr.json sets \"assets\" without \"package-command\" or \"download\", which provide them.")]
    [InlineData("""{"assets": ["a.zip"], "package-command": ["make"]}""", "npr.json sets \"assets\" without \"artifact-check-command\", which checks them.")]
    [InlineData("""{"assets": ["a.zip"], "package-command": ["make"], "artifact-check-command": ["make"], "destinations": ["nuget"]}""", "npr.json sets \"assets\", which needs \"github\" in \"destinations\".")]
    public void RejectsInvalidReleaseAssets(string json, string message) =>
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Configuration.Parse(json)).Message);

    [Fact]
    public void ReadsTheSbomWithAndWithoutTheCommandsThatBuildIt()
    {
        var config = Configuration.Parse("""{"sbom": "artifacts/widget.spdx.json", "package-command": ["make", "sbom"], "artifact-check-command": ["make", "check"]}""");

        Assert.Equal("artifacts/widget.spdx.json", config.Sbom?.Path);
        Assert.Empty(config.Assets);
        Assert.Equal("widget.cdx.json", Configuration.Parse("""{"sbom": "widget.cdx.json"}""").Sbom?.Path);
        Assert.Null(Configuration.Parse("{}").Sbom);
    }

    [Theory]
    [InlineData("""{"sbom": {"generate": "cyclonedx"}}""")]
    [InlineData("""{"sbom": {"generate": "cyclonedx"}, "destinations": ["github"]}""")]
    [InlineData("""{"sbom": {"generate": "cyclonedx"}, "destinations": ["github"], "assets": ["out/*"], "package-command": ["make"], "artifact-check-command": ["make", "check"]}""")]
    public void ReadsAGeneratedSbom(string json)
    {
        var sbom = Configuration.Parse(json).Sbom!;

        Assert.Equal(SbomSource.Generate(SbomFormat.CycloneDx), sbom);
        Assert.Equal((SbomFormat.CycloneDx, null, "sbom.cdx.json"), (sbom.Format, sbom.Path, sbom.FileName));
    }

    [Fact]
    public void ReadsTheFilesThatAGeneratedSbomIncludes()
    {
        var config = Configuration.Parse("""{"sbom": {"include": ["out/*.cdx.json", "linked.cdx.json"], "generate": "cyclonedx"}, "package-command": ["make"]}""");

        Assert.Equal(["out/*.cdx.json", "linked.cdx.json"], config.Sbom!.Include);
        Assert.Equal((SbomFormat.CycloneDx, null), (config.Sbom.Format, config.Sbom.Path));
        Assert.Empty(SbomSource.FromPath("sbom.json").Include);
    }

    [Theory]
    [InlineData("""{"sbom": true}""", "npr.json setting \"sbom\" must be a path, such as \"artifacts/widget.spdx.json\", or { \"generate\": \"cyclonedx\" }.")]
    [InlineData("""{"sbom": ""}""", "npr.json setting \"sbom\" must be a path, such as \"artifacts/widget.spdx.json\", or { \"generate\": \"cyclonedx\" }.")]
    [InlineData("""{"sbom": {}}""", "npr.json setting \"sbom\" must be a path, such as \"artifacts/widget.spdx.json\", or { \"generate\": \"cyclonedx\" }.")]
    [InlineData("""{"sbom": {"generate": "spdx"}}""", "npr.json setting \"sbom\" must set \"generate\" to \"cyclonedx\", the only format that npr generates.")]
    [InlineData("""{"sbom": {"generate": true}}""", "npr.json setting \"sbom\" must set \"generate\" to \"cyclonedx\", the only format that npr generates.")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "path": "sbom.json"}}""", "npr.json setting \"sbom\" has an unknown setting \"path\".")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "generate": "cyclonedx"}}""", "npr.json setting \"sbom\" sets \"generate\" more than once.")]
    [InlineData("""{"sbom": {"include": ["a.json"]}}""", "npr.json setting \"sbom\" sets \"include\" without \"generate\": \"cyclonedx\".")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "include": "a.json"}}""", "npr.json setting \"sbom\" \"include\" must be a non-empty array of globs, such as [\"artifacts/portal.cdx.json\"].")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "include": []}}""", "npr.json setting \"sbom\" \"include\" must be a non-empty array of globs, such as [\"artifacts/portal.cdx.json\"].")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "include": ["../a.json"]}}""", "npr.json setting \"sbom\" \"include\" must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"../a.json\".")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "include": ["{a.json"]}}""", "npr.json setting \"sbom\" \"include\" \"{a.json\" has unbalanced or nested braces.")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "include": ["a.json", "a.json"]}}""", "npr.json setting \"sbom\" \"include\" lists \"a.json\" more than once.")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "include": ["a/x.json", "b/x.json"]}}""", "npr.json setting \"sbom\" \"include\" lists two files with the name x.json. Rename one.")]
    [InlineData("""{"sbom": {"generate": "cyclonedx", "include": ["a.json"], "include": ["b.json"]}}""", "npr.json setting \"sbom\" sets \"include\" more than once.")]
    [InlineData("""{"sbom": {"generate": "cyclonedx"}, "destinations": ["nuget"]}""", "npr.json sets \"sbom\", which needs \"github\" in \"destinations\".")]
    [InlineData("""{"sbom": {"generate": "cyclonedx"}, "package-command": ["make"]}""", "npr.json sets \"package-command\" without \"assets\", an \"sbom\" path, or an \"sbom\" with \"include\".")]
    [InlineData("""{"sbom": "/tmp/sbom.json"}""", "npr.json setting \"sbom\" must be the relative path of a file inside the repository with forward slashes, without . or .. segments or a colon, not \"/tmp/sbom.json\".")]
    [InlineData("""{"sbom": "../sbom.json"}""", "npr.json setting \"sbom\" must be the relative path of a file inside the repository with forward slashes, without . or .. segments or a colon, not \"../sbom.json\".")]
    [InlineData("""{"sbom": "out/"}""", "npr.json setting \"sbom\" must be the relative path of a file inside the repository with forward slashes, without . or .. segments or a colon, not \"out/\".")]
    [InlineData("""{"sbom": "out\\sbom.json"}""", "npr.json setting \"sbom\" must be the relative path of a file inside the repository with forward slashes, without . or .. segments or a colon, not \"out\\sbom.json\".")]
    [InlineData("""{"sbom": "sbom.json", "destinations": ["nuget"]}""", "npr.json sets \"sbom\", which needs \"github\" in \"destinations\".")]
    public void RejectsAnInvalidSbom(string json, string message) =>
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Configuration.Parse(json)).Message);

    [Fact]
    public void AcceptsEmptyValidation() => Assert.Empty(Configuration.Parse("""{"validation": []}""").Validation);

    [Theory]
    [InlineData("[]", "npr.json must contain a JSON object.")]
    [InlineData("""{"version": "1.0.0"}""", "npr.json has an unknown setting \"version\".")]
    [InlineData("""{"remote": "a", "remote": "b"}""", "npr.json sets \"remote\" more than once.")]
    [InlineData("""{"remote": ""}""", "npr.json setting \"remote\" must be a non-empty string.")]
    [InlineData("""{"remote": 1}""", "npr.json setting \"remote\" must be a non-empty string.")]
    [InlineData("""{"remote": "--upload-pack=x"}""", "npr.json setting \"remote\" must be a Git remote name.")]
    [InlineData("""{"timezone": "Mars/Base"}""", "npr.json setting \"timezone\" must be a known time zone such as \"UTC\" or \"America/New_York\", not \"Mars/Base\".")]
    [InlineData("""{"changelog-format": "auto"}""", "npr.json setting \"changelog-format\" must be \"automatic\", \"intridea\", \"keep-a-changelog\", \"disabled\" or \"github-release-notes\".")]
    [InlineData("""{"next-version": "minor"}""", "npr.json setting \"next-version\" must be \"patch\", \"disabled\" or a version such as \"1.2.3\".")]
    [InlineData("""{"branch-updates": "never"}""", "npr.json setting \"branch-updates\" must be \"push\", \"pull-request\" or \"none\".")]
    [InlineData("""{"tag-updates": "source"}""", "npr.json setting \"tag-updates\" must be \"commit\" or \"none\".")]
    [InlineData("""{"tag-updates": "none"}""", "npr.json sets \"tag-updates\" to \"none\", which releases the source commit as it is, so \"branch-updates\" must be \"none\".")]
    [InlineData("""{"branch-updates": "none", "next-version": "patch"}""", "npr.json sets \"next-version\" to \"patch\", but a release with \"branch-updates\" set to \"none\" does not change the branch. Remove \"next-version\", or set it to \"disabled\".")]
    [InlineData("""{"validation": "dotnet test"}""", "npr.json setting \"validation\" must be an array of commands, such as [[\"dotnet\", \"test\"]].")]
    [InlineData("""{"validation": [["dotnet"], []]}""", "npr.json setting \"validation\" item 2 must be a non-empty array of non-empty strings, such as [\"dotnet\", \"test\"].")]
    [InlineData("""{"runner": []}""", "npr.json setting \"runner\" must be a non-empty array of non-empty strings, such as [\"dotnet\", \"test\"].")]
    [InlineData("""{"pack": ["dotnet", ""]}""", "npr.json setting \"pack\" must be a non-empty array of non-empty strings, such as [\"dotnet\", \"test\"].")]
    [InlineData("""{"destinations": []}""", "npr.json setting \"destinations\" must list one or more of \"nuget\", \"github\", and \"container\", such as [\"nuget\", \"github\"].")]
    [InlineData("""{"destinations": ["nuget", "nuget"]}""", "npr.json setting \"destinations\" lists \"nuget\" more than once.")]
    [InlineData("""{"branches": "master"}""", "npr.json setting \"branches\" must be a non-empty array of branch names, such as [\"master\", \"1-2-stable\"].")]
    [InlineData("""{"branches": []}""", "npr.json setting \"branches\" must be a non-empty array of branch names, such as [\"master\", \"1-2-stable\"].")]
    [InlineData("""{"branches": ["master", " "]}""", "npr.json setting \"branches\" must be a non-empty array of branch names, such as [\"master\", \"1-2-stable\"].")]
    [InlineData("""{"branches": ["master", 1]}""", "npr.json setting \"branches\" must be a non-empty array of branch names, such as [\"master\", \"1-2-stable\"].")]
    [InlineData("""{"github-repository": "widget"}""", "npr.json setting \"github-repository\" must look like \"owner/name\".")]
    [InlineData("""{"github-repository": "a/b/c"}""", "npr.json setting \"github-repository\" must look like \"owner/name\".")]
    [InlineData("""{"verification-attempts": 0}""", "npr.json setting \"verification-attempts\" must be a whole number from 1 to 60.")]
    [InlineData("""{"verification-delay-seconds": 1.5}""", "npr.json setting \"verification-delay-seconds\" must be a whole number from 0 to 60.")]
    [InlineData("""{"changelog-format": "keep-a-changelog", "placeholder": "- Add."}""", "npr.json sets \"placeholder\", which only applies to Intridea changelogs.")]
    [InlineData("""{"changelog-format": "disabled", "placeholder": "- Add."}""", "npr.json sets \"placeholder\", which only applies to Intridea changelogs.")]
    public void RejectsInvalidSettings(string json, string message)
    {
        var exception = Assert.Throws<ReleaseException>(() => Configuration.Parse(json));
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("{\"remote\": \"origin\",}")]
    [InlineData("{// comment\n}")]
    [InlineData("{")]
    public void RejectsInvalidJson(string json)
    {
        var exception = Assert.Throws<ReleaseException>(() => Configuration.Parse(json, "custom.json"));
        Assert.StartsWith("custom.json is not valid JSON: ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadsAConfiguredFile()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("config/release.json", """{"remote": "upstream"}""");
        Assert.Equal("upstream", Configuration.Load(directory.Path, "config/release.json").Remote);
        var exception = Assert.Throws<ReleaseException>(() => Configuration.Load(directory.Path, "missing.json"));
        Assert.Equal("The configuration file \"missing.json\" does not exist.", exception.Message);
        exception = Assert.Throws<ReleaseException>(() => Configuration.Load(directory.Path, "config/../../npr.json"));
        Assert.Equal("config must stay inside the repository, not \"config/../../npr.json\".", exception.Message);
    }

    [Fact]
    public void ReportsTheFileNameInErrors()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("npr.json", """{"unknown": true}""");
        var exception = Assert.Throws<ReleaseException>(() => Configuration.Load(directory.Path));
        Assert.Equal("npr.json has an unknown setting \"unknown\".", exception.Message);
    }

    [Fact]
    public void SelectsTheChangelog()
    {
        using var directory = new TemporaryDirectory();
        Assert.Null(new Configuration().ChangelogFor(directory.Path));
        Assert.Null(new Configuration { ChangelogFormat = ChangelogFormat.Disabled }.ChangelogFor(directory.Path));
        var exception = Assert.Throws<ReleaseException>(() => new Configuration { ChangelogFormat = ChangelogFormat.Intridea }.ChangelogFor(directory.Path));
        Assert.Equal("The changelog \"CHANGELOG.md\" does not exist.", exception.Message);
        exception = Assert.Throws<ReleaseException>(() => new Configuration { Placeholder = "* Add." }.ChangelogFor(directory.Path));
        Assert.Equal("The changelog \"CHANGELOG.md\" does not exist.", exception.Message);

        var path = directory.Write("CHANGELOG.md", "## [Unreleased]\n\n- A.\n");
        var (editor, found) = new Configuration().ChangelogFor(directory.Path)!.Value;
        Assert.Equal(ChangelogFormat.KeepAChangelog, editor.Format);
        Assert.Equal(path, found);
        exception = Assert.Throws<ReleaseException>(() => new Configuration { Placeholder = "* Add." }.ChangelogFor(directory.Path));
        Assert.Equal("placeholder only applies to Intridea changelogs.", exception.Message);

        directory.Write("CHANGELOG.md", "## 1.0.0 (Next)\n\n- A.\n");
        var intridea = Assert.IsType<IntrideaChangelog>(new Configuration { Placeholder = "* Add." }.ChangelogFor(directory.Path)!.Value.Editor);
        Assert.Equal("* Add.", intridea.Placeholder);
        Assert.Equal(ChangelogFormat.KeepAChangelog, new Configuration { ChangelogFormat = ChangelogFormat.KeepAChangelog }.ChangelogFor(directory.Path)!.Value.Editor.Format);
    }

    [Fact]
    public void DatesReleasesInTheTimeZone()
    {
        var instant = new DateTimeOffset(2026, 12, 8, 2, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 8), new Configuration().ReleaseDate(instant));
        Assert.Equal(new DateOnly(2026, 12, 7), new Configuration { Timezone = "America/New_York" }.ReleaseDate(instant));
    }

    [Fact]
    public void ChoosesTheNextVersion()
    {
        var released = ReleaseVersion.Parse("1.2.3");
        Assert.Equal(ReleaseVersion.Parse("1.2.4"), NextVersion.Patch.After(released));
        Assert.Null(NextVersion.Disabled.After(released));
        Assert.Equal(ReleaseVersion.Parse("2.0.0"), new NextVersion(NextVersionKind.Explicit, ReleaseVersion.Parse("2.0.0")).After(released));
        var exception = Assert.Throws<ReleaseException>(() => new NextVersion(NextVersionKind.Explicit, released).After(released));
        Assert.Equal("next-version 1.2.3 must be higher than the released version 1.2.3.", exception.Message);
        Assert.Equal(["patch", "disabled", "2.0.0"], new[] { NextVersion.Patch, NextVersion.Disabled, new NextVersion(NextVersionKind.Explicit, ReleaseVersion.Parse("2.0.0")) }.Select(next => next.ToString()));
    }
}
