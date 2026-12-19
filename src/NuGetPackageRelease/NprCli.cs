using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease;

/// <summary>
/// The npr command line.
/// </summary>
public static class NprCli
{
    /// <summary>
    /// The usage text.
    /// </summary>
    public const string Usage = "Usage: npr prepare|release [--root PATH] [--config FILE] [--artifact-directory PATH] [--release-version VERSION].\n       npr release --phase prepare [--root PATH] [--config FILE] [--artifact-directory PATH] [--release-version VERSION].\n       npr release --phase publish --artifact-directory PATH [--artifact-id ID] [--root PATH] [--config FILE].\n       npr preflight [--root PATH] [--config FILE] [--release-version VERSION].\n       npr verify --release-version VERSION --artifact-directory PATH [--root PATH] [--config FILE].\n       npr --help|--version.";

    /// <summary>
    /// The exit code of a usage error.
    /// </summary>
    public const int UsageError = 2;

    /// <summary>
    /// The environment variable that is 1 in a runner that npr started, so that the runner releases instead of starting itself again.
    /// </summary>
    public const string RunnerVariable = "NPR_RUNNER";

    private static readonly string[] Options = ["--root", "--config", "--artifact-directory", "--release-version", "--phase", "--artifact-id"];

    /// <summary>
    /// Runs npr with the given arguments and returns the process exit code.
    /// </summary>
    /// <param name="args">The command line arguments.</param>
    /// <param name="output">Where the JSON result is written.</param>
    /// <param name="error">Where progress and errors are written.</param>
    /// <returns>Zero on success, 1 when the release fails, and 2 on a usage error.</returns>
    public static int Run(string[] args, TextWriter output, TextWriter error) => Run(args, output, error, new NprHost());

    /// <summary>
    /// Runs npr with the given arguments and host, and returns the process exit code.
    /// </summary>
    /// <param name="args">The command line arguments.</param>
    /// <param name="output">Where the JSON result is written.</param>
    /// <param name="error">Where progress and errors are written.</param>
    /// <param name="host">The environment, services, and hooks.</param>
    /// <returns>Zero on success, 1 when the release fails, and 2 on a usage error.</returns>
    public static int Run(string[] args, TextWriter output, TextWriter error, NprHost host)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(host);

        switch (args)
        {
            case ["--version"]:
                output.WriteLine(Version);
                return 0;
            case [] or ["--help"]:
                output.WriteLine(Usage);
                return 0;
        }

        var mode = args[0] switch
        {
            "prepare" => ReleaseMode.Prepare,
            "release" => ReleaseMode.Release,
            _ => (ReleaseMode?)null,
        };
        if (mode is null && args[0] is not ("verify" or "preflight"))
        {
            return Fail(error, $"Unknown command: {args[0]}.");
        }

        var values = new Dictionary<string, string>();
        for (var index = 1; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--help")
            {
                output.WriteLine(Usage);
                return 0;
            }

            if (!Options.Contains(option))
            {
                return Fail(error, $"Unknown option: {option}.");
            }

            if (index + 1 == args.Length)
            {
                return Fail(error, $"{option} needs a value.");
            }

            if (!values.TryAdd(option, args[++index]))
            {
                return Fail(error, $"{option} is given more than once.");
            }
        }

        ReleaseVersion? version;
        try
        {
            version = values.TryGetValue("--release-version", out var text) ? ReleaseVersion.Parse(text) : null;
        }
        catch (ReleaseException exception)
        {
            return Fail(error, exception.Message);
        }

        if (args[0] == "preflight" && values.ContainsKey("--artifact-directory"))
        {
            return Fail(error, "preflight writes no files and takes no --artifact-directory.");
        }

        if (values.TryGetValue("--phase", out var phase))
        {
            if (args[0] != "release")
            {
                return Fail(error, "Only release takes --phase.");
            }

            mode = phase switch
            {
                "prepare" => ReleaseMode.PreparePhase,
                "publish" => ReleaseMode.PublishPhase,
                _ => null,
            };
            if (mode is null)
            {
                return Fail(error, $"--phase must be prepare or publish, not {phase}.");
            }
        }

        if (mode == ReleaseMode.PublishPhase && (version is not null || !values.ContainsKey("--artifact-directory")))
        {
            return Fail(error, "release --phase publish needs the --artifact-directory of the prepare phase, and takes no --release-version.");
        }

        long? artifactId = null;
        if (values.TryGetValue("--artifact-id", out var id))
        {
            if (mode != ReleaseMode.PublishPhase)
            {
                return Fail(error, "Only release --phase publish takes --artifact-id.");
            }

            if (!long.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            {
                return Fail(error, $"--artifact-id must be a positive number, not {id}.");
            }

            artifactId = parsed;
        }

        if (args[0] == "verify" && (version is null || !values.ContainsKey("--artifact-directory")))
        {
            return Fail(error, "verify needs --release-version and --artifact-directory.");
        }

        try
        {
            var root = Path.GetFullPath(Path.Combine(host.WorkingDirectory, values.GetValueOrDefault("--root", ".")));
            var config = NprConfig.Load(root, values.GetValueOrDefault("--config"));
            if (args[0] == "preflight")
            {
                return Preflight(root, config, version, output, error, host);
            }

            if (mode is null)
            {
                return Verify(root, config, values, version!, output, error, host);
            }

            return config.Runner is { } runner && host.Environment(RunnerVariable) != "1"
                ? Dispatch(runner, args[0], root, values, output, error, host)
                : Release(mode.Value, root, config, values, version, artifactId, output, error, host);
        }
        catch (Exception exception) when (exception is ReleaseException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    /// <summary>
    /// The informational version of npr, without source revision metadata.
    /// </summary>
    public static string Version => typeof(NprCli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static int Dispatch(IReadOnlyList<string> runner, string command, string root, Dictionary<string, string> values, TextWriter output, TextWriter error, NprHost host)
    {
        error.WriteLine($"Running {ProcessRunner.Display(runner)}.");
        string[] arguments = [command, "--root", root, .. values.Where(option => option.Key != "--root").SelectMany(option => new[] { option.Key, option.Value })];
        var result = host.Runner.Run([.. runner, .. arguments], root, new Dictionary<string, string?> { [RunnerVariable] = "1" }, error.WriteLine);
        output.Write(result.Output);
        return result.ExitCode;
    }

    private static int Release(ReleaseMode mode, string root, NprConfig config, Dictionary<string, string> values, ReleaseVersion? version, long? artifactId, TextWriter output, TextWriter error, NprHost host)
    {
        var actions = host.Environment("GITHUB_ACTIONS") == "true";
        var artifacts = values.TryGetValue("--artifact-directory", out var directory)
            ? Path.GetFullPath(Path.Combine(root, directory))
            : Path.Combine(Present(host.Environment("RUNNER_TEMP")) ?? Path.GetTempPath(), $"npr-{Guid.NewGuid():N}");

        var http = host.Http;
        var nuget = new NuGetClient(http, host.NuGetSource, host.NuGetFlatContainer);
        var publishes = mode is ReleaseMode.Release or ReleaseMode.PublishPhase;
        var github = publishes || config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes ? GitHub(config, root, actions, http, host, error) : null;
        var options = new ReleaseOptions
        {
            Root = root,
            ArtifactDirectory = artifacts,
            Config = config,
            Runner = host.Runner,
            Identity = actions ? Git.ActionsIdentity : null,
            Version = version,
            NuGet = nuget,
            ApiKey = () => NuGetCredentials.ApiKey(host.Environment, http, nuget),
            GitHub = publishes ? github : null,
            PreservedArtifact = artifactId is { } artifact ? Preserved(artifact, root, host) : null,
            RequirePreservedArtifact = actions,
            ReleaseNotes = config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes ? new GitHubReleaseNotes(github!) : null,
            Downloader = config.Download.Count > 0 ? Downloader(config, root, actions, host) : null,
            ConsumerSources = host.ConsumerSources,
            Clock = host.Clock,
            Sleep = host.Sleep,
            Progress = error.WriteLine,
            Hooks = host.Hooks,
        };

        var result = new ReleaseEngine(options).Run(mode);
        output.WriteLine(Json(mode == ReleaseMode.Prepare ? "prepare" : "release", result, artifacts, mode switch { ReleaseMode.PreparePhase => "prepare", ReleaseMode.PublishPhase => "publish", _ => null }).ToJsonString());
        return 0;
    }

    // A preflight runs no hooks, and checks only what it can without changing anything.
    private static int Preflight(string root, NprConfig config, ReleaseVersion? version, TextWriter output, TextWriter error, NprHost host)
    {
        var actions = host.Environment("GITHUB_ACTIONS") == "true";
        var nuget = new NuGetClient(host.Http, host.NuGetSource, host.NuGetFlatContainer);
        var github = GitHub(config, root, actions, host.Http, host, error);

        // Rulesets apply to the remote that a release pushes to, with or without a GitHub Release.
        var repository = config.GitHubRepository ?? RemoteRepository(config.Remote, root, host.Runner);
        var rulesets = repository is null ? null : new GitHubClient(host.Http, repository, GitHubClient.ResolveToken(host.Environment, host.Runner, root, host.GhAuthToken), host.GitHubApi, host.GitHubUploads);
        var options = new ReleaseOptions
        {
            Root = root,
            ArtifactDirectory = Path.GetTempPath(),
            Config = config,
            Runner = host.Runner,
            Identity = actions ? Git.ActionsIdentity : null,
            Version = version,
            NuGet = nuget,
            ApiKey = () => throw new ReleaseException("A preflight never publishes."),
            CredentialsCheck = () => NuGetCredentials.Check(host.Environment, host.Http, nuget),
            GitHub = github,
            Rulesets = rulesets,
            ReleaseNotes = config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes ? new GitHubReleaseNotes(github!) : null,
            Progress = error.WriteLine,
        };

        var result = new ReleaseEngine(options).Preflight();
        output.WriteLine(new JsonObject
        {
            ["operation"] = "preflight",
            ["version"] = result.Version.ToString(),
            ["tag"] = result.Tag,
            ["branch"] = result.Branch,
            ["checks"] = new JsonArray([.. result.Checks.Select(check => JsonValue.Create(check))]),
        }.ToJsonString());
        return 0;
    }

    private static int Verify(string root, NprConfig config, Dictionary<string, string> values, ReleaseVersion version, TextWriter output, TextWriter error, NprHost host)
    {
        var artifacts = Path.GetFullPath(Path.Combine(root, values["--artifact-directory"]));
        var tag = $"v{version}";
        var commit = Git.Open(root, host.Runner).RemoteTag(config.Remote, tag) ?? throw new ReleaseException($"{config.Remote} has no tag {tag}.");
        var directory = Path.Combine(artifacts, "packages");
        if (!Directory.Exists(directory))
        {
            throw new ReleaseException($"The artifact directory {artifacts} has no packages directory. Pass the artifact directory of the release.");
        }

        var packages = Packer.Read(directory, version);
        var nuget = new NuGetClient(host.Http, host.NuGetSource, host.NuGetFlatContainer);
        var downloads = Path.Combine(Path.GetTempPath(), $"npr-{Guid.NewGuid():N}");
        try
        {
            var (status, attempts) = new NuGetVerifier(nuget, host.Sleep, error.WriteLine).Verify(packages.Packages, config.VerificationAttempts, TimeSpan.FromSeconds(config.VerificationDelaySeconds), downloads);
            var result = new ReleaseResult(version, tag, commit, [.. packages.All.Select(package => new ReleasedPackage(package.Id, package.FileName, package.ContentDigest, package.IsSymbols ? "not-checked" : status == VerificationStatus.Verified ? "verified" : "not-verified"))], null, null, status, attempts);
            output.WriteLine(Json("verify", result, artifacts).ToJsonString());
            return status == VerificationStatus.Verified ? 0 : 1;
        }
        finally
        {
            if (Directory.Exists(downloads))
            {
                Directory.Delete(downloads, recursive: true);
            }
        }
    }

    private static GitHubClient? GitHub(NprConfig config, string root, bool actions, HttpClient http, NprHost host, TextWriter error)
    {
        if (!config.GitHubRelease)
        {
            return null;
        }

        var repository = config.GitHubRepository ?? (actions ? Present(host.Environment("GITHUB_REPOSITORY")) : null) ?? RemoteRepository(config.Remote, root, host.Runner);
        if (repository is null && config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes)
        {
            throw new ReleaseException($"{config.Remote} is not on GitHub, and changelog-format \"github-release-notes\" needs a GitHub repository. Set \"github-repository\" in {NprConfig.FileName}.");
        }

        if (repository is null)
        {
            error.WriteLine($"{config.Remote} is not on GitHub, so the release has no GitHub Release.");
            return null;
        }

        var token = GitHubClient.ResolveToken(host.Environment, host.Runner, root, host.GhAuthToken);
        return new GitHubClient(http, repository, token, host.GitHubApi, host.GitHubUploads);
    }

    // GitHub clients are created only when a download needs them, so a missing token or run is reported only then.
    private static FileDownloader Downloader(NprConfig config, string root, bool actions, NprHost host)
    {
        var http = host.DownloadHttp;
        GitHubClient Client(string repository) => new(http, repository, GitHubClient.ResolveToken(host.Environment, host.Runner, root, host.GhAuthToken), host.GitHubApi, host.GitHubUploads);
        return new FileDownloader(
            http,
            () => Client(config.GitHubRepository ?? (actions ? Present(host.Environment("GITHUB_REPOSITORY")) : null) ?? RemoteRepository(config.Remote, root, host.Runner)
                ?? throw new ReleaseException($"Release downloads need a GitHub repository. Set \"github-repository\" in {NprConfig.FileName}.")),
            () => actions && Present(host.Environment("GITHUB_REPOSITORY")) is { } repository && long.TryParse(host.Environment("GITHUB_RUN_ID"), System.Globalization.CultureInfo.InvariantCulture, out var run) && run > 0
                ? (Client(repository), run)
                : throw new ReleaseException("Artifact downloads need a GitHub Actions run, with GITHUB_RUN_ID and GITHUB_REPOSITORY."));
    }

    // The artifact belongs to the workflow run that npr runs in.
    private static PreservedArtifact Preserved(long id, string root, NprHost host)
    {
        if (Present(host.Environment("GITHUB_REPOSITORY")) is not { } repository
            || !long.TryParse(host.Environment("GITHUB_RUN_ID"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var run) || run <= 0
            || !int.TryParse(host.Environment("GITHUB_RUN_ATTEMPT"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var attempt) || attempt <= 0)
        {
            throw new ReleaseException("--artifact-id needs a GitHub Actions run, with GITHUB_REPOSITORY, GITHUB_RUN_ID, and GITHUB_RUN_ATTEMPT.");
        }

        var github = new GitHubClient(host.DownloadHttp, repository, GitHubClient.ResolveToken(host.Environment, host.Runner, root, host.GhAuthToken), host.GitHubApi, host.GitHubUploads);
        return new PreservedArtifact(github, id, run, attempt);
    }

    private static string? RemoteRepository(string remote, string root, ProcessRunner runner)
    {
        var result = runner.Run(["git", "remote", "get-url", remote], root);
        return result.Succeeded ? GitHubClient.RepositoryFromUrl(result.Output.Trim()) : null;
    }

    private static JsonObject Json(string operation, ReleaseResult result, string artifacts, string? phase = null)
    {
        var json = new JsonObject
        {
            ["operation"] = operation,
            ["version"] = result.Version.ToString(),
            ["tag"] = result.Tag,
            ["commit"] = result.Commit,
            ["packages"] = new JsonArray([.. result.Packages.Select(package => new JsonObject
            {
                ["id"] = package.Id,
                ["file-name"] = package.FileName,
                ["content-digest"] = package.ContentDigest,
                ["outcome"] = package.Outcome,
            })]),
            ["next-version"] = result.NextVersion?.ToString(),
            ["development-commit"] = result.DevelopmentCommit,
            ["verification"] = JsonNamingPolicy.KebabCaseLower.ConvertName(result.Verification.ToString()),
            ["attempts"] = result.Attempts,
            ["artifact-directory"] = artifacts,
        };
        if (phase is not null)
        {
            json["phase"] = phase;
        }

        if (result.Assets.Count > 0)
        {
            json["assets"] = new JsonArray([.. result.Assets.Select(asset => new JsonObject
            {
                ["name"] = asset.Name,
                ["size"] = asset.Size,
                ["sha256"] = asset.Sha256,
            })]);
        }

        return json;
    }

    private static string? Present(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine(Usage);
        return UsageError;
    }
}
