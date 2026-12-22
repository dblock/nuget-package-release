using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NuGetPackageRelease.Tests;

public sealed class DownloadsTests : IDisposable
{
    private readonly GitFixture git = new();
    private readonly SimulatedServices services = new(new SimulatedRegistry(), new SimulatedReleaseHost());
    private readonly HttpClient http;
    private readonly List<string> progress = [];
    private readonly long run = SimulatedReleaseHost.DefaultRun;
    private bool inActions = true;

    public DownloadsTests()
    {
        http = new HttpClient(services);
        git.Write(".gitignore", "downloads/\n");
        git.Git.CommitFiles("Ignore downloads.", [".gitignore"]);
    }

    private SimulatedReleaseHost GitHub => services.GitHub;

    private string Temporary => Path.Combine(git.Temporary, "temporary");

    [Fact]
    public void ParsesEachKindOfEntry()
    {
        var config = Configuration.Parse($$"""
            {"download": [
              {"artifact": "binary-*", "into": "downloads/a"},
              {"release": "v1.0.0", "asset": "*.zip", "into": "downloads/b"},
              {"url": "https://files.example.com/tools/tool%201.zip?x=1", "sha256": "{{new string('A', 64)}}", "into": "downloads/c"},
              {"url": "https://files.example.com/latest/", "sha256": "{{new string('b', 64)}}", "name": "tool", "into": "downloads/c"}
            ]}
            """);
        Assert.Equal(new ArtifactDownload("binary-*", "downloads/a"), config.Download[0]);
        Assert.Equal(new ReleaseAssetDownload("v1.0.0", "*.zip", "downloads/b"), config.Download[1]);
        Assert.Equal(new UrlDownload(new Uri("https://files.example.com/tools/tool%201.zip?x=1"), new string('a', 64), "tool 1.zip", "downloads/c"), config.Download[2]);
        Assert.Equal(new UrlDownload(new Uri("https://files.example.com/latest/"), new string('b', 64), "tool", "downloads/c"), config.Download[3]);
    }

    [Theory]
    [InlineData("""{"download": []}""", "npr.json setting \"download\" must be a non-empty array of downloads, such as [{\"artifact\": \"binary-*\", \"into\": \"artifacts/downloads\"}].")]
    [InlineData("""{"download": ["binary"]}""", "npr.json setting \"download\" item 1 must be an object, such as {\"artifact\": \"binary-*\", \"into\": \"artifacts/downloads\"}.")]
    [InlineData("""{"download": [{"artifact": "a", "into": "downloads", "unknown": "x"}]}""", "npr.json setting \"download\" item 1 has an unknown setting \"unknown\".")]
    [InlineData("""{"download": [{"artifact": "a", "artifact": "b", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 sets \"artifact\" more than once.")]
    [InlineData("""{"download": [{"artifact": 1, "into": "downloads"}]}""", "npr.json setting \"download\" item 1 \"artifact\" must be a non-empty string.")]
    [InlineData("""{"download": [{"artifact": "a"}]}""", "npr.json setting \"download\" item 1 needs \"into\", the directory that receives the files.")]
    [InlineData("""{"download": [{"artifact": "a", "into": "../out"}]}""", "npr.json setting \"download\" item 1 \"into\" must be a relative directory inside the repository with forward slashes, outside .git and without . or .. segments, not \"../out\".")]
    [InlineData("""{"download": [{"artifact": "a", "into": "/tmp/out"}]}""", "npr.json setting \"download\" item 1 \"into\" must be a relative directory inside the repository with forward slashes, outside .git and without . or .. segments, not \"/tmp/out\".")]
    [InlineData("""{"download": [{"artifact": "a", "into": ".GIT/out"}]}""", "npr.json setting \"download\" item 1 \"into\" must be a relative directory inside the repository with forward slashes, outside .git and without . or .. segments, not \".GIT/out\".")]
    [InlineData("""{"download": [{"artifact": "a", "into": "out\\in"}]}""", "npr.json setting \"download\" item 1 \"into\" must be a relative directory inside the repository with forward slashes, outside .git and without . or .. segments, not \"out\\in\".")]
    [InlineData("""{"download": [{"into": "downloads"}]}""", "npr.json setting \"download\" item 1 must have exactly one of \"artifact\", \"release\", or \"url\".")]
    [InlineData("""{"download": [{"artifact": "a", "release": "v1", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 must have exactly one of \"artifact\", \"release\", or \"url\".")]
    [InlineData("""{"download": [{"artifact": "a", "asset": "b", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 with \"artifact\" takes only \"artifact\", \"into\", not \"asset\".")]
    [InlineData("""{"download": [{"artifact": "a[", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 \"artifact\" \"a[\" has a [ without a matching ].")]
    [InlineData("""{"download": [{"release": "v1", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 needs \"asset\", the name or glob of the release assets.")]
    [InlineData("""{"download": [{"release": "v1", "asset": "a", "name": "b", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 with \"release\" takes only \"release\", \"asset\", \"into\", not \"name\".")]
    [InlineData("""{"download": [{"release": "v1\u0001", "asset": "a", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 \"release\" must be a tag.")]
    [InlineData("""{"download": [{"url": "http://files.example.com/a", "sha256": "aa", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 \"url\" must be an HTTPS URL without credentials or a fragment.")]
    [InlineData("""{"download": [{"url": "https://user:secret@files.example.com/a", "sha256": "aa", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 \"url\" must be an HTTPS URL without credentials or a fragment.")]
    [InlineData("""{"download": [{"url": "https://files.example.com/a#b", "sha256": "aa", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 \"url\" must be an HTTPS URL without credentials or a fragment.")]
    [InlineData("""{"download": [{"url": "files.example.com/a", "sha256": "aa", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 \"url\" must be an HTTPS URL without credentials or a fragment.")]
    [InlineData("""{"download": [{"url": "https://files.example.com/a", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 needs \"sha256\", the SHA-256 of the file as 64 hexadecimal digits.")]
    [InlineData("""{"download": [{"url": "https://files.example.com/a", "sha256": "xyz", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 needs \"sha256\", the SHA-256 of the file as 64 hexadecimal digits.")]
    [InlineData("""{"download": [{"url": "https://files.example.com/a", "asset": "b", "into": "downloads"}]}""", "npr.json setting \"download\" item 1 with \"url\" takes only \"url\", \"sha256\", \"name\", \"into\", not \"asset\".")]
    public void RejectsInvalidEntries(string json, string message) => Assert.Equal(message, Assert.Throws<ReleaseException>(() => Configuration.Parse(json)).Message);

    [Theory]
    [InlineData("https://files.example.com/", null, "npr.json setting \"download\" item 1 needs \"name\", because its URL does not end in a file name.")]
    [InlineData("https://files.example.com/a%2Fb", null, "npr.json setting \"download\" item 1 needs \"name\", because its URL does not end in a file name.")]
    [InlineData("https://files.example.com/a", "../b", "npr.json setting \"download\" item 1 \"name\" must be a file name, not \"../b\".")]
    [InlineData("https://files.example.com/a", "c:b", "npr.json setting \"download\" item 1 \"name\" must be a file name, not \"c:b\".")]
    [InlineData("https://files.example.com/a", "..", "npr.json setting \"download\" item 1 \"name\" must be a file name, not \"..\".")]
    public void RejectsUnusableNames(string url, string? name, string message)
    {
        var named = name is null ? string.Empty : $", \"name\": \"{name}\"";
        var json = $$"""{"download": [{"url": "{{url}}", "sha256": "{{new string('a', 64)}}"{{named}}, "into": "downloads"}]}""";
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Configuration.Parse(json)).Message);
    }

    [Fact]
    public void AllowsDownloadsWithoutAssetsOrAnPackageCommand()
    {
        Assert.Single(Configuration.Parse("""{"download": [{"artifact": "a", "into": "downloads"}]}""").Download);
        Assert.Null(Configuration.Parse("""{"download": [{"artifact": "a", "into": "downloads"}], "assets": ["downloads/*"], "artifact-check-command": ["make"]}""").PackageCommand);
    }

    [Fact]
    public void ExtractsMatchingArtifactsOfTheRun()
    {
        GitHub.AddArtifact("binary-linux", Zip(("widget-linux", "linux"), ("docs/", null), ("docs/README.md", "read me")));
        GitHub.AddArtifact("binary-windows", Zip(("widget-windows.exe", "windows")));
        GitHub.AddArtifact("other", Zip(("other", "other")));
        GitHub.AddArtifact("npr-release-1000-1", Zip(("release.bundle", "bundle")));

        Download(new ArtifactDownload("*", "downloads/binaries"));

        var directory = Path.Combine(git.Path, "downloads", "binaries");
        Assert.Equal("linux", File.ReadAllText(Path.Combine(directory, "widget-linux")));
        Assert.Equal("windows", File.ReadAllText(Path.Combine(directory, "widget-windows.exe")));
        Assert.Equal("read me", File.ReadAllText(Path.Combine(directory, "docs", "README.md")));
        Assert.False(File.Exists(Path.Combine(directory, "release.bundle")));
        Assert.Contains("Downloaded the artifact binary-linux into downloads/binaries.", progress);

        // The API gets the token, and signed storage never does.
        Assert.Equal(["/artifacts/1", "/artifacts/2", "/artifacts/3"], GitHub.StorageRequests);
        Assert.False(Directory.Exists(Temporary));
    }

    [Fact]
    public void MatchesAnExactArtifactName()
    {
        GitHub.AddArtifact("binary", Zip(("a", "a")));
        GitHub.AddArtifact("binary-2", Zip(("b", "b")));

        Download(new ArtifactDownload("binary", "downloads"));

        Assert.Equal(["a"], Directory.GetFiles(Path.Combine(git.Path, "downloads")).Select(Path.GetFileName));
    }

    [Fact]
    public void ReadsEveryPageOfArtifacts()
    {
        for (var index = 0; index < 150; index++)
        {
            GitHub.AddArtifact($"other-{index}", Zip(("x", "x")));
        }

        GitHub.AddArtifact("binary", Zip(("widget", "widget")));

        Download(new ArtifactDownload("binary", "downloads"));

        Assert.True(File.Exists(Path.Combine(git.Path, "downloads", "widget")));
        Assert.Equal(2, GitHub.Requests.Count(request => request.StartsWith("GET actions/runs/1000/artifacts", StringComparison.Ordinal)));
    }

    [Fact]
    public void RejectsArtifactsThatCannotBeTrusted()
    {
        var artifact = GitHub.AddArtifact("binary", Zip(("widget", "widget")));
        var entry = new ArtifactDownload("binary*", "downloads");

        artifact.Run = 999;
        Assert.Equal("GitHub listed the artifact binary of another workflow run.", Fails(entry));
        artifact.Run = run;

        artifact.Expired = true;
        Assert.Equal("The artifact binary has expired.", Fails(entry));
        artifact.Expired = false;

        artifact.Size = 0;
        Assert.Equal($"The artifact binary is empty or larger than {FileDownloader.Limit} bytes.", Fails(entry));
        artifact.Size = artifact.Bytes.Length;

        artifact.Digest = $"sha256:{new string('0', 64)}";
        Assert.Equal("The artifact binary differs from the size or digest that GitHub lists.", Fails(entry));
        artifact.Digest = null;

        GitHub.AddArtifact("binary", Zip(("widget", "again")));
        Assert.Equal("This workflow run has more than one artifact named binary. Upload artifacts with overwrite: true.", Fails(entry));
    }

    [Fact]
    public void DownloadsAnArtifactWithoutADigest()
    {
        GitHub.AddArtifact("binary", Zip(("widget", "widget"))).Digest = null;
        Download(new ArtifactDownload("binary", "downloads"));
        Assert.True(File.Exists(Path.Combine(git.Path, "downloads", "widget")));
    }

    [Fact]
    public void RejectsAnArtifactPatternWithoutMatches()
    {
        GitHub.AddArtifact("binary", Zip(("widget", "widget")), run: 999);
        GitHub.AddArtifact("npr-release-1000-1", Zip(("release.bundle", "bundle")));

        Assert.Equal("No artifact of this workflow run matches \"*\".", Fails(new ArtifactDownload("*", "downloads")));
    }

    [Fact]
    public void NeedsAWorkflowRunOnlyForArtifacts()
    {
        inActions = false;
        GitHub.AddAsset(GitHub.AddRelease("v1.0.0"), "tool.zip", Encoding.UTF8.GetBytes("tool"));

        Download(new ReleaseAssetDownload("v1.0.0", "tool.zip", "downloads"));

        Assert.Equal("Artifact downloads need a GitHub Actions run, with GITHUB_RUN_ID and GITHUB_REPOSITORY.", Fails(new ArtifactDownload("a", "downloads/other")));
    }

    [Theory]
    [InlineData("../escape", "The artifact binary has the unsafe path ../escape.")]
    [InlineData("/absolute", "The artifact binary has the unsafe path /absolute.")]
    [InlineData("a/../../escape", "The artifact binary has the unsafe path a/../../escape.")]
    [InlineData("a\\b", "The artifact binary has the unsafe path a\\b.")]
    [InlineData("c:/b", "The artifact binary has the unsafe path c:/b.")]
    public void RejectsUnsafeZipPaths(string path, string message)
    {
        GitHub.AddArtifact("binary", Zip((path, "x")));
        Assert.Equal(message, Fails(new ArtifactDownload("binary", "downloads")));
        Assert.False(File.Exists(Path.Combine(git.Path, "escape")));
    }

    [Fact]
    public void RejectsZipEntriesThatAreNotRegularFiles()
    {
        // A symbolic link has the Unix file type 0xA000 in the high bits of the external attributes.
        GitHub.AddArtifact("binary", Zip(("link", "/etc/passwd", unchecked((int)0xA1FF0000))));
        Assert.Equal("The artifact binary has link, which is not a regular file or directory.", Fails(new ArtifactDownload("binary", "downloads")));
    }

    [Fact]
    public void AcceptsRegularFilesWithUnixModes()
    {
        GitHub.AddArtifact("binary", Zip(("widget", "widget", unchecked((int)0x81ED0000)), ("bin/", null, 0x41ED0000)));
        Download(new ArtifactDownload("binary", "downloads"));
        Assert.True(File.Exists(Path.Combine(git.Path, "downloads", "widget")));
    }

    [Fact]
    public void RejectsAnArtifactThatIsNotAZip()
    {
        GitHub.AddArtifact("binary", Encoding.UTF8.GetBytes("not a zip"));
        Assert.Equal("The artifact binary is not a valid ZIP.", Fails(new ArtifactDownload("binary", "downloads")));
    }

    [Fact]
    public void NeverOverwritesAFile()
    {
        GitHub.AddArtifact("binary-a", Zip(("widget", "a")));
        GitHub.AddArtifact("binary-b", Zip(("widget", "b")));

        Assert.Equal("Two downloads write downloads/widget.", Fails(new ArtifactDownload("binary-*", "downloads")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(git.Path, "downloads", "widget")));
    }

    [Fact]
    public void NeverWritesThroughADownloadedFile()
    {
        GitHub.AddArtifact("binary-a", Zip(("widget", "a")));
        GitHub.AddArtifact("binary-b", Zip(("widget/inner", "b")));

        Assert.Equal("Two downloads write downloads/widget/inner.", Fails(new ArtifactDownload("binary-*", "downloads")));
    }

    [Fact]
    public void NeverWritesBelowADownloadedFile()
    {
        GitHub.AddArtifact("binary-a", Zip(("widget", "a")));
        GitHub.AddArtifact("binary-b", Zip(("widget/a/b", "b")));

        Assert.Equal("Two downloads write downloads/widget/a/b.", Fails(new ArtifactDownload("binary-*", "downloads")));
    }

    [Fact]
    public void BoundsWhatAnArtifactExpandsTo()
    {
        GitHub.AddArtifact("binary", Zip(("a", "12345"), ("b", "67890")));
        var error = Assert.Throws<ReleaseException>(() => new FileDownloader(http, () => GitHub.Client(http), () => (GitHub.Client(http), run)) { ExtractLimit = 9 }
            .Download(git.Path, [new ArtifactDownload("binary", "downloads")], Temporary, git.Runner, progress.Add));
        Assert.Equal("The artifact binary expands to more than 9 bytes.", error.Message);
    }

    [Fact]
    public void WaitsForGitHubToFindAListedArtifact()
    {
        GitHub.AddArtifact("binary", Zip(("a", "a")));
        var misses = 2;
        GitHub.Fail = request => request.RequestUri!.AbsolutePath.EndsWith("/zip", StringComparison.Ordinal) && misses-- > 0 ? System.Net.HttpStatusCode.NotFound : null;
        List<TimeSpan> sleeps = [];

        new FileDownloader(http, () => GitHub.Client(http), () => (GitHub.Client(http), run)) { Sleep = sleeps.Add }
            .Download(git.Path, [new ArtifactDownload("binary", "downloads")], Temporary, git.Runner, progress.Add);

        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], sleeps);
        Assert.True(File.Exists(Path.Combine(git.Path, "downloads", "a")));
    }

    [Fact]
    public void NeverRetriesANotFoundFromTheSignedStorage()
    {
        using var handler = new FakeHandler
        {
            Respond = request => request.RequestUri!.AbsolutePath.EndsWith("/zip", StringComparison.Ordinal)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.Found) { Headers = { Location = new Uri("https://storage.example.com/artifacts/1") } }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound),
        };
        using var client = new HttpClient(handler);
        var github = new GitHubClient(client, "example/widget", "token", SimulatedReleaseHost.Api);
        List<TimeSpan> sleeps = [];

        var error = Assert.Throws<ReleaseException>(() => github.DownloadArtifact(1, Path.Combine(git.Temporary, "artifact.zip"), FileDownloader.Limit, sleeps.Add));

        Assert.Equal("GET https://storage.example.com/artifacts/1 failed with 404 Not Found.", error.Message);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Empty(sleeps);
    }

    [Fact]
    public void ExplainsAForbiddenArtifactDownload()
    {
        GitHub.AddArtifact("binary", Zip(("a", "a")));
        GitHub.Fail = request => request.RequestUri!.AbsolutePath.EndsWith("/zip", StringComparison.Ordinal) ? System.Net.HttpStatusCode.Forbidden : null;
        Assert.Equal("GET https://api.example.com/repos/example/widget/actions/artifacts/1/zip failed with 403 Forbidden. Artifact downloads need the actions: read permission.", Fails(new ArtifactDownload("binary", "downloads")));
    }

    [Fact]
    public void AcceptsEntriesBuiltInCode()
    {
        services.WebFiles["/tool.zip"] = Encoding.UTF8.GetBytes("tool");
        Directory.CreateDirectory(Temporary);
        File.WriteAllText(Path.Combine(Temporary, "1"), "left by a stopped run");

        Download(new UrlDownload(new Uri(SimulatedServices.Web, "tool.zip"), Sha256("tool").ToUpperInvariant(), "tool.zip", "downloads"));

        Assert.True(File.Exists(Path.Combine(git.Path, "downloads", "tool.zip")));
        Assert.Equal("A download into downloads/other needs a file name, not \"../escape\".", Fails(new UrlDownload(new Uri(SimulatedServices.Web, "tool.zip"), Sha256("tool"), "../escape", "downloads/other")));
        Assert.False(File.Exists(Path.Combine(git.Path, "downloads", "escape")));
    }

    [Fact]
    public void UsesAClientThatDoesNotFollowRedirectsByDefault()
    {
        var host = new NprHost();
        Assert.NotSame(host.Http, host.DownloadHttp);
        var custom = host with { Http = http };
        Assert.Same(http, custom.DownloadHttp);
    }

    [Fact]
    public void DownloadsSeveralEntriesOfTheSameRun()
    {
        GitHub.AddArtifact("binary-a", Zip(("a", "a")));
        GitHub.AddArtifact("binary-b", Zip(("b", "b")));

        Download(new ArtifactDownload("binary-a", "downloads/a"), new ArtifactDownload("binary-b", "downloads/b"));

        Assert.True(File.Exists(Path.Combine(git.Path, "downloads", "b", "b")));
    }

    [Fact]
    public void RejectsAnArtifactWithAnotherSize()
    {
        var artifact = GitHub.AddArtifact("binary", Zip(("widget", "widget")));
        artifact.Size++;
        Assert.Equal("The artifact binary differs from the size or digest that GitHub lists.", Fails(new ArtifactDownload("binary", "downloads")));
    }

    [Fact]
    public void NeverOverwritesAFileFromAnotherSource()
    {
        GitHub.AddArtifact("binary", Zip(("tool.zip", "artifact")));
        GitHub.AddAsset(GitHub.AddRelease("v1.0.0"), "tool.zip", Encoding.UTF8.GetBytes("asset"));

        var error = Fails(new ArtifactDownload("binary", "downloads"), new ReleaseAssetDownload("v1.0.0", "tool.zip", "downloads"));

        Assert.Equal("Two downloads write downloads/tool.zip.", error);
    }

    [Fact]
    public void ChecksEveryDirectoryBeforeDownloading()
    {
        GitHub.AddArtifact("binary", Zip(("widget", "widget")));
        git.Write("downloads/full/old.txt", "old");

        var error = Fails(new ArtifactDownload("binary", "downloads/empty"), new ArtifactDownload("binary", "downloads/full"));

        Assert.Equal("The download directory downloads/full must be empty or absent. Remove it to retry a failed download.", error);
        Assert.Empty(GitHub.Requests);
        Assert.False(Directory.Exists(Path.Combine(git.Path, "downloads", "empty")));
    }

    [Fact]
    public void AcceptsAnEmptyDirectory()
    {
        GitHub.AddArtifact("binary", Zip(("widget", "widget")));
        Directory.CreateDirectory(Path.Combine(git.Path, "downloads"));
        Download(new ArtifactDownload("binary", "downloads"));
        Assert.True(File.Exists(Path.Combine(git.Path, "downloads", "widget")));
    }

    [Fact]
    public void NeedsADirectoryThatGitIgnores()
    {
        Assert.Equal("The download directory tracked must be ignored by Git, for example with artifacts/ in .gitignore.", Fails(new ArtifactDownload("binary", "tracked")));
        Assert.Empty(GitHub.Requests);
    }

    [Fact]
    public void RejectsADirectoryThroughAFile()
    {
        git.Write("downloads/file", "file");
        Assert.Equal("The download directory downloads/file/in must not pass through a file or a symbolic link.", Fails(new ArtifactDownload("binary", "downloads/file/in")));
    }

    [Fact]
    public void RejectsADirectoryThroughALink()
    {
        using var outside = new TemporaryDirectory();
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(git.Path, "downloads"), outside.Path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not allow creating symbolic links.");
        }

        Assert.Equal("The download directory downloads/in must not pass through a file or a symbolic link.", Fails(new ArtifactDownload("binary", "downloads/in")));
    }

    [Fact]
    public void ReportsAFailedIgnoreCheck()
    {
        var runner = new ProcessRunner(new Dictionary<string, string?>(git.Runner.Environment) { ["GIT_DIR"] = Path.Combine(git.Temporary, "missing") });
        var error = Assert.Throws<ReleaseException>(() => Downloader().Download(git.Path, [new ArtifactDownload("binary", "downloads")], Temporary, runner, progress.Add));
        Assert.StartsWith("git check-ignore --quiet -- downloads/npr-download failed", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("release/1.0")]
    public void DownloadsMatchingAssetsOfAPublishedRelease(string tag)
    {
        var release = GitHub.AddRelease(tag);
        GitHub.AddAsset(release, "tool-linux.zip", Encoding.UTF8.GetBytes("linux"));
        GitHub.AddAsset(release, "tool-windows.zip", Encoding.UTF8.GetBytes("windows"));
        GitHub.AddAsset(release, "notes.txt", Encoding.UTF8.GetBytes("notes"));

        Download(new ReleaseAssetDownload(tag, "tool-*.zip", "downloads"));

        Assert.Equal(["tool-linux.zip", "tool-windows.zip"], Directory.GetFiles(Path.Combine(git.Path, "downloads")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("linux", File.ReadAllText(Path.Combine(git.Path, "downloads", "tool-linux.zip")));
        Assert.Contains($"GET releases/tags/{Uri.EscapeDataString(tag)}", GitHub.Requests);
        Assert.All(GitHub.StorageRequests, request => Assert.DoesNotContain("token", request, StringComparison.Ordinal));
        Assert.Equal(2, GitHub.StorageRequests.Count);
    }

    [Fact]
    public void ReadsEveryPageOfReleaseAssets()
    {
        var release = GitHub.AddRelease("v1.0.0");
        for (var index = 0; index < 120; index++)
        {
            GitHub.AddAsset(release, $"tool-{index:D3}.zip", Encoding.UTF8.GetBytes($"{index}"));
        }

        Download(new ReleaseAssetDownload("v1.0.0", "tool-11?.zip", "downloads"));

        Assert.Equal(10, Directory.GetFiles(Path.Combine(git.Path, "downloads")).Length);
    }

    [Fact]
    public void RejectsReleasesAndAssetsThatCannotBeUsed()
    {
        var entry = new ReleaseAssetDownload("v1.0.0", "tool.zip", "downloads");
        Assert.Equal("example/widget has no published release v1.0.0.", Fails(entry));

        var release = GitHub.AddRelease("v1.0.0", draft: true);
        Assert.Equal("example/widget has no published release v1.0.0.", Fails(entry));
        release.Draft = false;

        Assert.Equal("No asset of the release v1.0.0 matches \"tool.zip\".", Fails(entry));

        var asset = GitHub.AddAsset(release, "tool.zip", Encoding.UTF8.GetBytes("tool"));
        asset.State = "starter";
        Assert.Equal($"The asset tool.zip of the release v1.0.0 is incomplete or larger than {FileDownloader.Limit} bytes.", Fails(entry));
        asset.State = "uploaded";

        asset.Digest = $"sha256:{new string('0', 64)}";
        Assert.Equal("The asset tool.zip of the release v1.0.0 differs from the size or digest that GitHub lists.", Fails(entry));

        release.Assets.Remove("tool.zip");
        GitHub.AddAsset(release, "tool:zip", Encoding.UTF8.GetBytes("tool"));
        Assert.Equal("The release v1.0.0 has an asset with the unsafe name tool:zip.", Fails(entry with { Name = "tool?zip" }));
    }

    [Fact]
    public void NeedsAGitHubRepositoryForReleases()
    {
        var downloader = new FileDownloader(http, () => throw new ReleaseException("No repository."), () => throw new ReleaseException("No run."));
        var error = Assert.Throws<ReleaseException>(() => downloader.Download(git.Path, [new ReleaseAssetDownload("v1", "a", "downloads")], Temporary, git.Runner, progress.Add));
        Assert.Equal("No repository.", error.Message);
    }

    [Fact]
    public void DownloadsAFileWithItsSha256WithoutCredentials()
    {
        services.WebFiles["/tools/tool.zip"] = Encoding.UTF8.GetBytes("tool");
        services.WebRedirects["/latest"] = "https://files.example.com/mirror";
        services.WebRedirects["/mirror"] = "/tools/tool.zip";

        Download(new UrlDownload(new Uri(SimulatedServices.Web, "latest"), Sha256("tool"), "tool.zip", "downloads"));

        Assert.Equal("tool", File.ReadAllText(Path.Combine(git.Path, "downloads", "tool.zip")));
        Assert.Equal(["/latest", "/mirror", "/tools/tool.zip"], services.WebRequests);
        Assert.Contains("Downloaded tool.zip into downloads.", progress);
    }

    [Fact]
    public void RejectsAFileWithAnotherSha256()
    {
        services.WebFiles["/tool.zip"] = Encoding.UTF8.GetBytes("changed");
        var error = Fails(new UrlDownload(new Uri(SimulatedServices.Web, "tool.zip"), Sha256("tool"), "tool.zip", "downloads"));
        Assert.Equal($"The download tool.zip has the SHA-256 {Sha256("changed")}, not the sha256 {Sha256("tool")}.", error);
        Assert.False(File.Exists(Path.Combine(git.Path, "downloads", "tool.zip")));
    }

    [Fact]
    public void FollowsOnlyHttpsRedirects()
    {
        services.WebRedirects["/tool.zip"] = "http://files.example.com/tool.zip";
        var error = Fails(new UrlDownload(new Uri(SimulatedServices.Web, "tool.zip"), Sha256("tool"), "tool.zip", "downloads"));
        Assert.Equal("GET https://files.example.com/tool.zip redirected to http://files.example.com/tool.zip, which is not an HTTPS URL without credentials.", error);
    }

    [Fact]
    public void FollowsAtMostFiveRedirects()
    {
        for (var index = 0; index < 6; index++)
        {
            services.WebRedirects[$"/hop{index}"] = $"/hop{index + 1}";
        }

        services.WebFiles["/hop6"] = Encoding.UTF8.GetBytes("tool");
        var error = Fails(new UrlDownload(new Uri(SimulatedServices.Web, "hop0"), Sha256("tool"), "tool", "downloads"));
        Assert.Equal("GET https://files.example.com/hop5 redirected more than 5 times.", error);

        Download(new UrlDownload(new Uri(SimulatedServices.Web, "hop1"), Sha256("tool"), "tool", "downloads/five"));
    }

    [Fact]
    public void ReportsFailedRequests()
    {
        Assert.Equal("GET https://files.example.com/missing failed with 404 Not Found.", Fails(new UrlDownload(new Uri(SimulatedServices.Web, "missing?token=secret"), Sha256("tool"), "tool", "downloads")));

        services.WebRedirects["/nowhere"] = string.Empty;
        Assert.Equal("GET https://files.example.com/nowhere redirected without a location.", Fails(new UrlDownload(new Uri(SimulatedServices.Web, "nowhere"), Sha256("tool"), "tool", "downloads")));

        var offline = new FileDownloader(new HttpClient(new FailingHandler()), () => throw new InvalidOperationException(), () => throw new InvalidOperationException());
        var error = Assert.Throws<ReleaseException>(() => offline.Download(git.Path, [new UrlDownload(new Uri("https://files.example.com/a"), Sha256("a"), "a", "downloads")], Temporary, git.Runner, progress.Add));
        Assert.Equal("GET https://files.example.com/a failed: offline", error.Message);
    }

    [Fact]
    public void BoundsTheSize()
    {
        services.WebFiles["/big"] = new byte[11];
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "big");
        var error = Assert.Throws<ReleaseException>(() => FileDownloader.Save(http, new HttpRequestMessage(HttpMethod.Get, new Uri(SimulatedServices.Web, "big")), path, 10));
        Assert.Equal("GET https://files.example.com/big is larger than 10 bytes.", error.Message);

        services.WebFiles["/small"] = new byte[10];
        Assert.Equal(10, FileDownloader.Save(http, new HttpRequestMessage(HttpMethod.Get, new Uri(SimulatedServices.Web, "small")), Path.Combine(temporary.Path, "small"), 10).Size);
    }

    [Fact]
    public void BoundsTheSizeWithoutALength()
    {
        using var unbounded = new HttpClient(new StreamingHandler(new byte[11]));
        using var temporary = new TemporaryDirectory();
        var error = Assert.Throws<ReleaseException>(() => FileDownloader.Save(unbounded, new HttpRequestMessage(HttpMethod.Get, new Uri(SimulatedServices.Web, "big")), Path.Combine(temporary.Path, "big"), 10));
        Assert.Equal("GET https://files.example.com/big is larger than 10 bytes.", error.Message);
    }

    [Fact]
    public void RejectsAnInvalidListing()
    {
        using var handler = new FakeHandler { Respond = request => FakeHandler.Json("""{"artifacts": "none"}""") };
        using var client = new HttpClient(handler);
        var github = new GitHubClient(client, "example/widget", "token", SimulatedReleaseHost.Api);
        var error = Assert.Throws<ReleaseException>(() => github.RunArtifacts(1));
        Assert.Equal("https://api.example.com/repos/example/widget/actions/runs/1/artifacts?per_page=100&page=1 did not return a list.", error.Message);
    }

    [Theory]
    [InlineData("""{"id": 1}""")]
    [InlineData("""{"id": 1.5}""")]
    [InlineData("not json")]
    public void RejectsAnInvalidArtifact(string json)
    {
        using var handler = new FakeHandler { Respond = request => FakeHandler.Json(json) };
        using var client = new HttpClient(handler);
        var github = new GitHubClient(client, "example/widget", "token", SimulatedReleaseHost.Api);
        var error = Assert.Throws<ReleaseException>(() => github.Artifact(1));
        Assert.Equal("GET https://api.example.com/repos/example/widget/actions/artifacts/1 returned an artifact that is not valid JSON.", error.Message);
    }

    public void Dispose()
    {
        http.Dispose();
        services.Dispose();
        git.Dispose();
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static byte[] Zip(params (string Name, string? Contents)[] entries) => Zip([.. entries.Select(entry => (entry.Name, entry.Contents, 0))]);

    private static byte[] Zip(params (string Name, string? Contents, int Attributes)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, contents, attributes) in entries)
            {
                var entry = archive.CreateEntry(name);
                entry.ExternalAttributes = attributes;
                if (contents is not null)
                {
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write(contents);
                }
            }
        }

        return stream.ToArray();
    }

    private FileDownloader Downloader() => new(
        http,
        () => GitHub.Client(http),
        () => inActions ? (GitHub.Client(http), run) : throw new ReleaseException("Artifact downloads need a GitHub Actions run, with GITHUB_RUN_ID and GITHUB_REPOSITORY."));

    private void Download(params Download[] entries) => Downloader().Download(git.Path, entries, Temporary, git.Runner, progress.Add);

    private string Fails(params Download[] entries) => Assert.Throws<ReleaseException>(() => Download(entries)).Message;

    // Answers with a body of unknown length.
    private sealed class StreamingHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new StreamContent(new MemoryStream(bytes));
            content.Headers.ContentLength = null;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content };
        }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("offline");

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("offline");
    }
}
