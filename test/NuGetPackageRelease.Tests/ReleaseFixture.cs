namespace NuGetPackageRelease.Tests;

/// <summary>
/// A repository with one library, a bare remote, a simulated nuget.org, and a simulated GitHub, for whole releases.
/// </summary>
internal sealed class ReleaseFixture : IDisposable
{
    private static readonly Lazy<string> Framework = new(() => $"net{new ProcessRunner().Check(["dotnet", "--version"], System.IO.Path.GetTempPath()).Split('.')[0]}.0");

    private readonly HttpClient feedClient;
    private readonly HttpClient gitHubClient;
    private readonly HttpClient servicesClient;
    private int runs;

    public ReleaseFixture(string? changelog = Changelog)
    {
        Git = new GitFixture();
        Runner = new ProcessRunner(new Dictionary<string, string?>(Git.Runner.Environment)
        {
            ["NUGET_PACKAGES"] = System.IO.Path.Combine(Git.Temporary, "nuget"),
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        });
        Write(".gitignore", "bin/\nobj/\n");
        Write("nuget.config", "<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        Write("Directory.Build.props", $"<Project>\n  <PropertyGroup>\n    <Version>1.2.3</Version>\n    <TargetFramework>{Framework.Value}</TargetFramework>\n    <Authors>Example</Authors>\n    <Description>An example.</Description>\n  </PropertyGroup>\n</Project>\n");
        Write("Widget/Example.Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <IncludeSymbols>true</IncludeSymbols>\n    <SymbolPackageFormat>snupkg</SymbolPackageFormat>\n  </PropertyGroup>\n</Project>\n");
        Write("Example.slnx", "<Solution>\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n</Solution>\n");
        Write("Widget/Widget.cs", "namespace Example;\n\npublic static class Widget\n{\n    public static string Name => \"widget\";\n}\n");
        if (changelog is not null)
        {
            Write("CHANGELOG.md", changelog);
        }

        Git.Run("add", "--all");
        Git.Run("commit", "--quiet", "-m", "Add a widget.");
        Git.Git.Push("origin", "master");
        feedClient = new HttpClient(Feed);
        gitHubClient = new HttpClient(GitHub);
        servicesClient = new HttpClient(new Services(this));
    }

    public const string Changelog = "# Changelog\n\n## 1.2.3 (Next)\n\n- A widget.\n- Your contribution here.\n\n## 1.2.2 (2026/01/02)\n\n- Initial release.\n";

    public static ReleaseVersion Version { get; } = ReleaseVersion.Parse("1.2.3");

    public static DateTimeOffset Now { get; } = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public GitFixture Git { get; }

    public ProcessRunner Runner { get; }

    public FakeFeed Feed { get; } = new();

    public FakeGitHub GitHub { get; } = new();

    public List<string> Progress { get; } = [];

    public List<TimeSpan> Sleeps { get; } = [];

    public int ApiKeyCalls { get; private set; }

    /// <summary>
    /// The environment variables the command line sees.
    /// </summary>
    public Dictionary<string, string?> Environment { get; } = new() { ["GH_TOKEN"] = "github-token", ["NUGET_API_KEY"] = "api-key" };

    /// <summary>
    /// Requests for a GitHub Actions OpenID Connect token.
    /// </summary>
    public List<string> TokenRequests { get; } = [];

    /// <summary>
    /// The artifact directory of the latest run.
    /// </summary>
    public string Artifacts => System.IO.Path.Combine(Git.Temporary, $"artifacts-{runs}");

    public string Write(string relative, string contents) => Git.Write(relative, contents);

    public string Read(string relative) => File.ReadAllText(System.IO.Path.Combine(Git.Path, relative)).ReplaceLineEndings("\n");

    /// <summary>
    /// Reads a file at a revision of the remote.
    /// </summary>
    public string Remote(string revision, string relative) => Git.Runner.Check(["git", "--git-dir", Git.Remote, "show", $"{revision}:{relative}"], Git.Temporary).ReplaceLineEndings("\n");

    /// <summary>
    /// The subject of a commit in the remote.
    /// </summary>
    public string Subject(string revision) => Git.Runner.Check(["git", "--git-dir", Git.Remote, "log", "-1", "--format=%s", revision], Git.Temporary).Trim();

    /// <summary>
    /// Options for a new run, with a new artifact directory.
    /// </summary>
    public ReleaseOptions Options(NprConfig? config = null, ReleaseHooks? hooks = null)
    {
        runs++;
        return new ReleaseOptions
        {
            Root = Git.Path,
            ArtifactDirectory = Artifacts,
            Config = config ?? new NprConfig { Validation = [] },
            Runner = Runner,
            Identity = GitFixture.Identity,
            NuGet = Feed.Client(feedClient),
            ApiKey = () =>
            {
                ApiKeyCalls++;
                return "api-key";
            },
            GitHub = GitHub.Client(gitHubClient),
            ConsumerSources = [],
            Clock = new FixedClock(Now),
            Sleep = Sleeps.Add,
            Progress = Progress.Add,
            Hooks = hooks ?? new ReleaseHooks(),
        };
    }

    /// <summary>
    /// A host that sends nuget.org, GitHub, and token requests to the simulations, and never runs <c>gh</c>.
    /// </summary>
    public NprHost Host(string? workingDirectory = null) => new()
    {
        Environment = name => Environment.GetValueOrDefault(name),
        WorkingDirectory = workingDirectory ?? Git.Path,
        Runner = Runner,
        Http = servicesClient,
        NuGetSource = FakeFeed.Source,
        NuGetFlatContainer = FakeFeed.FlatContainer,
        GitHubApi = FakeGitHub.Api,
        GitHubUploads = FakeGitHub.Uploads,
        GhAuthToken = ["git", "no-such-command"],
        ConsumerSources = [],
        Clock = new FixedClock(Now),
        Sleep = Sleeps.Add,
    };

    /// <summary>
    /// Runs the command line from the repository with <see cref="Host"/>.
    /// </summary>
    public (int Code, string Output, string Error) Cli(params string[] args) => CliIn(Git.Path, args);

    /// <summary>
    /// Runs npr from a working directory with the simulated services and returns its exit code and output.
    /// </summary>
    public (int Code, string Output, string Error) CliIn(string workingDirectory, params string[] args)
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        var code = NprCli.Run(args, output, error, Host(workingDirectory));
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>
    /// Commits and pushes a file, so a release starts from a clean tree at the remote tip.
    /// </summary>
    public void Commit(string relative, string contents)
    {
        Write(relative, contents);
        Git.Run("add", relative);
        Git.Run("commit", "--quiet", "-m", $"Add {relative}.");
        Git.Git.Push("origin", "master");
    }

    public ReleaseResult Run(ReleaseMode mode = ReleaseMode.Release, NprConfig? config = null, ReleaseHooks? hooks = null) => new ReleaseEngine(Options(config, hooks)).Run(mode);

    public ReleaseException Fails(ReleaseMode mode = ReleaseMode.Release, NprConfig? config = null, ReleaseHooks? hooks = null) =>
        Assert.Throws<ReleaseException>(() => Run(mode, config, hooks));

    public void Dispose()
    {
        feedClient.Dispose();
        gitHubClient.Dispose();
        servicesClient.Dispose();
        Git.Dispose();
    }

    private sealed class Services(ReleaseFixture fixture) : HttpMessageHandler
    {
        public static Uri Token { get; } = new("https://token.example.com/");

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            if (host == Token.Host)
            {
                fixture.TokenRequests.Add($"{request.RequestUri.PathAndQuery} {request.Headers.Authorization}");
                return FakeHandler.Json("""{"value":"oidc-token"}""");
            }

            HttpMessageHandler target = host == FakeFeed.Source.Host ? fixture.Feed : fixture.GitHub;
            using var invoker = new HttpMessageInvoker(target, disposeHandler: false);
            return invoker.Send(request, cancellationToken);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
