using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Whole releases through the command line that download files into the packages and the release assets.
/// </summary>
public sealed class NprCliDownloadTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    public NprCliDownloadTests()
    {
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        fixture.Environment["GITHUB_RUN_ID"] = "1000";
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
    }

    private string ArtifactDirectory => Path.Combine(fixture.Git.Temporary, "cli-artifacts");

    [Fact]
    public void AttachesArtifactsOfTheRunAsReleaseAssets()
    {
        fixture.GitHub.AddArtifact("binary-windows", Zip("widget-windows.exe", "windows"));
        fixture.GitHub.AddArtifact("binary-macos", Zip("widget-macos", "macos"));
        fixture.Commit("npr.json", """{"validation": [], "download": [{"artifact": "binary-*", "into": "out/binaries"}], "artifact-check-command": ["git", "--version"], "assets": ["out/binaries/*"]}""");

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        var release = fixture.GitHub.Releases["v1.2.3"];
        Assert.Equal(["Example.Widget-1.2.3.assets.json", "Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", "widget-macos", "widget-windows.exe"], release.Assets.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("windows", Encoding.UTF8.GetString(release.Assets["widget-windows.exe"].Bytes));
        Assert.Contains("Downloaded the artifact binary-windows into out/binaries.", error, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(3, json.RootElement.GetProperty("assets").GetArrayLength());
        Assert.All(fixture.GitHub.StorageRequests, request => Assert.DoesNotContain("token", request, StringComparison.Ordinal));
    }

    [Fact]
    public void PacksAssetsOfAnEarlierRelease()
    {
        fixture.GitHub.AddAsset(fixture.GitHub.AddRelease("native/1.0"), "libwidget.so", Encoding.UTF8.GetBytes("native"));
        fixture.Commit("Widget/Example.Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <None Include=\"../out/native/*\" Pack=\"true\" PackagePath=\"runtimes/linux-x64/native/\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Commit("npr.json", """{"validation": [], "download": [{"release": "native/1.0", "asset": "*.so", "into": "out/native"}]}""");

        var (code, _, error) = fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        using var package = ZipFile.OpenRead(Path.Combine(ArtifactDirectory, "packages", "Example.Widget.1.2.3.nupkg"));
        using var reader = new StreamReader(package.GetEntry("runtimes/linux-x64/native/libwidget.so")!.Open());
        Assert.Equal("native", reader.ReadToEnd());
        Assert.False(Directory.Exists(Path.Combine(ArtifactDirectory, "downloads")));
    }

    [Fact]
    public void DownloadsAFileWithoutGitHub()
    {
        fixture.Environment.Clear();
        fixture.Services.WebFiles["/tool.txt"] = Encoding.UTF8.GetBytes("tool");
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("tool")));
        fixture.Commit("npr.json", $$"""{"validation": [], "download": [{"url": "https://files.example.com/tool.txt", "sha256": "{{sha256}}", "into": "out/tools"}]}""");

        var (code, _, error) = fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory);

        Assert.True(code == 0, error);
        Assert.Equal("tool", fixture.Read("out/tools/tool.txt"));
    }

    [Fact]
    public void ReportsAMissingWorkflowRunForArtifacts()
    {
        fixture.Environment.Remove("GITHUB_RUN_ID");
        fixture.Commit("npr.json", """{"validation": [], "download": [{"artifact": "binary", "into": "out/binaries"}]}""");

        var (code, _, error) = fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Contains("Artifact downloads need a GitHub Actions run, with GITHUB_RUN_ID and GITHUB_REPOSITORY.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAMissingRepositoryForReleases()
    {
        fixture.Environment.Remove("GITHUB_ACTIONS");
        fixture.Commit("npr.json", """{"validation": [], "download": [{"release": "v1.0.0", "asset": "*", "into": "out/previous"}]}""");

        var (code, _, error) = fixture.Cli("prepare", "--artifact-directory", ArtifactDirectory);

        Assert.Equal(1, code);
        Assert.Contains("Release downloads need a GitHub repository. Set \"github-repository\" in npr.json.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void NeedsADownloaderInTheEngine()
    {
        var error = fixture.Fails(ReleaseMode.Prepare, new Configuration { Validation = [], Download = [new ArtifactDownload("binary", "out")] });
        Assert.Equal("download needs a downloader in the release options.", error.Message);
    }

    [Fact]
    public void ChecksTheDownloadDirectoriesBeforeValidation()
    {
        // The validation command would fail, so the error shows that the directory was checked first.
        var config = new Configuration { Validation = [["git", "no-such-command"]], Download = [new ArtifactDownload("binary", "tracked")] };
        var error = fixture.Fails(ReleaseMode.Prepare, config);
        Assert.Equal("The download directory tracked must be ignored by Git, for example with artifacts/ in .gitignore.", error.Message);
        Assert.Empty(fixture.GitHub.Requests);
    }

    public void Dispose() => fixture.Dispose();

    private static byte[] Zip(string name, string contents)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(contents);
        }

        return stream.ToArray();
    }
}
