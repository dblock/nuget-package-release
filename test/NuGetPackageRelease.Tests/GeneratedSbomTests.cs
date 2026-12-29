using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases with an SBOM that npr generates. The CycloneDX tool is a stand-in, but NuGet installs it, packs, and restores for real.
/// </summary>
public sealed class GeneratedSbomTests : IClassFixture<FakeCycloneDx>, IDisposable
{
    private const string Name = "sbom.cdx.json";
    private const string Json = """{ "validation": [], "github-repository": "example/widget", "sbom": { "generate": "cyclonedx" } }""";

    private readonly FakeCycloneDx tool;
    private readonly ReleaseFixture fixture;

    public GeneratedSbomTests(FakeCycloneDx tool)
    {
        this.tool = tool;
        fixture = Create();
    }

    private static Configuration Config => Configuration.Parse(Json);

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "npr-release");

    private string Retained => Path.Combine(ArtifactDirectory, "assets", Name);

    private string Log => Path.Combine(fixture.Git.Temporary, "tool.txt");

    [Fact]
    public void AttachesAnSbomOfThePackageAndItsRuntimeDependencies()
    {
        fixture.RunnerEnvironment[FakeCycloneDx.Log] = Log;
        foreach (var name in new[] { "NUGET_API_KEY", "GH_TOKEN", "GITHUB_TOKEN", "ACTIONS_ID_TOKEN_REQUEST_TOKEN" })
        {
            fixture.RunnerEnvironment[name] = "hunter2";
        }

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.Contains("Generated the SBOM sbom.cdx.json of Example.Widget with CycloneDX 6.3.2.", error, StringComparison.Ordinal);
        var assets = fixture.GitHub.Releases["v1.2.3"].Assets;
        Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", Name], assets.Keys.Order(StringComparer.Ordinal));
        using var result = JsonDocument.Parse(output);
        Assert.Equal(Name, Assert.Single(result.RootElement.GetProperty("assets").EnumerateArray()).GetProperty("name").GetString());

        var sbom = JsonNode.Parse(assets[Name].Bytes)!;
        var main = sbom["metadata"]!["component"]!;
        Assert.Equal(("library", "Example.Widget", "1.2.3", "pkg:nuget/Example.Widget@1.2.3"), ((string)main["type"]!, (string)main["name"]!, (string)main["version"]!, (string)main["purl"]!));
        Assert.Equal("2026-12-07T12:00:00Z", (string)sbom["metadata"]!["timestamp"]!);

        // The analyzer is only for development, and only the tests use Example.Testing.
        Assert.Equal(["Example.Logging 3.0.0", "Example.Text 2.0.0"], Components(sbom));
        Assert.Equal(["pkg:nuget/Example.Logging@3.0.0"], DependsOn(sbom, "pkg:nuget/Example.Widget@1.2.3"));
        Assert.Equal(["pkg:nuget/Example.Text@2.0.0"], DependsOn(sbom, "pkg:nuget/Example.Logging@3.0.0"));

        // The tool gets no credentials.
        var log = File.ReadAllLines(Log);
        Assert.Contains("FAKE_CYCLONEDX_LOG", log);
        Assert.DoesNotContain(log, line => line is "NUGET_API_KEY" or "GH_TOKEN" or "GITHUB_TOKEN" or "ACTIONS_ID_TOKEN_REQUEST_TOKEN");
    }

    [Fact]
    public void WritesTheSameBytesInAnotherDirectoryWithoutLocalPathsOrCredentials()
    {
        fixture.Run(ReleaseMode.Prepare, Config);
        var first = File.ReadAllText(Path.Combine(fixture.Artifacts, "assets", Name));
        fixture.Run(ReleaseMode.Prepare, Config);
        Assert.Equal(first, File.ReadAllText(Path.Combine(fixture.Artifacts, "assets", Name)));

        using var other = Create();
        other.Run(ReleaseMode.Prepare, Config);

        Assert.Equal(first, File.ReadAllText(Path.Combine(other.Artifacts, "assets", Name)));
        Assert.DoesNotContain("npr-", first, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", first, StringComparison.Ordinal);
        Assert.DoesNotContain("user", first, StringComparison.Ordinal);
        Assert.Contains("\"https://packages.example.com/Example.Logging?tab=readme\"", first, StringComparison.Ordinal);
        Assert.Contains("?repository_url=https%3A%2F%2Fpackages.example.com%2Fnuget\"", first, StringComparison.Ordinal);

        // The serial number is a UUID of version 8 from the rest of the document.
        var sbom = JsonNode.Parse(first)!.AsObject();
        var serial = (string)sbom["serialNumber"]!;
        sbom.Remove("serialNumber");
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(sbom, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
        var digits = serial["urn:uuid:".Length..].Replace("-", string.Empty, StringComparison.Ordinal);
        Assert.Equal('8', digits[12]);
        Assert.Contains(digits[16], "89ab");
        Assert.Equal((hash[..12], hash[13..16], hash[17..32]), (digits[..12], digits[13..16], digits[17..]));
    }

    [Fact]
    public void ChangesNoFileOfTheCheckoutOrThePackages()
    {
        var packages = Pack();
        var before = Snapshot();

        Generate(packages);

        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void DescribesEveryPackageWithTheFirstAsTheMainComponent()
    {
        fixture.Write("Example.Core/Example.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Example.Text\" Version=\"2.1.0\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Example.Cli/Example.Cli.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <PackAsTool>true</PackAsTool>\n    <ToolCommandName>example</ToolCommandName>\n  </PropertyGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../Widget/Example.Widget.csproj\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Example.Cli/Program.cs", "System.Console.WriteLine(\"tool\");\n");
        fixture.Write("Widget/Example.Widget.csproj", Widget("\n    <ProjectReference Include=\"../Example.Core/Example.Core.csproj\" />"));
        fixture.Write("Example.slnx", "<Solution>\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n  <Project Path=\"Example.Core/Example.Core.csproj\" />\n  <Project Path=\"Example.Cli/Example.Cli.csproj\" />\n</Solution>\n");

        var sbom = JsonNode.Parse(Generate(Pack()))!;

        Assert.Equal(("Example.Cli", "application"), ((string)sbom["metadata"]!["component"]!["name"]!, (string)sbom["metadata"]!["component"]!["type"]!));
        Assert.Equal(["Example.Core 1.2.3", "Example.Logging 3.0.0", "Example.Text 2.1.0", "Example.Widget 1.2.3"], Components(sbom).Order(StringComparer.Ordinal));
        Assert.Contains("pkg:nuget/Example.Widget@1.2.3", DependsOn(sbom, "pkg:nuget/Example.Cli@1.2.3"));
        Assert.Equal(["pkg:nuget/Example.Core@1.2.3", "pkg:nuget/Example.Logging@3.0.0"], DependsOn(sbom, "pkg:nuget/Example.Widget@1.2.3"));
        Assert.Contains("pkg:nuget/Example.Text@2.1.0", DependsOn(sbom, "pkg:nuget/Example.Core@1.2.3"));
        Assert.All(sbom["components"]!.AsArray().Where(component => (string)component!["version"]! == "1.2.3"), component => Assert.Equal($"pkg:nuget/{component!["name"]}@1.2.3", (string)component!["purl"]!));
    }

    [Fact]
    public void PreparesWithoutPublishing()
    {
        var (code, _, error) = fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.True(File.Exists(Retained));
        Assert.Empty(fixture.Git.Run("status", "--porcelain"));
        AssertNothingPublished();
    }

    [Fact]
    public void AttestsAndVerifiesTheGeneratedSbom()
    {
        var (code, _, error) = fixture.Cli("release", "--phase", "prepare", "--artifact-directory", ArtifactDirectory, "--attestations", "sbom");
        Assert.True(code == 0, error);
        Assert.Equal($"assets/{Name}", PreparedRelease.Read(ArtifactDirectory).Sbom);
        var signed = File.ReadAllBytes(Retained);

        // The publish phase needs no tool.
        fixture.RunnerEnvironment[FakeCycloneDx.Failure] = "exit";
        (code, _, error) = fixture.Cli("release", "--phase", "publish", "--artifact-directory", ArtifactDirectory, "--attestations", "sbom", "--sbom-attestation-id", "42");
        Assert.True(code == 0, error);
        Assert.Equal(signed, fixture.GitHub.Releases["v1.2.3"].Assets[Name].Bytes);

        fixture.Attest(Log, File.ReadAllText(Retained));
        (code, _, error) = fixture.Cli("verify", "--release-version", "1.2.3", "--artifact-directory", ArtifactDirectory, "--attestations", "sbom");
        Assert.True(code == 0, error);
        Assert.All(File.ReadAllLines(Log), line => Assert.EndsWith("--predicate-type https://cyclonedx.org/bom --limit 1000 --format json", line.Trim(), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("prepare")]
    [InlineData("release")]
    public void StopsBeforeAnythingIsPublishedWithoutTheTool(string command)
    {
        // The libraries stay available, so only the installation of the tool fails.
        var feed = Path.Combine(fixture.Git.Temporary, "libraries");
        Directory.CreateDirectory(feed);
        foreach (var package in Directory.EnumerateFiles(tool.Feed, "Example.*"))
        {
            File.Copy(package, Path.Combine(feed, Path.GetFileName(package)));
        }

        fixture.Commit("nuget.config", Sources(feed));
        fixture.ConsumerSources = [feed];

        var (code, output, error) = fixture.Cli(command, "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("Could not install CycloneDX 6.3.2, which generates the SBOM, so nothing is published. The release needs nuget.org, or another NuGet source of the repository that has this version.\n", error, StringComparison.Ordinal);
        AssertNothingPublished();
    }

    [Theory]
    [InlineData("exit", "CycloneDX 6.3.2 could not describe Example.Widget for the SBOM, so nothing is published.\nUnable to read https://packages.example.com/index.json\n(npr does not show this line, because a URL in it can have a password.)")]
    [InlineData("paths", "CycloneDX 6.3.2 could not describe Example.Widget for the SBOM, so nothing is published.\nFailed for ./a.cs, <temp>/")]
    [InlineData("silent", "CycloneDX 6.3.2 could not describe Example.Widget for the SBOM, so nothing is published.")]
    [InlineData("text", "The generated SBOM of Example.Widget is not valid JSON, so nothing is published.")]
    [InlineData("version", "The generated SBOM of Example.Widget is not a CycloneDX document of version 1.2.3, so nothing is published.")]
    [InlineData("large", "The generated SBOM is larger than 16 MiB, the most that GitHub attests, so nothing is published.")]
    [InlineData("change", "Generating the SBOM changed files in the repository, so nothing is published:\n?? changed.txt")]
    public void StopsBeforeAnythingIsPublishedWhenTheToolFails(string failure, string message)
    {
        fixture.RunnerEnvironment[FakeCycloneDx.Failure] = failure;

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains(message, error.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", error, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetTempPath(), error, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), error, StringComparison.Ordinal);
        AssertNothingPublished();
    }

    [Fact]
    public void NeedsOneRestoreOfEveryPackage()
    {
        var packages = Pack();
        var file = Directory.EnumerateFiles(Path.Combine(fixture.Git.Path, "Widget"), "project.assets.json", SearchOption.AllDirectories).Single();
        var assets = JsonNode.Parse(File.ReadAllText(file))!;
        fixture.Write("Copy/Copy.csproj", "<Project />\n");
        assets["project"]!["restore"]!["projectPath"] = ((string)assets["project"]!["restore"]!["projectPath"]!).Replace(Path.Combine("Widget", "Example.Widget"), Path.Combine("Copy", "Copy"), StringComparison.Ordinal);
        fixture.Write("Copy/obj/project.assets.json", assets.ToJsonString());
        Assert.StartsWith("Cannot generate the SBOM, because Copy/Copy.csproj and Widget/Example.Widget.csproj have the package ID Example.Widget. Give each project its own PackageId, ", Assert.Throws<ReleaseException>(() => Generate(packages)).Message, StringComparison.Ordinal);

        // The restore of a project that is gone does not count.
        File.Delete(Path.Combine(fixture.Git.Path, "Copy", "Copy.csproj"));
        Assert.NotEmpty(Generate(packages));

        File.Delete(file);
        Assert.StartsWith("Cannot generate the SBOM, because no project.assets.json in the checkout is of a project with the package ID Example.Widget. The \"pack\" command must restore the project in the checkout.", Assert.Throws<ReleaseException>(() => Generate(packages)).Message, StringComparison.Ordinal);

        File.WriteAllText(file, "{}");
        var error = Assert.Throws<ReleaseException>(() => Generate(packages)).Message;
        Assert.StartsWith("Cannot generate the SBOM, because no project.assets.json in the checkout is of a project with the package ID Example.Widget. npr cannot read ", error, StringComparison.Ordinal);
        Assert.Contains($" npr cannot read {Path.GetRelativePath(fixture.Git.Path, file).Replace('\\', '/')}. The \"pack\" command", error, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetTempPath(), error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not JSON")]
    [InlineData("[]")]
    [InlineData("""{ "project": { "restore": null } }""")]
    public void IgnoresFilesThatAreNotARestore(string text)
    {
        var packages = Pack();
        fixture.Write("Tests/Fixtures/project.assets.json", text);

        Assert.NotEmpty(Generate(packages));
    }

    [Fact]
    public void FindsPackagesInTheFoldersOfTheRestore()
    {
        fixture.RunnerEnvironment[FakeCycloneDx.Log] = Log;
        var custom = Path.Combine(fixture.Git.Temporary, "custom");
        var properties = fixture.Read("Directory.Build.props");
        string Properties(string more) => properties.Replace("  </PropertyGroup>", $"    <RestorePackagesPath>{custom}</RestorePackagesPath>\n{more}  </PropertyGroup>", StringComparison.Ordinal);

        // Visual Studio adds a fallback folder for the whole machine.
        fixture.Write("Directory.Build.props", Properties("    <RestoreFallbackFolders>clear</RestoreFallbackFolders>\n"));
        var expected = Generate(Pack());
        Assert.Contains(File.ReadAllLines(Log), line => line.StartsWith("packages: ", StringComparison.Ordinal) && Path.TrimEndingDirectorySeparator(line).EndsWith("custom", StringComparison.Ordinal));

        // One package comes from a fallback folder, and the other from the usual one.
        var fallback = Path.Combine(fixture.Git.Temporary, "fallback");
        Directory.CreateDirectory(fallback);
        Directory.Move(Path.Combine(custom, "example.text"), Path.Combine(fallback, "example.text"));
        fixture.Write("Directory.Build.props", Properties($"    <RestoreFallbackFolders>{fallback}</RestoreFallbackFolders>\n"));
        Directory.Delete(Path.Combine(fixture.Git.Temporary, "packages"), recursive: true);
        var packages = Pack();
        Assert.False(Directory.Exists(Path.Combine(custom, "example.text")));

        Assert.Equal(expected, Generate(packages));
    }

    [Fact]
    public void ListsAnalyzersThatThePackageDependsOn()
    {
        fixture.Write("Widget/Example.Widget.csproj", Widget(string.Empty).Replace("PrivateAssets=\"all\"", string.Empty, StringComparison.Ordinal));

        Assert.Equal(["Example.Analyzers 4.0.0", "Example.Logging 3.0.0", "Example.Text 2.0.0"], Components(JsonNode.Parse(Generate(Pack()))!));
    }

    [Fact]
    public void LeavesOutAnalyzersThatOnlyTheBuildUsesWithTheirDependencies()
    {
        fixture.Write("Widget/Example.Widget.csproj", Widget(string.Empty).Replace("Example.Analyzers\" Version=\"4.0.0", "Example.Rules\" Version=\"6.0.0", StringComparison.Ordinal));

        Assert.Equal(["Example.Logging 3.0.0", "Example.Text 2.0.0"], Components(JsonNode.Parse(Generate(Pack()))!));
    }

    // CycloneDX excludes what an analyzer depends on.
    [Fact]
    public void RequiresALibraryThatOnePackageUsesOnlyThroughAnAnalyzer()
    {
        fixture.Write("Example.Core/Example.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Example.Checks\" Version=\"7.0.0\" PrivateAssets=\"all\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Widget/Example.Widget.csproj", Widget("\n    <PackageReference Include=\"Example.Native\" Version=\"8.0.0\" />"));
        fixture.Write("Example.slnx", "<Solution>\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n  <Project Path=\"Example.Core/Example.Core.csproj\" />\n</Solution>\n");

        var sbom = JsonNode.Parse(Generate(Pack()))!;

        Assert.Contains("pkg:nuget/Example.Native@8.0.0", DependsOn(sbom, "pkg:nuget/Example.Widget@1.2.3"));
        AssertRequired(sbom, "Example.Native");
    }

    [Fact]
    public void RequiresALibraryThatAToolShipsForAnAnalyzer()
    {
        fixture.Write("Example.Cli/Example.Cli.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <PackAsTool>true</PackAsTool>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Example.Checks\" Version=\"7.0.0\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Example.Cli/Program.cs", "System.Console.WriteLine(\"tool\");\n");
        fixture.Write("Example.slnx", "<Solution>\n  <Project Path=\"Example.Cli/Example.Cli.csproj\" />\n</Solution>\n");
        var package = Assert.Single(Pack());
        using (var archive = ZipFile.OpenRead(package.Path))
        {
            Assert.Contains(archive.Entries, entry => entry.Name == "libexample.so");
        }

        var sbom = JsonNode.Parse(Generate([package]))!;

        AssertRequired(sbom, "Example.Native", "Example.Checks");
    }

    [Fact]
    public void ShowsNoLocalPathWhenAFileCannotBeRead()
    {
        // The owner of the process can read everything on Windows.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var packages = Pack();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Git.Path, "locked"));
        folder.UnixFileMode = UnixFileMode.None;
        try
        {
            var error = Assert.Throws<ReleaseException>(() => Generate(packages)).Message;

            Assert.StartsWith("Could not generate the SBOM, so nothing is published. ", error, StringComparison.Ordinal);
            Assert.Contains("./locked", error, StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.Git.Path, error, StringComparison.Ordinal);
        }
        finally
        {
            folder.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        }
    }

    [Fact]
    public void GivesNoPackageUrlToAProjectThatIsNotReleased()
    {
        fixture.Write("Inner/Inner.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <IsPackable>false</IsPackable>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Example.Testing\" Version=\"5.0.0\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Widget/Example.Widget.csproj", Widget("\n    <ProjectReference Include=\"../Inner/Inner.csproj\" PrivateAssets=\"all\" />"));

        var sbom = JsonNode.Parse(Generate(Pack()))!;

        var inner = sbom["components"]!.AsArray().Single(component => (string)component!["name"]! == "Inner")!;
        Assert.Equal($"Inner@{inner["version"]}", (string)inner["bom-ref"]!);
        Assert.Null(inner["purl"]);
        Assert.Contains((string)inner["bom-ref"]!, DependsOn(sbom, "pkg:nuget/Example.Widget@1.2.3"));
        Assert.Equal(["pkg:nuget/Example.Testing@5.0.0"], DependsOn(sbom, (string)inner["bom-ref"]!));
    }

    [Fact]
    public void ListsTheRuntimeThatASelfContainedToolShips()
    {
        // NuGet restores no runtime pack here, so only the files of the package name it.
        Tool("Example.Cli.runtimeconfig.json", "Example.Cli.deps.json");

        var sbom = JsonNode.Parse(Generate(Pack()))!;

        const string Runtime = "pkg:nuget/Microsoft.NETCore.App.Runtime.linux-x64@10.0.1";
        Assert.Contains(sbom["components"]!.AsArray(), component => (string)component!["purl"]! == Runtime);
        Assert.Contains(Runtime, DependsOn(sbom, "pkg:nuget/Example.Cli@1.2.3"));
        Assert.DoesNotContain(Runtime, DependsOn(sbom, "pkg:nuget/Example.Widget@1.2.3"));
    }

    [Fact]
    public void StopsBeforeAnythingIsPublishedForAnUnknownRuntime()
    {
        Tool("Example.Cli.runtimeconfig.json");
        fixture.Git.Run("add", "--all");
        fixture.Git.Run("commit", "--quiet", "-m", "Add a tool.");
        fixture.Git.Git.Push("origin", "master");

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("Cannot generate the SBOM, because npr cannot tell which .NET runtime Example.Cli.1.2.3.nupkg contains: ", error, StringComparison.Ordinal);
        AssertNothingPublished();
    }

    [Fact]
    public void DescribesThePackagesAndTheImagesAmongTheAssets()
    {
        // Another restore of the package command is not the one that made the package.
        var restores = Directory.CreateDirectory(Path.Combine(fixture.Git.Path, "Widget", "obj")).FullName;
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        Asset("widget-amd64.tar", ImageArchive.Image([ImageArchive.Layer(("etc/os-release", "ID=wolfi\n"), ("lib/apk/db/installed", "P:musl\nV:1-r0\nA:x86_64\nL:MIT\n"))]));
        Asset("notes.txt", "Notes."u8.ToArray());
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        var registry = new FakeContainerRegistry();
        var config = Configuration.Parse("""
            {"validation": [], "github-repository": "example/widget", "sbom": {"generate": "cyclonedx"}, "destinations": ["nuget", "github", "container"],
             "assets": ["out/*"], "package-command": ["git", "-c", "alias.drop=!rm -f Widget/obj/project.assets.json", "drop"], "artifact-check-command": ["git", "--version"],
             "containers": [{"registry": "registry.example.com", "repository": "example/widget", "images": ["*.tar"], "auth": "variables", "username-variable": "NPR_TEST_USER", "token-variable": "NPR_TEST_TOKEN"},
                            {"registry": "registry.example.com", "repository": "example/copy", "images": ["widget-*"], "auth": "variables", "username-variable": "NPR_TEST_USER", "token-variable": "NPR_TEST_TOKEN"}]}
            """);

        new ReleaseEngine(fixture.Options(config) with { Containers = new ContainerPublisher((_, _) => registry) }).Run(ReleaseMode.Release);

        Assert.False(File.Exists(Path.Combine(restores, "project.assets.json")));
        var assets = fixture.GitHub.Releases["v1.2.3"].Assets;
        Assert.Contains("Example.Widget-1.2.3.assets.json", assets.Keys);
        var sbom = JsonNode.Parse(assets[Name].Bytes)!;
        const string Musl = "pkg:apk/wolfi/musl@1-r0?arch=x86_64&distro=wolfi";
        Assert.Equal(["Example.Logging 3.0.0", "Example.Text 2.0.0", "musl 1-r0", "registry.example.com/example/copy 1.2.3", "registry.example.com/example/widget 1.2.3", "wolfi "], Components(sbom).Order(StringComparer.Ordinal));
        var images = DependsOn(sbom, "pkg:nuget/Example.Widget@1.2.3").Where(reference => reference.StartsWith("pkg:oci/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, images.Count);
        Assert.All(images, image => Assert.Equal(["os/wolfi", Musl], DependsOn(sbom, image)));
        Assert.All(images, image => Assert.Contains(image.Split('@', '?')[1], registry.Manifests.Keys));
    }

    [Fact]
    public void GivesNoPackageUrlToAPackageThatIsOnlyOnGitHub()
    {
        fixture.Run(ReleaseMode.Prepare, Config with { Destinations = [Destination.GitHub] });

        var sbom = JsonNode.Parse(File.ReadAllBytes(Path.Combine(fixture.Artifacts, "assets", Name)))!;
        var main = sbom["metadata"]!["component"]!;
        Assert.Equal("Example.Widget@1.2.3", (string)main["bom-ref"]!);
        Assert.Null(main["purl"]);
        Assert.Equal(["pkg:nuget/Example.Logging@3.0.0"], DependsOn(sbom, "Example.Widget@1.2.3"));
        Assert.DoesNotContain("pkg:nuget/Example.Widget", sbom.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsTheReferencesBetweenPackagesWithoutPackageUrls()
    {
        fixture.Write("Example.Core/Example.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        fixture.Write("Widget/Example.Widget.csproj", Widget("\n    <ProjectReference Include=\"../Example.Core/Example.Core.csproj\" />"));
        fixture.Write("Example.slnx", "<Solution>\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n  <Project Path=\"Example.Core/Example.Core.csproj\" />\n</Solution>\n");

        var sbom = JsonNode.Parse(Generate(Pack(), published: false))!;

        Assert.Equal("Example.Core@1.2.3", (string)sbom["metadata"]!["component"]!["bom-ref"]!);
        Assert.Equal(["Example.Logging 3.0.0", "Example.Text 2.0.0", "Example.Widget 1.2.3"], Components(sbom).Order(StringComparer.Ordinal));
        Assert.Equal(["Example.Core@1.2.3", "pkg:nuget/Example.Logging@3.0.0"], DependsOn(sbom, "Example.Widget@1.2.3"));
        Assert.DoesNotContain("pkg:nuget/Example.Core", sbom.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("pkg:nuget/Example.Widget", sbom.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsThePackageUrlOfAPackageThatAChannelPublishes()
    {
        fixture.Run(ReleaseMode.Prepare, Config with { Destinations = [Destination.GitHub], Channels = new Dictionary<string, Channel> { ["next"] = new() { Destinations = [Destination.GitHub, Destination.NuGet] } } });

        var sbom = JsonNode.Parse(File.ReadAllBytes(Path.Combine(fixture.Artifacts, "assets", Name)))!;
        Assert.Equal("pkg:nuget/Example.Widget@1.2.3", (string)sbom["metadata"]!["component"]!["purl"]!);
    }

    [Fact]
    public void StopsForAnImageThatItCannotReadBeforeAnythingIsPublished()
    {
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        Asset("widget.tar", ImageArchive.Image([ImageArchive.Layer(("etc/os-release", "ID=fedora\n"))]));
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        var registry = new FakeContainerRegistry();
        var config = Configuration.Parse("""
            {"validation": [], "github-repository": "example/widget", "sbom": {"generate": "cyclonedx"}, "destinations": ["nuget", "github", "container"],
             "assets": ["out/*"], "package-command": ["git", "--version"], "artifact-check-command": ["git", "--version"],
             "containers": [{"registry": "registry.example.com", "repository": "example/widget", "images": ["*.tar"], "auth": "variables", "username-variable": "NPR_TEST_USER", "token-variable": "NPR_TEST_TOKEN"}]}
            """);

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(config) with { Containers = new ContainerPublisher((_, _) => registry) }).Run(ReleaseMode.Release));

        Assert.StartsWith("Describing widget.tar in the SBOM failed. ", error.Message, StringComparison.Ordinal);
        Assert.Empty(registry.Manifests);
        AssertNothingPublished();
    }

    [Fact]
    public void IncludesFilesThatThePackageCommandBuilds()
    {
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        fixture.Commit("portal.json", """{"bomFormat": "CycloneDX", "specVersion": "1.5", "metadata": {"component": {"bom-ref": "portal@1.0.0", "type": "application", "name": "portal", "version": "1.0.0"}}, "components": [{"bom-ref": "ms@2.1.3", "type": "library", "name": "ms", "version": "2.1.3"}], "dependencies": [{"ref": "portal@1.0.0", "dependsOn": ["ms@2.1.3"]}]}""");
        fixture.Commit("linked.cdx.json", """{"bomFormat": "CycloneDX", "specVersion": "1.6", "components": [{"type": "library", "name": "musl", "version": "1.2.5"}]}""");

        fixture.Run(ReleaseMode.Release, Configuration.Parse("""
            {"validation": [], "github-repository": "example/widget", "sbom": {"generate": "cyclonedx", "include": ["out/*.cdx.json", "linked.cdx.json"]},
             "package-command": ["git", "-c", "alias.build=!mkdir -p out && cp portal.json out/portal.cdx.json", "build"]}
            """));

        var release = fixture.GitHub.Releases["v1.2.3"];
        Assert.Equal(["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", Name], release.Assets.Keys.Order(StringComparer.Ordinal));
        var sbom = JsonNode.Parse(release.Assets[Name].Bytes)!;
        Assert.Equal(["Example.Logging 3.0.0", "Example.Text 2.0.0", "ms 2.1.3", "musl 1.2.5", "portal 1.0.0"], Components(sbom).Order(StringComparer.Ordinal));
        Assert.Equal(["linked.cdx.json#/components/0", "pkg:nuget/Example.Logging@3.0.0", "portal.cdx.json#portal@1.0.0"], DependsOn(sbom, "pkg:nuget/Example.Widget@1.2.3"));
        Assert.Contains(fixture.Progress, line => line.EndsWith(" with CycloneDX 6.3.2, with the contents of linked.cdx.json, portal.cdx.json.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("none/*.cdx.json", "The include pattern \"none/*.cdx.json\" matches no file.")]
    [InlineData("npr.json", "Including npr.json in the generated SBOM failed. It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is null.")]
    public void StopsForAFileThatItCannotIncludeBeforeAnythingIsPublished(string pattern, string message)
    {
        var error = fixture.Fails(ReleaseMode.Release, Config with { Sbom = SbomSource.Generate(SbomFormat.CycloneDx, [pattern]) });

        Assert.Equal(message, error.Message);
        AssertNothingPublished();
    }

    [Fact]
    public void StopsForAnAssetWithTheNameOfTheGeneratedSbom()
    {
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        Asset(Name, "{}"u8.ToArray());

        var error = fixture.Fails(ReleaseMode.Release, Config with { Assets = ["out/*"], PackageCommand = ["git", "--version"], ArtifactCheckCommand = ["git", "--version"] });

        Assert.Equal("The release asset out/sbom.cdx.json has the name of the generated SBOM. Rename it, or set \"sbom\" to its path to publish it instead.", error.Message);
        AssertNothingPublished();
    }

    [Fact]
    public void NeverReplacesAnotherSbomOnGitHub()
    {
        var source = fixture.Git.Git.Commit("HEAD")!;
        Assert.Equal(0, fixture.Cli("release", "--artifact-directory", ArtifactDirectory).Code);
        var release = fixture.GitHub.Releases["v1.2.3"];
        var published = release.Assets[Name];

        // The rerun builds the same file, so it finishes.
        fixture.Git.Run("reset", "--quiet", "--hard", source);
        Directory.Delete(ArtifactDirectory, recursive: true);
        var (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);
        Assert.True(code == 0, error);
        Assert.Same(published, release.Assets[Name]);

        release.Assets.Remove(Name);
        var other = fixture.GitHub.AddAsset(release, Name, "{}"u8.ToArray());
        fixture.Git.Run("reset", "--quiet", "--hard", source);
        Directory.Delete(ArtifactDirectory, recursive: true);
        (code, _, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);
        Assert.Equal(1, code);
        Assert.Contains(Name, error, StringComparison.Ordinal);
        Assert.Same(other, release.Assets[Name]);
    }

    public void Dispose() => fixture.Dispose();

    private static string Sources(string feed) => $"<configuration>\n  <packageSources>\n    <clear />\n    <add key=\"local\" value=\"{feed}\" />\n  </packageSources>\n</configuration>\n";

    private static string Widget(string references) =>
        $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <IncludeSymbols>true</IncludeSymbols>\n    <SymbolPackageFormat>snupkg</SymbolPackageFormat>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Example.Logging\" Version=\"3.0.0\" />\n    <PackageReference Include=\"Example.Analyzers\" Version=\"4.0.0\" PrivateAssets=\"all\" />{references}\n  </ItemGroup>\n</Project>\n";

    private static IEnumerable<string> Components(JsonNode sbom) => sbom["components"]!.AsArray().Select(component => $"{component!["name"]} {component["version"]}");

    private static void AssertRequired(JsonNode sbom, params string[] names)
    {
        var scopes = sbom["components"]!.AsArray().ToDictionary(component => (string)component!["name"]!, component => (string?)component!["scope"]);
        Assert.All(names, name => Assert.Contains(name, scopes.Keys));
        Assert.All(scopes, scope => Assert.Equal((scope.Key, "required"), (scope.Key, scope.Value)));
    }

    private static IEnumerable<string> DependsOn(JsonNode sbom, string reference) =>
        sbom["dependencies"]!.AsArray().Single(entry => (string)entry!["ref"]! == reference)!["dependsOn"]!.AsArray().Select(target => (string)target!);

    // A real self-contained tool needs a runtime pack from nuget.org, so this one ships only the files that describe it.
    private void Tool(params string[] files)
    {
        fixture.Write("Example.Cli/Example.Cli.runtimeconfig.json", """{ "runtimeOptions": { "tfm": "net10.0", "includedFrameworks": [{ "name": "Microsoft.NETCore.App", "version": "10.0.1" }] } }""");
        fixture.Write("Example.Cli/Example.Cli.deps.json", """{ "libraries": { "Example.Cli/1.2.3": { "type": "project" }, "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.1": { "type": "runtimepack" } } }""");
        fixture.Write("Example.Cli/Program.cs", "System.Console.WriteLine(\"tool\");\n");
        fixture.Write("Example.Cli/Example.Cli.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <PackAsTool>true</PackAsTool>\n    <EnableDefaultNoneItems>false</EnableDefaultNoneItems>\n  </PropertyGroup>\n  <ItemGroup>\n{string.Concat(files.Select(file => $"    <None Include=\"{file}\" Pack=\"true\" PackagePath=\"tools/any/linux-x64/{file}\" />\n"))}  </ItemGroup>\n</Project>\n");
        fixture.Write("Example.slnx", "<Solution>\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n  <Project Path=\"Example.Cli/Example.Cli.csproj\" />\n</Solution>\n");
    }

    // A library with dependencies, and tests that are not released.
    private ReleaseFixture Create()
    {
        var created = new ReleaseFixture { ConsumerSources = [tool.Feed] };
        created.Write("nuget.config", Sources(tool.Feed));
        created.Write("Widget/Example.Widget.csproj", Widget(string.Empty));
        created.Write("Tests/Example.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <IsPackable>false</IsPackable>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Example.Testing\" Version=\"5.0.0\" />\n    <ProjectReference Include=\"../Widget/Example.Widget.csproj\" />\n  </ItemGroup>\n</Project>\n");
        created.Write("Example.slnx", "<Solution>\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n  <Project Path=\"Tests/Example.Tests.csproj\" />\n</Solution>\n");
        created.Write("npr.json", Json);
        created.Git.Run("add", "--all");
        created.Git.Run("commit", "--quiet", "-m", "Add dependencies.");
        created.Git.Git.Push("origin", "master");
        return created;
    }

    private IReadOnlyList<PackageFile> Pack() =>
        new Packer(fixture.Runner).Pack(fixture.Git.Path, ["dotnet", "pack", "--configuration", "Release"], ReleaseFixture.Version, Path.Combine(fixture.Git.Temporary, "packages")).Packages;

    private void Asset(string name, byte[] contents) => File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(fixture.Git.Path, "out")).FullName, name), contents);

    private byte[] Generate(IReadOnlyList<PackageFile> packages, bool published = true) => CycloneDxDocument.Merge(new SbomGenerator(fixture.Runner).Describe(fixture.Git.Git.Root, packages, ArtifactDirectory, published), [], [], ReleaseFixture.Now);

    // Every file of the checkout, also those that Git ignores, and the packages.
    private List<string> Snapshot() =>
        [.. new[] { fixture.Git.Path, Path.Combine(fixture.Git.Temporary, "packages") }
            .SelectMany(directory => Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories))
            .Order(StringComparer.Ordinal)
            .Select(path => File.Exists(path) ? $"{path} {File.GetLastWriteTimeUtc(path):O} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}" : path)];

    private void AssertNothingPublished()
    {
        Assert.Empty(fixture.Feed.Packages);
        Assert.Empty(fixture.GitHub.Releases);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }
}
