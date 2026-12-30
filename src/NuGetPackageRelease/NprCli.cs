using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The npr command line.
/// </summary>
public static class NprCli
{
    /// <summary>
    /// The usage text.
    /// </summary>
    public const string Usage = "Usage: npr prepare [--root PATH] [--config FILE] [--artifact-directory PATH] [--release-version VERSION|CHANNEL] [--attestations KINDS].\n       npr release [--root PATH] [--config FILE] [--artifact-directory PATH] [--release-version VERSION|CHANNEL].\n       npr release --phase prepare [--root PATH] [--config FILE] [--artifact-directory PATH] [--release-version VERSION|CHANNEL] [--attestations KINDS].\n       npr release --phase preflight [--root PATH] [--config FILE] [--release-version VERSION|CHANNEL] [--attestations KINDS].\n       npr release --phase publish --artifact-directory PATH [--release-version CHANNEL] [--artifact-id ID] [--attestations KINDS] [--attestation-id ID] [--attestation-url URL] [--sbom-attestation-id ID] [--sbom-attestation-url URL] [--root PATH] [--config FILE].\n       npr preflight [--root PATH] [--config FILE] [--release-version VERSION|CHANNEL] [--attestations KINDS].\n       npr verify --release-version VERSION --artifact-directory PATH [--attestations KINDS] [--root PATH] [--config FILE].\n       npr --help|--version.";

    /// <summary>
    /// The exit code of a usage error.
    /// </summary>
    public const int UsageError = 2;

    /// <summary>
    /// The environment variable that is 1 in a runner that npr started, so that the runner releases instead of starting itself again.
    /// </summary>
    public const string RunnerVariable = "NPR_RUNNER";

    // The commit input of the action, which a runner that npr started needs too.
    private const string CommitVariable = "NPR_COMMIT";

    // The kinds of attestation that --attestations takes.
    private const string BuildProvenance = "build-provenance";
    private const string SbomKind = "sbom";

    private static readonly string[] Options = ["--root", "--config", "--artifact-directory", "--release-version", "--phase", "--artifact-id", "--attestation-id", "--attestation-url", "--sbom-attestation-id", "--sbom-attestation-url", "--attestations"];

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

        // A release version is a version, or the name of a channel declared in npr.json, which chooses the version.
        ReleaseVersion? version = null;
        string? channel = null;
        if (values.TryGetValue("--release-version", out var text))
        {
            if (args[0] != "verify" && PrereleaseChannel.IsValidName(text))
            {
                channel = text;
            }
            else
            {
                try
                {
                    version = ReleaseVersion.Parse(text);
                }
                catch (ReleaseException exception)
                {
                    return Fail(error, args[0] == "verify" ? exception.Message : $"{exception.Message} Or name a channel of {Configuration.FileName}, such as next.");
                }
            }
        }

        if (args[0] == "preflight" && values.ContainsKey("--artifact-directory"))
        {
            return Fail(error, "preflight writes no files and takes no --artifact-directory.");
        }

        // The preflight of a release is a preflight that runs the failure callbacks.
        var releasePreflight = false;
        if (values.TryGetValue("--phase", out var phase))
        {
            if (args[0] != "release")
            {
                return Fail(error, "Only release takes --phase.");
            }

            releasePreflight = phase == "preflight";
            mode = phase switch
            {
                "prepare" => ReleaseMode.PreparePhase,
                "publish" => ReleaseMode.PublishPhase,
                _ => null,
            };
            if (mode is null && !releasePreflight)
            {
                return Fail(error, $"--phase must be preflight, prepare, or publish, not {phase}.");
            }

            if (releasePreflight && values.ContainsKey("--artifact-directory"))
            {
                return Fail(error, "release --phase preflight writes no files and takes no --artifact-directory.");
            }
        }

        // Only the configuration tells a build of a channel from an ordinary prerelease.
        const string PublishArguments = "release --phase publish needs the --artifact-directory of the prepare phase, and takes no --release-version other than a channel or a build of one.";
        if (mode == ReleaseMode.PublishPhase && (version is { IsPrerelease: false } || !values.ContainsKey("--artifact-directory")))
        {
            return Fail(error, PublishArguments);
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

        // A release in one step leaves the workflow no point to attest its files.
        if (values.ContainsKey("--attestations") && mode == ReleaseMode.Release)
        {
            return Fail(error, "--attestations does not work with release without --phase.");
        }

        // Attestation kinds are separated by commas or spaces.
        var kinds = values.GetValueOrDefault("--attestations", string.Empty).Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
        if (kinds.FirstOrDefault(kind => kind is not (BuildProvenance or SbomKind)) is { } unknown)
        {
            return Fail(error, $"--attestations must list {BuildProvenance} or {SbomKind}, not {unknown}.");
        }

        foreach (var (kind, prefix) in new[] { (BuildProvenance, "--attestation"), (SbomKind, "--sbom-attestation") })
        {
            if (!values.ContainsKey($"{prefix}-id") && !values.ContainsKey($"{prefix}-url"))
            {
                continue;
            }

            if (mode != ReleaseMode.PublishPhase)
            {
                return Fail(error, $"{prefix}-id and {prefix}-url work only with release --phase publish.");
            }

            if (!kinds.Contains(kind))
            {
                return Fail(error, $"{prefix}-id and {prefix}-url need --attestations {kind}.");
            }

            if (!values.ContainsKey($"{prefix}-id"))
            {
                return Fail(error, $"{prefix}-url needs {prefix}-id.");
            }
        }

        // The order in which a workflow names the kinds does not matter.
        IReadOnlyList<AttestationKind> attestations = [.. kinds.Select(kind => kind == SbomKind ? AttestationKind.Sbom : AttestationKind.BuildProvenance).Order()];

        if (args[0] == "verify" && (version is null || !values.ContainsKey("--artifact-directory")))
        {
            return Fail(error, "verify needs --release-version and --artifact-directory.");
        }

        try
        {
            var root = Path.GetFullPath(Path.Combine(host.WorkingDirectory, values.GetValueOrDefault("--root", ".")));
            var config = Configuration.Load(root, values.GetValueOrDefault("--config"));

            // An earlier job may choose the version of a build, which is then still a build of its channel.
            channel ??= PrereleaseChannel.Of(version, config);
            if (mode == ReleaseMode.PublishPhase && version is not null && channel is null)
            {
                return Fail(error, PublishArguments);
            }

            // An earlier job that passes on an empty version must not make a stable release, which is permanent.
            if (channel is null && args[0] != "verify" && host.Environment("GITHUB_ACTIONS") == "true" && host.Environment("GITHUB_EVENT_NAME") == "workflow_run")
            {
                throw new ReleaseException($"A workflow_run can only release a prerelease channel. Set the version to a channel of {Configuration.FileName}, such as next, or to a build of one, such as 1.2.0-next.4. Start any other release by hand, with workflow_dispatch.");
            }

            if (args[0] != "verify" && Present(host.Environment(CommitVariable)) is not null)
            {
                RequireEarlierCommit(config, channel, host);
            }

            if (args[0] == "preflight")
            {
                return Preflight(root, config, version, channel, attestations, false, output, error, host);
            }

            if (releasePreflight)
            {
                // The runner has the failure hooks.
                return config.Runner is { } hooked && host.Environment(RunnerVariable) != "1"
                    ? Dispatch(hooked, args[0], root, values, output, error, host)
                    : Preflight(root, config, version, channel, attestations, true, output, error, host);
            }

            if (mode is null)
            {
                return Verify(root, config, values, version!, attestations, output, error, host);
            }

            return config.Runner is { } runner && host.Environment(RunnerVariable) != "1"
                ? Dispatch(runner, args[0], root, values, output, error, host)
                : Release(mode.Value, root, config, values, version, channel, artifactId, attestations, output, error, host);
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

    // The action has checked that the commit is checked out and in the history of the dispatched branch.
    private static void RequireEarlierCommit(Configuration config, string? channel, NprHost host)
    {
        if (channel is null && config.BranchUpdates != BranchUpdates.None)
        {
            throw new ReleaseException("The commit input needs a prerelease channel, or \"branch-updates\" set to \"none\". Any other release starts at the head of its branch.");
        }

        if (SourceBranch(host.Environment("GITHUB_ACTIONS") == "true", host) is null)
        {
            throw new ReleaseException("The commit input needs a GitHub Actions run that was dispatched on a branch.");
        }
    }

    private static int Dispatch(IReadOnlyList<string> runner, string command, string root, Dictionary<string, string> values, TextWriter output, TextWriter error, NprHost host)
    {
        error.WriteLine($"Running {ProcessRunner.Display(runner)}.");
        string[] arguments = [command, "--root", root, .. values.Where(option => option.Key != "--root").SelectMany(option => new[] { option.Key, option.Value })];
        var result = host.Runner.Run([.. runner, .. arguments], root, new Dictionary<string, string?> { [RunnerVariable] = "1" }, error.WriteLine);
        output.Write(result.Output);
        return result.ExitCode;
    }

    // GitHub Actions reads the command from standard error too, and standard output holds the result.
    private static Action<string>? Mask(bool actions, TextWriter error) => actions
        ? key => error.WriteLine($"::add-mask::{key.Replace("%", "%25", StringComparison.Ordinal)}")
        : null;

    private static int Release(ReleaseMode mode, string root, Configuration config, Dictionary<string, string> values, ReleaseVersion? version, string? channel, long? artifactId, IReadOnlyList<AttestationKind> attestations, TextWriter output, TextWriter error, NprHost host)
    {
        var actions = host.Environment("GITHUB_ACTIONS") == "true";
        var artifacts = values.TryGetValue("--artifact-directory", out var directory)
            ? Path.GetFullPath(Path.Combine(root, directory))
            : Path.Combine(Present(host.Environment("RUNNER_TEMP")) ?? Path.GetTempPath(), $"npr-{Guid.NewGuid():N}");

        var http = host.Http;
        var nuget = new NuGetClient(http, host.NuGetSource, host.NuGetFlatContainer);
        var publishes = mode is ReleaseMode.Release or ReleaseMode.PublishPhase;
        var github = publishes || channel is not null || config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes ? GitHub(config, root, actions, http, host, error) : null;
        var options = new ReleaseOptions
        {
            Root = root,
            ArtifactDirectory = artifacts,
            Config = config,
            Runner = host.Runner,
            Identity = Identity(config, root, actions, host),
            Version = version,
            PrereleaseChannel = channel,
            SourceBranch = channel is null ? null : SourceBranch(actions, host),
            DetachedBranch = Present(host.Environment(CommitVariable)) is null ? null : SourceBranch(actions, host),
            Publisher = nuget,
            ApiKey = () => NuGetCredentials.ApiKey(host.Environment, http, nuget, Mask(actions, error)),
            Host = publishes ? github : null,
            PullRequests = PullRequests(config, root, actions, host),
            RunAttempt = actions && int.TryParse(host.Environment("GITHUB_RUN_ATTEMPT"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var attempt) ? attempt : 1,
            Containers = new ContainerPublisher(host.Environment, host.RegistryHttp),
            PreservedArtifact = artifactId is { } artifact ? Preserved(artifact, root, host) : null,
            RequirePreservedArtifact = actions,
            Attestations = attestations,
            Attestation = Attestation(values, "--attestation"),
            SbomAttestation = Attestation(values, "--sbom-attestation"),
            ReleaseNotes = Notes(config, channel, github),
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

    // A workflow_run names the branch that it tested only in its event payload, because its ref is the default branch.
    private static string? SourceBranch(bool actions, NprHost host)
    {
        if (!actions)
        {
            return null;
        }

        if (host.Environment("GITHUB_EVENT_NAME") != "workflow_run")
        {
            const string Heads = "refs/heads/";
            return host.Environment("GITHUB_REF") is { } reference && reference.StartsWith(Heads, StringComparison.Ordinal) ? reference[Heads.Length..] : null;
        }

        if (Present(host.Environment("GITHUB_EVENT_PATH")) is not { } path)
        {
            return null;
        }

        try
        {
            using var payload = JsonDocument.Parse(File.ReadAllText(path));
            return payload.RootElement.ValueKind == JsonValueKind.Object
                && payload.RootElement.TryGetProperty("workflow_run", out var run) && run.ValueKind == JsonValueKind.Object
                && run.TryGetProperty("head_branch", out var branch) && branch.ValueKind == JsonValueKind.String
                    ? branch.GetString()
                    : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ReleaseException($"Could not read the workflow_run event in {path}: {exception.Message}");
        }
    }

    // A workflow input wins over npr.json, which wins over the GitHub Actions bot. Outside Actions, Git's configuration fills in.
    private static (string Name, string Email)? Identity(Configuration config, string root, bool actions, NprHost host)
    {
        var name = Input("NPR_GIT_USER_NAME") ?? config.GitUserName;
        var email = Input("NPR_GIT_USER_EMAIL") ?? config.GitUserEmail;
        if (name is null && email is null)
        {
            return actions ? Git.ActionsIdentity : null;
        }

        return (name ?? (actions ? Git.ActionsIdentity.Name : Configured("user.name")), email ?? (actions ? Git.ActionsIdentity.Email : Configured("user.email")));

        string? Input(string variable) => Present(host.Environment(variable)) is { } value ? Configuration.GitIdentity(value, variable) : null;

        string Configured(string key)
        {
            var result = host.Runner.Run(["git", "config", "--get", key], root);
            return result.Succeeded && result.Output.Trim() is { Length: > 0 } value
                ? value
                : throw new ReleaseException($"Git has no {key}. Set both \"git-user-name\" and \"git-user-email\", or set {key} in Git.");
        }
    }

    // A preflight checks only what it can without changing anything. It runs no hooks, except the failure callbacks when it is part of a release.
    private static int Preflight(string root, Configuration config, ReleaseVersion? version, string? channel, IReadOnlyList<AttestationKind> attestations, bool release, TextWriter output, TextWriter error, NprHost host)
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
            Identity = Identity(config, root, actions, host),
            Version = version,
            PrereleaseChannel = channel,
            SourceBranch = channel is null ? null : SourceBranch(actions, host),
            DetachedBranch = Present(host.Environment(CommitVariable)) is null ? null : SourceBranch(actions, host),
            Publisher = nuget,
            ApiKey = () => throw new ReleaseException("A preflight never publishes."),
            CredentialsCheck = () => NuGetCredentials.Check(host.Environment, host.Http, nuget, Mask(actions, error)),
            Host = github,
            Containers = new ContainerPublisher(host.Environment, host.RegistryHttp),
            Rulesets = rulesets,
            PullRequests = PullRequests(config, root, actions, host),
            Attestations = attestations,
            ReleaseNotes = Notes(config, channel, github),
            Hooks = host.Hooks,
            Progress = error.WriteLine,
        };

        var engine = new ReleaseEngine(options);
        var result = release ? engine.PreflightRelease() : engine.Preflight();
        var json = new JsonObject
        {
            ["operation"] = "preflight",
            ["version"] = result.Version.ToString(),
            ["tag"] = result.Tag,
            ["branch"] = result.Branch,
            ["checks"] = new JsonArray([.. result.Checks.Select(check => JsonValue.Create(check))]),
        };
        if (channel is not null)
        {
            json["channel"] = channel;
        }

        output.WriteLine(json.ToJsonString());
        return 0;
    }

    private static int Verify(string root, Configuration config, Dictionary<string, string> values, ReleaseVersion version, IReadOnlyList<AttestationKind> attestations, TextWriter output, TextWriter error, NprHost host)
    {
        var artifacts = Path.GetFullPath(Path.Combine(root, values["--artifact-directory"]));
        var tag = $"v{version}";
        var commit = Git.Open(root, host.Runner).RemoteTag(config.Remote, tag) ?? throw new ReleaseException($"{config.Remote} has no tag {tag}.");
        var directory = Path.Combine(artifacts, "packages");
        if (!Directory.Exists(directory))
        {
            throw new ReleaseException($"The artifact directory {artifacts} has no packages directory. Pass the artifact directory of the release.");
        }

        var floating = VerifyFloatingTags(root, config, values, version, commit, host);
        var packages = Packer.Read(directory, version);
        var released = Released(root, config, values, version, commit, attestations.Count > 0 ? artifacts : null, host);
        var attested = attestations.Count > 0 ? VerifyAttestations(root, config, released, artifacts, packages, version, commit, attestations, error, host) : null;
        var nuget = new NuGetClient(host.Http, host.NuGetSource, host.NuGetFlatContainer);
        var published = released.Destinations.Contains(Destination.NuGet);
        var downloads = Path.Combine(Path.GetTempPath(), $"npr-{Guid.NewGuid():N}");
        try
        {
            var (status, attempts) = (VerificationStatus.Pending, 0);
            if (published)
            {
                (status, attempts) = new NuGetVerifier(nuget, host.Sleep, error.WriteLine).Verify(packages.Packages, config.VerificationAttempts, TimeSpan.FromSeconds(config.VerificationDelaySeconds), downloads);
            }
            else
            {
                error.WriteLine($"{version} is not published to nuget.org, so there is nothing to look up there.");
            }

            var result = new ReleaseResult(version, tag, commit, [.. packages.All.Select(package => new ReleasedPackage(package.Id, package.FileName, package.ContentDigest, package.IsSymbols || !published ? "not-checked" : status == VerificationStatus.Verified ? "verified" : "not-verified"))], null, null, status, attempts) { FloatingTags = floating };
            var json = Json("verify", result, artifacts);
            if (attested is not null)
            {
                json["attestations"] = new JsonArray([.. attestations.Select(kind => new JsonObject
                {
                    ["kind"] = KindName(kind),
                    ["subjects"] = new JsonArray([.. attested.Select(name => new JsonObject { ["name"] = name })]),
                })]);
            }

            output.WriteLine(json.ToJsonString());
            return !published || status == VerificationStatus.Verified ? 0 : 1;
        }
        finally
        {
            if (Directory.Exists(downloads))
            {
                Directory.Delete(downloads, recursive: true);
            }
        }
    }

    // The packages, the release assets beside them, and the container images must each have an attestation of the repository, of every kind that is asked for.
    private static List<string> VerifyAttestations(string root, Configuration config, Configuration released, string artifacts, PackedPackages packages, ReleaseVersion version, string commit, IReadOnlyList<AttestationKind> attestations, TextWriter error, NprHost host)
    {
        var repository = Repository(config, root, host.Environment("GITHUB_ACTIONS") == "true", host)
            ?? throw new ReleaseException($"Checking attestations needs a GitHub repository. Set \"github-repository\" in {Configuration.FileName}.");
        // The composite action signs as the workflow of the repository that runs it, and the reusable workflow as itself.
        // With --repo alone, gh accepts only the first. --repo still requires that the release ran in the repository.
        // The end is a Git reference or commit, so that no other file whose name starts with release.yml@ matches.
        var signer = $@"(?i)^https://github\.com/({Regex.Escape(repository)}/|dblock/nuget-package-release/\.github/workflows/release\.yml@(refs/.*|[0-9a-f]+)$)";
        var prepared = PreparedRelease.Read(artifacts);
        if (prepared.Version != version || prepared.Commit != commit)
        {
            throw new ReleaseException($"{PreparedRelease.FileName} is of {prepared.Version} at {prepared.Commit}, not of {version} at {commit}. Pass the artifact directory of the release.");
        }

        prepared.Verify(artifacts);
        var assets = Path.Combine(artifacts, PreparedRelease.AssetsDirectory);
        var files = packages.All.Select(package => package.Path)
            .Concat(Directory.Exists(assets) ? Directory.EnumerateFiles(assets).Order(StringComparer.Ordinal) : [])
            .ToList();
        var sbom = attestations.Contains(AttestationKind.Sbom) ? SbomOfTheRelease(released, assets, version) : null;
        // gh fetches 30 attestations by default and at most 1000, and the SBOM of the release can be any of them.
        var checks = attestations.Select(kind => kind == AttestationKind.Sbom
            ? (Label: "SBOM", Arguments: (IReadOnlyList<string>)["--predicate-type", Sbom.PredicateType(sbom!), "--limit", "1000", "--format", "json"], Predicate: sbom)
            : (Label: "build provenance", Arguments: [], Predicate: null)).ToList();
        // The registry comes first, because an attestation of an image that it doesn't hold says nothing about the published one.
        IReadOnlyList<ContainerTarget> containers = released.Destinations.Contains(Destination.Container) && !version.IsPrerelease ? released.Containers : [];
        var images = new ContainerPublisher(host.Environment, host.RegistryHttp).Verify(containers, prepared.Images, version);
        if (images.Count > 0)
        {
            error.WriteLine($"Verified that {string.Join(", ", images.Select(image => $"{image.Name}:{version} is {image.Index.Digest}"))}.");
        }

        // Either variable makes gh color its JSON in a pipe, also with NO_COLOR.
        var plain = new Dictionary<string, string?> { ["CLICOLOR_FORCE"] = null, ["GH_FORCE_TTY"] = null };

        void Check(string file, string name)
        {
            foreach (var (label, arguments, predicate) in checks)
            {
                IReadOnlyList<string> command = [.. host.GhAttestationVerify, file, "--repo", repository, "--cert-identity-regex", signer, .. arguments];
                error.WriteLine($"Running {ProcessRunner.Display(command)}.");
                var result = host.Runner.Run(command, root, plain, progress: null, Encoding.UTF8);
                if (!result.Succeeded)
                {
                    throw new ReleaseException($"{name} has no valid {label} attestation of {repository}.\n{(result.Error + result.Output).Trim()}");
                }

                // gh checks who signed, and not what the signed SBOM says.
                if (predicate is not null && !Sbom.IsAttested(predicate, result.Output, name))
                {
                    throw new ReleaseException($"No SBOM signed for {name} matches {Path.GetFileName(predicate)}, the SBOM of this release.");
                }
            }
        }

        foreach (var file in files)
        {
            Check(file, Path.GetFileName(file));
        }

        foreach (var (name, index) in images)
        {
            // gh looks an attestation up by the digest of a file, and the digest of an image is that of its index. With the file, gh needs no registry login.
            var file = Path.Combine(Path.GetTempPath(), $"npr-{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllBytes(file, index.Bytes);
                Check(file, name);
            }
            finally
            {
                File.Delete(file);
            }
        }

        List<string> names = [.. files.Select(file => Path.GetFileName(file)), .. images.Select(image => image.Name)];
        foreach (var (label, _, _) in checks)
        {
            error.WriteLine($"Verified the {label} attestations of {string.Join(", ", names)}.");
        }

        return names;
    }

    // Its format decides the type of the attestations, and its contents are what they must hold.
    private static string SbomOfTheRelease(Configuration released, string assets, ReleaseVersion version)
    {
        if (released.Sbom is null)
        {
            throw new ReleaseException($"{Configuration.FileName} of v{version} has no \"sbom\", so the release has no SBOM attestations to check.");
        }

        var name = released.Sbom.FileName;
        var path = Path.Combine(assets, name);
        return File.Exists(path)
            ? path
            : throw new ReleaseException($"The artifact directory has no {PreparedRelease.AssetsDirectory}/{name}, the SBOM of the release.");
    }

    // A channel prerelease, built from every push, takes GitHub's notes also when they list no pull request.
    private static GitHubReleaseNotes? Notes(Configuration config, string? channel, GitHubClient? github) =>
        channel is not null && github is not null ? new GitHubReleaseNotes(github, requirePullRequests: false)
        : config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes ? new GitHubReleaseNotes(github!)
        : null;

    private static GitHubClient? GitHub(Configuration config, string root, bool actions, HttpClient http, NprHost host, TextWriter error)
    {
        if (!config.ReleasesOnGitHub)
        {
            return null;
        }

        var repository = Repository(config, root, actions, host);
        if (repository is null && config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes)
        {
            throw new ReleaseException($"{config.Remote} is not on GitHub, and changelog-format \"github-release-notes\" needs a GitHub repository. Set \"github-repository\" in {Configuration.FileName}.");
        }

        if (repository is null)
        {
            error.WriteLine($"{config.Remote} is not on GitHub, so the release has no GitHub Release.");
            return null;
        }

        var token = GitHubClient.ResolveToken(host.Environment, host.Runner, root, host.GhAuthToken);
        return new GitHubClient(http, repository, token, host.GitHubApi, host.GitHubUploads);
    }

    // The client for the pull requests of a release, which a channel reads too.
    private static GitHubClient? PullRequests(Configuration config, string root, bool actions, NprHost host) =>
        config.BranchUpdates == BranchUpdates.PullRequest && Repository(config, root, actions, host) is { } repository
            ? new GitHubClient(host.Http, repository, GitHubClient.ResolveToken(host.Environment, host.Runner, root, host.GhAuthToken), host.GitHubApi, host.GitHubUploads)
            : null;

    // GitHub clients are created only when a download needs them, so a missing token or run is reported only then.
    private static FileDownloader Downloader(Configuration config, string root, bool actions, NprHost host)
    {
        var http = host.DownloadHttp;
        GitHubClient Client(string repository) => new(http, repository, GitHubClient.ResolveToken(host.Environment, host.Runner, root, host.GhAuthToken), host.GitHubApi, host.GitHubUploads);
        return new FileDownloader(
            http,
            () => Client(Repository(config, root, actions, host)
                ?? throw new ReleaseException($"Release downloads need a GitHub repository. Set \"github-repository\" in {Configuration.FileName}.")),
            () => actions && Present(host.Environment("GITHUB_REPOSITORY")) is { } repository && long.TryParse(host.Environment("GITHUB_RUN_ID"), System.Globalization.CultureInfo.InvariantCulture, out var run) && run > 0
                ? (Client(repository), run)
                : throw new ReleaseException("Artifact downloads need a GitHub Actions run, with GITHUB_RUN_ID and GITHUB_REPOSITORY."))
        {
            Sleep = host.Sleep,
        };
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

    // The configuration of the release commit, or else the current one, for a commit whose configuration no longer parses.
    // Attestations need the configuration of the release commit, because the current one may name other images.
    // Its destinations are those that the release went to. The artifact directory is null without attestations.
    private static Configuration Released(string root, Configuration config, Dictionary<string, string> values, ReleaseVersion version, string commit, string? attested, NprHost host)
    {
        var git = Git.Open(root, host.Runner);
        git.FetchTagCommits(config.Remote, [$"v{version}"]);
        var name = values.GetValueOrDefault("--config") ?? Configuration.FileName;
        var path = git.RepositoryPathOf(root, name);
        var json = git.FileAt(commit, path);
        var current = File.Exists(Path.Combine(root, name));

        // Without the file in both places, the release and this command use the defaults, unless the file has another name.
        // Images in release.json then differ from the defaults, which have none. An older npr did not write them.
        if (attested is not null && json is null && !current && !PreparedRelease.Read(attested).RecordsImages)
        {
            throw new ReleaseException($"npr found no {path}, neither in v{version} nor in the checkout, and {PreparedRelease.FileName} does not say which images the release has. Pass the configuration of the release with --config. If it had none, check each file with gh attestation verify.");
        }

        var released = config;
        try
        {
            if (json is not null)
            {
                released = Configuration.Parse(json, path);
            }
            else if (attested is not null && current)
            {
                throw new ReleaseException("The file is missing.");
            }
        }
        catch (ReleaseException exception)
        {
            if (attested is not null)
            {
                throw new ReleaseException($"npr can't read {path} of v{version}, so it doesn't know what the release attested. {exception.Message} Check each file with gh attestation verify.", exception);
            }
        }

        // A channel names the prerelease it releases, such as 1.2.0-next.14. Its commit is on no branch,
        // unlike the commit of a release whose version only looks like one, or of a release that pushed only its tag, which says so.
        // Without a release commit, the tag of a prerelease is on the source commit, which says nothing, so its version decides.
        var channel = released.Channels.FirstOrDefault(channel => version.Prerelease?.StartsWith($"{channel.Key}.", StringComparison.Ordinal) == true).Value;
        var built = released.TagUpdates == TagUpdates.None && git.Subject(commit) != $"Release {version}." || !git.IsOnBranch(commit) && git.SourceOf(commit) == commit;
        return channel is not null && built ? released with { Destinations = channel.Destinations } : released;
    }

    // The release commit records which floating tags the release moves, so a release from before the setting has none to check.
    private static IReadOnlyList<string> VerifyFloatingTags(string root, Configuration config, Dictionary<string, string> values, ReleaseVersion version, string commit, NprHost host)
    {
        if (version.IsPrerelease)
        {
            return [];
        }

        var git = Git.Open(root, host.Runner);
        git.FetchTagCommits(config.Remote, [$"v{version}"]);
        var path = git.RepositoryPathOf(root, values.GetValueOrDefault("--config") ?? Configuration.FileName);
        var kinds = git.FileAt(commit, path) is { } json ? FloatingTags.RecordedKinds(json, path) : [];
        if (kinds.Count == 0)
        {
            return [];
        }

        FloatingTags.Verify(git, config.Remote, version, kinds);
        return FloatingTags.Names(version, kinds);
    }

    // The configured repository, else the Actions repository, else the remote when it is on GitHub.
    private static string? Repository(Configuration config, string root, bool actions, NprHost host) =>
        config.GitHubRepository ?? (actions ? Present(host.Environment("GITHUB_REPOSITORY")) : null) ?? RemoteRepository(config.Remote, root, host.Runner);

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

        if (result.PrereleaseChannel is { } channel)
        {
            json["channel"] = channel;
        }

        if (result.FloatingTags.Count > 0)
        {
            json["floating-tags"] = new JsonArray([.. result.FloatingTags.Select(name => JsonValue.Create(name))]);
        }

        if (result.PullRequest is { } pull)
        {
            json["pull-request"] = pull;
        }

        var attestations = new JsonArray();
        foreach (var (kind, attestation) in new[] { (AttestationKind.BuildProvenance, result.Attestation), (AttestationKind.Sbom, result.SbomAttestation) })
        {
            if (attestation is null)
            {
                continue;
            }

            var attested = new JsonObject
            {
                ["kind"] = KindName(kind),
                ["id"] = attestation.Id,
                ["subjects"] = new JsonArray([.. result.AttestedFiles.Select(file => new JsonObject
                {
                    ["name"] = file.Name,
                    ["sha256"] = file.Sha256,
                }), .. result.AttestedImages.Select(image => new JsonObject
                {
                    ["name"] = image.Name,
                    ["sha256"] = image.Sha256,
                })]),
            };
            if (attestation.Url is not null)
            {
                attested["url"] = attestation.Url;
            }

            attestations.Add(attested);
        }

        if (attestations.Count > 0)
        {
            json["attestations"] = attestations;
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

    private static string KindName(AttestationKind kind) => kind == AttestationKind.Sbom ? SbomKind : BuildProvenance;

    // An empty ID is that of a workflow step that created nothing.
    private static ReleaseAttestation? Attestation(Dictionary<string, string> values, string prefix) =>
        Present(values.GetValueOrDefault($"{prefix}-id")) is { } id ? new ReleaseAttestation(id, Present(values.GetValueOrDefault($"{prefix}-url"))) : null;

    private static string? Present(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine(Usage);
        return UsageError;
    }
}
