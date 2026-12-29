using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases that build, keep, check, and attach project-built release assets.
/// </summary>
public sealed class ReleaseEngineAssetsTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    public ReleaseEngineAssetsTests()
    {
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
    }

    private string BuildLog => Path.Combine(fixture.Git.Temporary, "build.txt");

    private string CheckLog => Path.Combine(fixture.Git.Temporary, "check.txt");

    private Configuration Config => new()
    {
        Validation = [],
        PackageCommand = Build("widget"),
        ArtifactCheckCommand = Check(),
        Assets = ["out/*.zip", "out/sub/SHA256SUMS"],
    };

    [Fact]
    public void AttachesTheAssetsAndTheirInventory()
    {
        var result = fixture.Run(config: Config);

        var release = fixture.GitHub.Releases["v1.2.3"];
        Assert.Equal(["Example.Widget-1.2.3.assets.json", "Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg", "SHA256SUMS", "widget.zip"], release.Assets.Keys.Order(StringComparer.Ordinal));
        var retained = Path.Combine(fixture.Artifacts, "assets");
        Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Git.Path, "out", "widget.zip")), release.Assets["widget.zip"].Bytes);
        Assert.Equal(File.ReadAllBytes(Path.Combine(retained, "widget.zip")), release.Assets["widget.zip"].Bytes);
        Assert.Equal(File.ReadAllBytes(Path.Combine(retained, "Example.Widget-1.2.3.assets.json")), release.Assets["Example.Widget-1.2.3.assets.json"].Bytes);
        using var inventory = JsonDocument.Parse(release.Assets["Example.Widget-1.2.3.assets.json"].Bytes);
        Assert.Equal("Example.Widget", inventory.RootElement.GetProperty("name").GetString());
        Assert.Equal("1.2.3", inventory.RootElement.GetProperty("version").GetString());
        Assert.Equal(result.Commit, inventory.RootElement.GetProperty("commit").GetString());
        Assert.Equal(["SHA256SUMS", "widget.zip"], inventory.RootElement.GetProperty("assets").EnumerateArray().Select(asset => asset.GetProperty("name").GetString()));
        Assert.Equal(["SHA256SUMS", "widget.zip", "Example.Widget-1.2.3.assets.json"], result.Assets.Select(asset => asset.Name));
        Assert.All(result.Assets, asset => Assert.Matches("^[0-9a-f]{64}$", asset.Sha256));

        // The package command runs on the release commit with its identity and the source date of the commit it was made from, and the check sees the retained copies.
        var epoch = fixture.Git.Git.CommitTime($"{result.Commit}^");
        Assert.Equal($"1.2.3 {result.Commit} {epoch} 1.2.3", File.ReadAllText(BuildLog).Trim());
        Assert.Equal([File.ReadAllText(Path.Combine(retained, "widget.zip")).Trim(), $"{retained} 1.2.3 {result.Commit}", retained], File.ReadAllLines(CheckLog).Select(line => line.Trim()));
        Assert.Contains("Built and checked the release assets SHA256SUMS, widget.zip.", fixture.Progress);
        Assert.Empty(fixture.Git.Git.Status());
    }

    [Fact]
    public void PreparesAndChecksTheAssetsWithoutAttachingThem()
    {
        var result = fixture.Run(ReleaseMode.Prepare, Config);

        Assert.Equal(3, result.Assets.Count);
        Assert.True(File.Exists(Path.Combine(fixture.Artifacts, "assets", "widget.zip")));
        Assert.True(File.Exists(Path.Combine(fixture.Artifacts, "assets", "Example.Widget-1.2.3.assets.json")));
        Assert.True(File.Exists(CheckLog));
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void ReleasesWithoutAssetsAsBefore()
    {
        var result = fixture.Run();

        Assert.Empty(result.Assets);
        Assert.False(Directory.Exists(Path.Combine(fixture.Artifacts, "assets")));
        Assert.Equal(2, fixture.GitHub.Releases["v1.2.3"].Assets.Count);
    }

    [Fact]
    public void ReusesMatchingAssetsOnARerun()
    {
        fixture.GitHub.Fail = request => request.RequestUri!.Query.Contains("widget.zip", StringComparison.Ordinal) ? System.Net.HttpStatusCode.InternalServerError : null;
        fixture.Fails(config: Config);
        fixture.GitHub.Fail = request => null;
        var sums = fixture.GitHub.Releases["v1.2.3"].Assets["SHA256SUMS"].Id;

        fixture.Run(config: Config);

        Assert.Equal(5, fixture.GitHub.Releases["v1.2.3"].Assets.Count);
        Assert.Equal(sums, fixture.GitHub.Releases["v1.2.3"].Assets["SHA256SUMS"].Id);
    }

    [Fact]
    public void NeverReplacesADifferentAssetOnARerun()
    {
        fixture.GitHub.Fail = request => request.RequestUri!.Query.Contains("assets.json", StringComparison.Ordinal) ? System.Net.HttpStatusCode.InternalServerError : null;
        fixture.Fails(config: Config);
        fixture.GitHub.Fail = request => null;
        var before = fixture.GitHub.Releases["v1.2.3"].Assets["widget.zip"].Bytes;

        var error = fixture.Fails(config: Config with { PackageCommand = Build("rebuilt") });

        Assert.Equal("The GitHub Release v1.2.3 already has an asset widget.zip with other contents, and npr never replaces a release asset. Build the same file again, or delete the asset on GitHub if it is wrong, and run the release again.", error.Message);
        Assert.Equal(before, fixture.GitHub.Releases["v1.2.3"].Assets["widget.zip"].Bytes);
        Assert.False(fixture.GitHub.Releases["v1.2.3"].Assets.ContainsKey("Example.Widget-1.2.3.assets.json"));
    }

    [Fact]
    public void StopsWhenThePackageCommandChangesTheRepository()
    {
        var error = fixture.Fails(config: Config with { PackageCommand = Shell("echo changed > README.md", "echo changed> README.md") });

        Assert.StartsWith("The package-command changed files in the repository. Write its output to a directory that Git ignores:\n M README.md", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Empty(fixture.Feed.Requests);
    }

    [Theory]
    [InlineData("build")]
    [InlineData("validate")]
    public void StopsWhenACommandCommits(string step)
    {
        string[] commit = ["git", "commit", "--quiet", "--allow-empty", "-m", "A command."];

        var error = fixture.Fails(config: step == "build" ? Config with { ArtifactCheckCommand = commit } : Config with { Validation = [commit] });

        Assert.StartsWith($"A command of the {step} step moved HEAD from ", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Empty(fixture.Feed.Requests);
    }

    [Fact]
    public void StopsWhenTheCheckChangesTheRepository()
    {
        var error = fixture.Fails(config: Config with { ArtifactCheckCommand = Shell("echo changed > NEW.md", "echo changed> NEW.md") });

        Assert.StartsWith("The artifact-check-command changed files in the repository.", error.Message, StringComparison.Ordinal);
        Assert.Contains("?? NEW.md", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StopsWhenTheCheckChangesARetainedAsset()
    {
        var error = fixture.Fails(config: Config with { ArtifactCheckCommand = Shell("echo changed > \"$NPR_ASSET_DIRECTORY/widget.zip\"", "echo changed> %NPR_ASSET_DIRECTORY%\\widget.zip") });

        Assert.Equal($"The retained release asset {Path.Combine(fixture.Artifacts, "assets", "widget.zip")} changed after it was built.", error.Message);
        Assert.Empty(fixture.Feed.Requests);
    }

    [Fact]
    public void StopsWhenARetainedAssetChangesBeforeHosting()
    {
        var hooks = new LifecycleHooks().Before(ReleaseStep.Host, _ => File.AppendAllText(Path.Combine(fixture.Artifacts, "assets", "widget.zip"), "changed"));

        var error = fixture.Fails(config: Config, hooks: hooks);

        Assert.EndsWith("widget.zip changed after it was built.", error.Message, StringComparison.Ordinal);
        Assert.False(fixture.GitHub.Releases.ContainsKey("v1.2.3"));
    }

    [Fact]
    public void StopsWhenTheCheckFails()
    {
        var error = fixture.Fails(config: Config with { ArtifactCheckCommand = ["git", "no-such-command"] });

        Assert.StartsWith("git no-such-command failed", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
    }

    [Fact]
    public void RejectsAnAssetNamedLikeAPackage()
    {
        var error = fixture.Fails(config: Config with { Assets = ["out/*.zip", "out/*.nupkg"], PackageCommand = Shell("mkdir -p out && echo x > out/a.zip && echo x > out/Example.Widget.1.2.3.nupkg", "mkdir out & echo x> out\\a.zip & echo x> out\\Example.Widget.1.2.3.nupkg") });

        Assert.Equal("The release asset out/Example.Widget.1.2.3.nupkg has the same name as a package, the inventory, or the recovery bundle of the release.", error.Message);
    }

    [Fact]
    public void ReportsAssetsInTheCommandLineResult()
    {
        fixture.Commit("npr.json", """{"validation": [], "package-command": ["git", "--version"], "artifact-check-command": ["git", "--version"], "assets": ["out/*.zip"]}""");
        fixture.Write("out/widget.zip", "widget");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli-artifacts"));

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var assets = json.RootElement.GetProperty("assets").EnumerateArray().ToList();
        Assert.Equal(["widget.zip", "Example.Widget-1.2.3.assets.json"], assets.Select(asset => asset.GetProperty("name").GetString()));
        Assert.Equal(6, assets[0].GetProperty("size").GetInt64());
        Assert.Matches("^[0-9a-f]{64}$", assets[0].GetProperty("sha256").GetString());
        Assert.Equal(4, fixture.GitHub.Releases["v1.2.3"].Assets.Count);
    }

    public void Dispose() => fixture.Dispose();

    private static IReadOnlyList<string> Shell(string unix, string windows) => OperatingSystem.IsWindows() ? ["cmd", "/c", windows] : ["sh", "-c", unix];

    // Writes out/widget.zip and out/sub/SHA256SUMS, and logs the release identity that the command sees.
    private IReadOnlyList<string> Build(string contents) => OperatingSystem.IsWindows()
        ? ["cmd", "/c", $"mkdir out\\sub & echo {contents}> out\\widget.zip & echo sums> out\\sub\\SHA256SUMS & echo %NPR_RELEASE_VERSION% %NPR_RELEASE_COMMIT% %SOURCE_DATE_EPOCH% {{release-version}}> {BuildLog}"]
        : ["sh", "-c", $"mkdir -p out/sub && echo {contents} > out/widget.zip && echo sums > out/sub/SHA256SUMS && echo \"$NPR_RELEASE_VERSION $NPR_RELEASE_COMMIT $SOURCE_DATE_EPOCH $1\" > \"$0\"", BuildLog, "{release-version}"];

    // Logs a retained asset, the variables, and the expanded directory placeholder.
    private IReadOnlyList<string> Check() => OperatingSystem.IsWindows()
        ? ["cmd", "/c", $"type %NPR_ASSET_DIRECTORY%\\widget.zip> {CheckLog} & echo %NPR_ASSET_DIRECTORY% %NPR_RELEASE_VERSION% %NPR_RELEASE_COMMIT%>> {CheckLog} & echo {{artifact-directory}}>> {CheckLog}"]
        : ["sh", "-c", "cat \"$NPR_ASSET_DIRECTORY/widget.zip\" > \"$0\" && echo \"$NPR_ASSET_DIRECTORY $NPR_RELEASE_VERSION $NPR_RELEASE_COMMIT\" >> \"$0\" && echo \"$1\" >> \"$0\"", CheckLog, "{artifact-directory}"];
}
