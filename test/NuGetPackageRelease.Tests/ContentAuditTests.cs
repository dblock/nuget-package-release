using System.IO.Compression;
using System.Text;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// The audit of the files of a package that do not come from the build.
/// </summary>
public sealed class ContentAuditTests : IDisposable
{
    private readonly GitFixture git = new();

    public ContentAuditTests()
    {
        git.Write(".gitignore", "out/\n");
        git.Write("README.md", "# Widget\n");
        git.Write("build/Example.Widget.props", "<Project />\n");
        git.Run("add", "--all");

        // A submodule is a commit in the tree, not a blob.
        git.Run("update-index", "--add", "--cacheinfo", $"160000,{new string('1', 40)},vendor/branding");
        git.Run("commit", "--quiet", "-m", "Add a widget.");
    }

    private string Commit => git.Git.Commit("HEAD")!;

    [Fact]
    public void AcceptsFilesFromGitBuildOutputAndMetadata()
    {
        var package = Package(
            ("README.md", "# Widget\n"),
            ("build/Example.Widget.props", "<Project />\n"),
            ("lib/net10.0/Example.Widget.dll", "binary"),
            ("ref/net10.0/Example.Widget.dll", "binary"),
            ("runtimes/linux-x64/native/libwidget.so", "binary"),
            ("analyzers/dotnet/cs/Example.Widget.Analyzers.dll", "binary"),
            ("tools/net10.0/any/DotnetToolSettings.xml", "<x />"),
            ("tasks/net10.0/Example.Tasks.dll", "binary"),
            ("build/native/x64/widget.lib", "binary"),
            ("build/Example.Tasks.DLL", "binary"),
            ("[Content_Types].xml", "<Types />"),
            ("_rels/.rels", "<Relationships />"),
            ("package/services/metadata/core-properties/abc.psmdcp", "<x />"),
            (".signature.p7s", "signature"));

        ContentAudit.Verify(git.Git, Commit, [package], [], []);
    }

    [Fact]
    public void RejectsFilesThatAreNotInGit()
    {
        var package = Package(("README.md", "# Changed\n"), ("build/Generated.props", "<Project />\n<!-- generated -->\n"), ("content/a%20b.txt", "text"), ("package/notes.txt", "notes"));

        var error = Assert.Throws<ReleaseException>(() => ContentAudit.Verify(git.Git, Commit, [package], [], []));

        Assert.Equal("Example.Widget.1.2.3.nupkg has files that are neither build output nor in Git at the release commit, nor downloaded. Commit them, or list generated files in \"content-audit-allow\" in npr.json:\nREADME.md\nbuild/Generated.props\ncontent/a b.txt\npackage/notes.txt", error.Message);
    }

    [Fact]
    public void AllowsListedFiles()
    {
        var package = Package(("build/Generated.props", "generated"), ("content/a b.txt", "text"));

        ContentAudit.Verify(git.Git, Commit, [package], ["build/*.props", "content/a b.txt"], []);
    }

    [Fact]
    public void AcceptsDownloadedFiles()
    {
        git.Write("out/native/tool.dat", "downloaded");
        var package = Package(("content/tool.dat", "downloaded"));

        ContentAudit.Verify(git.Git, Commit, [package], [], ["out/native", "out/missing"]);
        Assert.Throws<ReleaseException>(() => ContentAudit.Verify(git.Git, Commit, [package], [], []));
    }

    [Fact]
    public void AcceptsTextThatACheckoutWroteWithCrlf()
    {
        ContentAudit.Verify(git.Git, Commit, [Package(("README.md", "# Widget\r\n"))], [], []);
        Assert.Throws<ReleaseException>(() => ContentAudit.Verify(git.Git, Commit, [Package(("README.md", "# Widget\n\r"))], [], []));
    }

    [Fact]
    public void ReadsOnlyTheReleaseCommit()
    {
        var before = Commit;
        git.Write("NOTES.md", "notes");
        git.Run("add", "--all");
        git.Run("commit", "--quiet", "-m", "Add notes.");
        var package = Package(("NOTES.md", "notes"));

        ContentAudit.Verify(git.Git, Commit, [package], [], []);
        Assert.Throws<ReleaseException>(() => ContentAudit.Verify(git.Git, before, [package], [], []));
    }

    [Theory]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public void ComputesTheObjectIdsOfGit(string format)
    {
        using var repository = new TemporaryDirectory();
        git.Runner.Check(["git", "init", "--quiet", $"--object-format={format}", repository.Path], git.Temporary);
        var file = Path.Combine(repository.Path, "file.txt");
        File.WriteAllText(file, "contents\n");

        var expected = git.Runner.Check(["git", "hash-object", file], repository.Path).Trim();

        Assert.Equal(format, Git.Open(repository.Path, git.Runner).ObjectFormat());
        Assert.Equal(expected, ContentAudit.ObjectId(Encoding.UTF8.GetBytes("contents\n"), format == "sha256"));
    }

    [Theory]
    [InlineData("""{"content-audit-allow": []}""", "npr.json setting \"content-audit-allow\" must be a non-empty array of package paths or globs, such as [\"build/*.props\"].")]
    [InlineData("""{"content-audit-allow": "build/*"}""", "npr.json setting \"content-audit-allow\" must be a non-empty array of package paths or globs, such as [\"build/*.props\"].")]
    [InlineData("""{"content-audit-allow": [1]}""", "npr.json setting \"content-audit-allow\" must be a non-empty array of package paths or globs, such as [\"build/*.props\"].")]
    [InlineData("""{"content-audit-allow": ["build//a"]}""", "npr.json setting \"content-audit-allow\" must be paths inside the package with forward slashes, without . or .. segments, not \"build//a\".")]
    [InlineData("""{"content-audit-allow": [""]}""", "npr.json setting \"content-audit-allow\" must be a non-empty array of package paths or globs, such as [\"build/*.props\"].")]
    [InlineData("""{"content-audit-allow": ["/build/a.props"]}""", "npr.json setting \"content-audit-allow\" must be paths inside the package with forward slashes, without . or .. segments, not \"/build/a.props\".")]
    [InlineData("""{"content-audit-allow": ["build/../a"]}""", "npr.json setting \"content-audit-allow\" must be paths inside the package with forward slashes, without . or .. segments, not \"build/../a\".")]
    [InlineData("""{"content-audit-allow": ["build\\a"]}""", "npr.json setting \"content-audit-allow\" must be paths inside the package with forward slashes, without . or .. segments, not \"build\\a\".")]
    [InlineData("""{"content-audit-allow": ["build/[a"]}""", "npr.json setting \"content-audit-allow\" \"build/[a\" has a [ without a matching ].")]
    public void RejectsInvalidAllowances(string json, string message) => Assert.Equal(message, Assert.Throws<ReleaseException>(() => NprConfig.Parse(json)).Message);

    [Fact]
    public void ParsesAllowances() => Assert.Equal(["build/*.props", "**/*.g.cs"], NprConfig.Parse("""{"content-audit-allow": ["build/*.props", "**/*.g.cs"]}""").ContentAuditAllow);

    public void Dispose() => git.Dispose();

    private PackageFile Package(params (string Name, string Contents)[] entries)
    {
        var path = Path.Combine(git.Temporary, "Example.Widget.1.2.3.nupkg");
        File.Delete(path);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("Example.Widget.nuspec").Open()))
            {
                writer.Write("<package><metadata><id>Example.Widget</id><version>1.2.3</version></metadata></package>");
            }

            foreach (var (name, contents) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(contents);
            }
        }

        return PackageFile.Read(path);
    }
}

/// <summary>
/// Releases whose packages have files that do not come from Git.
/// </summary>
public sealed class ReleaseEngineContentAuditTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    public ReleaseEngineContentAuditTests()
    {
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        fixture.Commit("Widget/Example.Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <None Include=\"../out/Example.Widget.props\" Pack=\"true\" PackagePath=\"build/\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("out/Example.Widget.props", "<Project />\n");
    }

    [Fact]
    public void StopsBeforeTaggingAPackageWithAGeneratedFile()
    {
        var error = fixture.Fails(ReleaseMode.Prepare);

        Assert.Equal("Example.Widget.1.2.3.nupkg has files that are neither build output nor in Git at the release commit, nor downloaded. Commit them, or list generated files in \"content-audit-allow\" in npr.json:\nbuild/Example.Widget.props", error.Message);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
    }

    [Fact]
    public void ReleasesCommittedReadmeIconAndLicense()
    {
        fixture.Commit("README.md", "# Example Widget\n");
        fixture.Commit("LICENSE", "MIT\n");
        fixture.Commit("icon.png", "not really a picture\n");
        fixture.Commit("Widget/Example.Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <PackageReadmeFile>README.md</PackageReadmeFile>\n    <PackageLicenseFile>LICENSE</PackageLicenseFile>\n    <PackageIcon>icon.png</PackageIcon>\n    <IncludeSymbols>true</IncludeSymbols>\n    <SymbolPackageFormat>snupkg</SymbolPackageFormat>\n  </PropertyGroup>\n  <ItemGroup>\n    <None Include=\"../README.md;../LICENSE;../icon.png\" Pack=\"true\" PackagePath=\"/\" />\n    <None Include=\"../out/Example.Widget.props\" Pack=\"true\" PackagePath=\"buildTransitive/\" />\n  </ItemGroup>\n</Project>\n");

        var result = fixture.Run(ReleaseMode.Prepare, new NprConfig { Validation = [], ContentAuditAllow = ["buildTransitive/Example.Widget.props"] });

        Assert.Contains(result.Packages, package => package.FileName.EndsWith(".snupkg", StringComparison.Ordinal));
    }

    [Fact]
    public void ReleasesAnAllowedGeneratedFile()
    {
        var result = fixture.Run(ReleaseMode.Prepare, new NprConfig { Validation = [], ContentAuditAllow = ["build/*.props"] });

        Assert.Equal("v1.2.3", result.Tag);
    }

    public void Dispose() => fixture.Dispose();
}
