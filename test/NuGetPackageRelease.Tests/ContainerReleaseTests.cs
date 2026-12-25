using System.Diagnostics;
using System.Net;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Releases and commands with <c>containers</c>.
/// </summary>
public sealed class ContainerReleaseTests : IDisposable
{
    private const string Json = """
        {"validation": [], "destinations": ["nuget", "github", "container"], "package-command": ["git", "--version"], "artifact-check-command": ["git", "--version"], "assets": ["out/*"],
         "containers": [{"registry": "registry.example.com", "repository": "example/widget", "images": ["widget-*.tar"],
                         "auth": "variables", "username-variable": "NPR_TEST_USER", "token-variable": "NPR_TEST_TOKEN"}]}
        """;

    private readonly ReleaseFixture fixture = new();
    private readonly FakeContainerRegistry registry = new();

    public ContainerReleaseTests()
    {
        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        Directory.CreateDirectory(Path.Combine(fixture.Git.Path, "out"));
        File.WriteAllBytes(Path.Combine(fixture.Git.Path, "out", "widget-amd64.tar"), ImageArchive.Save());
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
    }

    private static Configuration Config => Configuration.Parse(Json);

    private ReleaseOptions Options(Configuration? config = null) => fixture.Options(config ?? Config) with { Containers = new ContainerPublisher((_, _) => registry) };

    private ReleaseResult Run(ReleaseMode mode = ReleaseMode.Release, Configuration? config = null) => new ReleaseEngine(Options(config)).Run(mode);

    [Fact]
    public void PublishesTheImagesAfterTheGitHubRelease()
    {
        var released = false;
        registry.BeforeWrite = _ => released = fixture.GitHub.Releases.ContainsKey("v1.2.3");

        Run();

        Assert.True(released);
        Assert.True(registry.Manifests.ContainsKey("latest"));
        Assert.Contains("Pushed registry.example.com/example/widget:1.2.3.", fixture.Progress);
    }

    [Fact]
    public void StopsBeforeTheTagWhenTheVersionIsTaken()
    {
        registry.Tag("1.2.3", "sha256:other");

        var error = Assert.Throws<ReleaseException>(() => Run());

        Assert.Contains("a published version is never replaced.", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Feed.Requests);
        Assert.Empty(registry.Writes);
    }

    [Fact]
    public void ChecksWithoutWritingWhenPreparing()
    {
        Run(ReleaseMode.Prepare);

        Assert.True(registry.Reads > 0);
        Assert.Empty(registry.Writes);
    }

    [Fact]
    public void PublishesNothingInAPublishPhaseWithoutTheLogin()
    {
        var artifacts = Path.Combine(fixture.Git.Temporary, "npr-release");
        new ReleaseEngine(Options() with { ArtifactDirectory = artifacts }).Run(ReleaseMode.PreparePhase);
        var handler = new FakeHandler();
        using var http = new HttpClient(handler);

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { ArtifactDirectory = artifacts, Containers = new ContainerPublisher(_ => null, http) }).Run(ReleaseMode.PublishPhase));

        Assert.EndsWith("\nregistry.example.com/example/widget: Set NPR_TEST_USER and NPR_TEST_TOKEN to log in to the registry.", error.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
        Assert.Empty(fixture.Feed.Packages);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Empty(fixture.GitHub.Releases);
    }

    [Fact]
    public void FinishesTheRegistriesOnARerun()
    {
        registry.BeforeWrite = write => _ = write == "manifest latest" ? throw new ReleaseException("The registry manifest upload failed with HTTP 500.") : 0;
        Assert.Throws<ReleaseException>(() => Run());
        registry.BeforeWrite = _ => { };
        registry.Writes.Clear();

        Run();

        Assert.Equal(["manifest latest"], registry.Writes);
    }

    [Fact]
    public void PublishesNoImageForAPrerelease()
    {
        new ReleaseEngine(Options() with { Version = ReleaseVersion.Parse("1.3.0-rc.1") }).Run(ReleaseMode.Release);

        Assert.Equal(0, registry.Reads);
        Assert.Empty(registry.Writes);
        Assert.Contains("1.3.0-rc.1 is a prerelease, so no container image is published.", fixture.Progress);
    }

    [Fact]
    public void NeedsAPublisherAndAGitHubRelease()
    {
        Assert.Equal("containers needs a container publisher in the release options.", Assert.Throws<ReleaseException>(() => new ReleaseEngine(fixture.Options(Config)).Run(ReleaseMode.Release)).Message);
        Assert.Equal("Container publication follows the GitHub Release, and this release has none, because the repository is not on GitHub.", Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { Host = null }).Run(ReleaseMode.Release)).Message);
    }

    [Fact]
    public void ReadsTheTagsInAPreflight()
    {
        registry.Tag("1.2.3", "sha256:other");

        var checks = new ReleaseEngine(Options()).Preflight().Checks;

        Assert.Contains("registry.example.com/example/widget already has 1.2.3, so the release succeeds only if it builds the same images.", checks);
        Assert.Empty(registry.Writes);
    }

    [Fact]
    public void SkipsTheRegistriesInAPreflightOfAPrerelease()
    {
        var checks = new ReleaseEngine(Options() with { Version = ReleaseVersion.Parse("1.3.0-rc.1") }).Preflight().Checks;

        Assert.Contains("1.3.0-rc.1 publishes no container image, so the registries were not read.", checks);
        Assert.Equal(0, registry.Reads);
    }

    [Fact]
    public void FailsAPreflightWithoutAGitHubReleaseOrAccess()
    {
        var withoutGitHub = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options() with { Host = null }).Preflight());
        registry.Unreachable = new ReleaseException("The registry requires credentials.");
        var withoutAccess = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options()).Preflight());

        Assert.Contains("Container publication follows the GitHub Release", withoutGitHub.Message, StringComparison.Ordinal);
        Assert.Contains("registry.example.com/example/widget: The registry requires credentials.", withoutAccess.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FailsBeforeTheTagWhenTheAssetsHaveNoImage()
    {
        File.Delete(Path.Combine(fixture.Git.Path, "out", "widget-amd64.tar"));
        File.WriteAllText(Path.Combine(fixture.Git.Path, "out", "widget-source.tar.gz"), "source");
        fixture.Commit("npr.json", Json);

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("No release asset matches the images of registry.example.com/example/widget.", error, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
    }

    [Fact]
    public void ReadsTheImagesOfAChannelBuildWithoutTheRegistry()
    {
        // The simulated services refuse the host of the registry, so any request to it fails the command.
        fixture.Commit("npr.json", Json.Replace("\"validation\": [],", "\"validation\": [], \"channels\": {\"next\": {}},", StringComparison.Ordinal));

        var (code, _, error) = fixture.Cli("release", "--release-version", "next", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli"));

        Assert.True(code == 0, error);
        Assert.Contains("The images of registry.example.com/example/widget are readable.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ReachesTheRegistryOfTheCommandLineThroughTheHostClient()
    {
        using var client = new HttpClient(new FakeHandler { Respond = request => new HttpResponseMessage(HttpStatusCode.Forbidden) });
        fixture.Commit("npr.json", Json);
        fixture.Environment["NPR_TEST_USER"] = "user";
        fixture.Environment["NPR_TEST_TOKEN"] = "secret";
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = NprCli.Run(["release", "--phase", "prepare", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli")], output, error, fixture.Host() with { Http = client });

        Assert.Equal(1, code);
        Assert.Contains("The registry tag listing failed with HTTP 403.", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 1, "No release asset matches the images of registry.example.com/example/widget.")]
    [InlineData(true, 0, "The images of registry.example.com/example/widget are readable.")]
    public async Task ReadsTheImagesAsAProcess(bool channel, int code, string progress)
    {
        // Nothing serves the registry, so a request to it fails the command.
        if (!channel)
        {
            File.Delete(Path.Combine(fixture.Git.Path, "out", "widget-amd64.tar"));
            File.WriteAllText(Path.Combine(fixture.Git.Path, "out", "widget-source.tar.gz"), "source");
        }

        fixture.Commit("npr.json", channel ? Json.Replace("\"validation\": [],", "\"validation\": [], \"channels\": {\"next\": {}},", StringComparison.Ordinal) : Json);
        List<string> args = [Path.Combine(AppContext.BaseDirectory, "npr.dll"), "prepare", "--root", fixture.Git.Path, "--artifact-directory", Path.Combine(fixture.Git.Temporary, "process")];
        if (channel)
        {
            args.AddRange(["--release-version", "next"]);
        }

        var start = new ProcessStartInfo("dotnet", args) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var (name, value) in fixture.Git.Runner.Environment)
        {
            start.Environment[name] = value;
        }

        start.Environment.Remove("GITHUB_ACTIONS");
        start.Environment.Remove("GITHUB_REPOSITORY");
        using var process = Process.Start(start)!;
        var token = TestContext.Current.CancellationToken;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = await process.StandardError.ReadToEndAsync(token);
        await output;
        await process.WaitForExitAsync(token);

        Assert.True(process.ExitCode == code, error);
        Assert.Contains(progress, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"destinations": ["nuget", "github", "container"]}""", "npr.json lists \"container\" in \"destinations\" without \"containers\".")]
    [InlineData("""{"containers": [{"registry": "ghcr.io", "repository": "a", "images": ["*"]}]}""", "npr.json sets \"containers\" without \"container\" in \"destinations\".")]
    [InlineData("""{"destinations": ["nuget", "github", "container"], "containers": [{"registry": "ghcr.io", "repository": "a", "images": ["*"]}]}""", "npr.json sets \"containers\", which needs \"github\" in \"destinations\", and \"assets\" that provide the image files.")]
    public void RejectsContainersAsAProcess(string json, string message)
    {
        using var directory = new TemporaryDirectory();
        directory.Write("npr.json", json);
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "npr.dll"), "prepare", "--root", directory.Path]) { RedirectStandardError = true, RedirectStandardOutput = true };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.Equal(1, process.ExitCode);
        Assert.Empty(output);
        Assert.Equal(message, error.Trim());
    }

    [Theory]
    [InlineData("""[]""", "must be a non-empty array of objects.")]
    [InlineData("""["a"]""", "entry 1 must be an object.")]
    [InlineData("""[{"registry": "ghcr.io", "repository": "a"}]""", "needs \"registry\", \"repository\", and \"images\".")]
    [InlineData("""[{"registry": "https://ghcr.io"}]""", "must be a registry host, such as ghcr.io.")]
    [InlineData("""[{"registry": "user@ghcr.io"}]""", "must be a registry host, such as ghcr.io.")]
    [InlineData("""[{"repository": "Owner/widget"}]""", "such as owner/widget.")]
    [InlineData("""[{"repository": "a/../b"}]""", "such as owner/widget.")]
    [InlineData("""[{"images": []}]""", "must be a non-empty array of globs over asset names.")]
    [InlineData("""[{"images": ["["]}]""", "has a [ without a matching ].")]
    [InlineData("""[{"auth": "token"}]""", "must be \"github-token\" or \"variables\".")]
    [InlineData("""[{"other": 1}]""", "has an unknown setting \"other\".")]
    [InlineData("""[{"auth": "variables", "auth": "variables"}]""", "sets \"auth\" more than once.")]
    [InlineData("""[{"registry": "a.io", "repository": "a", "images": ["*"], "token-variable": "T"}]""", "only with \"auth\": \"variables\".")]
    [InlineData("""[{"registry": "a.io", "repository": "a", "images": ["*"], "auth": "variables", "username-variable": "U"}]""", "needs \"username-variable\" and \"token-variable\".")]
    [InlineData("""[{"registry": "ghcr.io", "repository": "a", "images": ["*"]}, {"registry": "GHCR.io", "repository": "a", "images": ["*"]}]""", "lists GHCR.io/a more than once.")]
    public void RejectsBadEntries(string containers, string message)
    {
        var error = Assert.Throws<ReleaseException>(() => Configuration.Parse($$"""{"containers": {{containers}}}"""));

        Assert.StartsWith("npr.json setting \"containers\"", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("registry.example.com", null)]
    [InlineData("ghrc.io", null)]
    [InlineData("ghcr.io.example.com", "github-token")]
    [InlineData("containers.ghcr.io", null)]
    [InlineData("ghcr.io.", null)]
    [InlineData("ghcr.io:443", "github-token")]
    [InlineData("ghcr.io:5000", null)]
    public void KeepsTheGitHubTokenFromOtherRegistries(string registry, string? auth)
    {
        var login = auth is null ? string.Empty : $", \"auth\": \"{auth}\"";

        var error = Assert.Throws<ReleaseException>(() => Configuration.Parse($$"""{"containers": [{"registry": "{{registry}}", "repository": "a", "images": ["*"]{{login}}}]}"""));

        Assert.Equal($"npr.json setting \"containers\" entry 1 can't use \"github-token\" with {registry}, because it is only for ghcr.io. Set \"auth\": \"variables\".", error.Message);
    }

    [Theory]
    [InlineData("ghcr.io", "")]
    [InlineData("GHCR.io", ", \"auth\": \"github-token\"")]
    [InlineData("registry.example.com:5000", ", \"auth\": \"variables\", \"username-variable\": \"U\", \"token-variable\": \"T\"")]
    public void TakesTheGitHubTokenForGhcrAndVariablesForAnyRegistry(string registry, string login)
    {
        var config = Configuration.Parse($$"""{"destinations": ["nuget", "github", "container"], "package-command": ["a"], "artifact-check-command": ["b"], "assets": ["out/*"], "containers": [{"registry": "{{registry}}", "repository": "a", "images": ["*"]{{login}}}]}""");

        Assert.Equal(registry, config.Containers[0].Registry);
    }

    [Theory]
    [InlineData(ReleaseMode.Release)]
    [InlineData(ReleaseMode.PreparePhase)]
    [InlineData(ReleaseMode.PublishPhase)]
    [InlineData(null)]
    public void RefusesTheGitHubTokenFromCodeBeforeAnythingRuns(ReleaseMode? mode)
    {
        var entry = Config.Containers[0] with { Auth = ContainerAuth.GitHubToken };
        var engine = new ReleaseEngine(Options(Config with { Containers = [entry] }));

        var error = Assert.Throws<ReleaseException>(() =>
        {
            if (mode is { } run)
            {
                engine.Run(run);
            }
            else
            {
                engine.Preflight();
            }
        });

        Assert.StartsWith("The container entry registry.example.com/example/widget can't use \"github-token\"", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Progress);
        Assert.Empty(fixture.Feed.Requests);
        Assert.Equal((0, 0), (registry.Reads, registry.Writes.Count));
    }

    [Fact]
    public void ReadsBothLogins()
    {
        var github = Configuration.Parse(Json.Replace("registry.example.com", "ghcr.io", StringComparison.Ordinal)
            .Replace(", \"username-variable\": \"NPR_TEST_USER\", \"token-variable\": \"NPR_TEST_TOKEN\"", string.Empty, StringComparison.Ordinal)
            .Replace("\"auth\": \"variables\"", "\"auth\": \"github-token\"", StringComparison.Ordinal));

        Assert.Equal((ContainerAuth.Variables, "NPR_TEST_USER", "NPR_TEST_TOKEN"), (Config.Containers[0].Auth, Config.Containers[0].UsernameVariable, Config.Containers[0].TokenVariable));
        Assert.Equal(ContainerAuth.GitHubToken, github.Containers[0].Auth);
    }

    [Fact]
    public void RejectsContainersInAChannel() =>
        Assert.Equal("npr.json setting \"channels\" channel \"next\" setting \"destinations\" must list one or more of \"nuget\" and \"github\", such as [\"github\"].", Assert.Throws<ReleaseException>(() => Configuration.Parse("""{"channels": {"next": {"destinations": ["container"]}}}""")).Message);

    public void Dispose() => fixture.Dispose();
}
