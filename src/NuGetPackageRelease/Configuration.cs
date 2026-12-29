using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The next development version after a release.
/// </summary>
/// <param name="Kind">How the next version is chosen.</param>
/// <param name="Explicit">The exact next version, when <paramref name="Kind"/> is <see cref="NextVersionKind.Explicit"/>.</param>
public sealed record NextVersion(NextVersionKind Kind, ReleaseVersion? Explicit = null)
{
    /// <summary>
    /// Advance the patch number.
    /// </summary>
    public static NextVersion Patch { get; } = new(NextVersionKind.Patch);

    /// <summary>
    /// Leave the version file at the released version.
    /// </summary>
    public static NextVersion Disabled { get; } = new(NextVersionKind.Disabled);

    /// <summary>
    /// Returns the next version after a release, or null when disabled.
    /// </summary>
    /// <param name="released">The released version.</param>
    /// <returns>The next version.</returns>
    /// <exception cref="ReleaseException">An explicit next version is not higher than the released version.</exception>
    public ReleaseVersion? After(ReleaseVersion released)
    {
        ArgumentNullException.ThrowIfNull(released);
        return Kind switch
        {
            NextVersionKind.Patch => released.NextPatch,
            NextVersionKind.Disabled => null,
            _ => Explicit! > released ? Explicit : throw new ReleaseException($"next-version {Explicit} must be higher than the released version {released}."),
        };
    }

    /// <inheritdoc />
    public override string ToString() => Kind switch
    {
        NextVersionKind.Patch => "patch",
        NextVersionKind.Disabled => "disabled",
        _ => Explicit!.ToString(),
    };
}

/// <summary>
/// How the next development version is chosen.
/// </summary>
public enum NextVersionKind
{
    /// <summary>
    /// Advance the patch number.
    /// </summary>
    Patch,

    /// <summary>
    /// Do not advance.
    /// </summary>
    Disabled,

    /// <summary>
    /// Use an exact version.
    /// </summary>
    Explicit,
}

/// <summary>
/// Which commit a release tags.
/// </summary>
public enum TagUpdates
{
    /// <summary>
    /// The release commit, which has the released version and changelog.
    /// </summary>
    Commit,

    /// <summary>
    /// The source commit as it is. The release makes no commit.
    /// </summary>
    None,
}

/// <summary>
/// How a release updates its branch.
/// </summary>
public enum BranchUpdates
{
    /// <summary>
    /// Push the release commit and the next development version to the branch.
    /// </summary>
    Push,

    /// <summary>
    /// Push only the release tag, and open a pull request with the release commit and the next development version.
    /// </summary>
    PullRequest,

    /// <summary>
    /// Push only the release tag. The branch never gets the release commit.
    /// </summary>
    None,
}

/// <summary>
/// The settings in the optional <c>npr.json</c>. Every setting has a default.
/// </summary>
public sealed partial record Configuration
{
    /// <summary>
    /// The default configuration file name.
    /// </summary>
    public const string FileName = "npr.json";

    /// <summary>
    /// An explicit file that sets the shared <c>&lt;Version&gt;</c>, or null to discover it.
    /// </summary>
    public string? VersionFile { get; init; }

    /// <summary>
    /// The Git remote to push to.
    /// </summary>
    public string Remote { get; init; } = "origin";

    /// <summary>
    /// The IANA time zone for the changelog release date.
    /// </summary>
    public string Timezone { get; init; } = "UTC";

    /// <summary>
    /// The changelog path.
    /// </summary>
    public string Changelog { get; init; } = "CHANGELOG.md";

    /// <summary>
    /// The changelog format.
    /// </summary>
    public ChangelogFormat ChangelogFormat { get; init; } = ChangelogFormat.Automatic;

    /// <summary>
    /// The Intridea contribution prompt, or null for the default.
    /// </summary>
    public string? Placeholder { get; init; }

    private readonly NextVersion? nextVersion;

    /// <summary>
    /// The next development version. It defaults to a patch, and to none in a semantic workflow, which chooses versions from commits, and in a release that pushes only its tag.
    /// </summary>
    public NextVersion NextVersion
    {
        get => nextVersion ?? (Workflow == ReleaseWorkflow.Semantic || BranchUpdates == BranchUpdates.None ? NextVersion.Disabled : NextVersion.Patch);
        init => nextVersion = value;
    }

    /// <summary>
    /// How a release updates its branch, written <c>"push"</c>, <c>"pull-request"</c> or <c>"none"</c>.
    /// </summary>
    public BranchUpdates BranchUpdates { get; init; } = BranchUpdates.Push;

    /// <summary>
    /// Which commit a release tags, written <c>"commit"</c> or <c>"none"</c>. With <c>"none"</c> the release makes no commit, so its tag is on the source commit.
    /// </summary>
    public TagUpdates TagUpdates { get; init; } = TagUpdates.Commit;

    /// <summary>
    /// How a release chooses its version.
    /// </summary>
    public ReleaseWorkflow Workflow { get; init; } = ReleaseWorkflow.Numeric;

    /// <summary>
    /// Other files that hold the version of the package, set to the release version in the release commit and to the next version in the development commit.
    /// </summary>
    public IReadOnlyList<Reference> VersionReferences { get; init; } = [];

    /// <summary>
    /// Files that point at the latest release, such as an install command in the README, set to the release version in the release commit only.
    /// </summary>
    public IReadOnlyList<Reference> ReleaseReferences { get; init; } = [];

    /// <summary>
    /// The prerelease channels by name, such as <c>next</c>. A release version that names one releases a channel prerelease.
    /// </summary>
    public IReadOnlyDictionary<string, Channel> Channels { get; init; } = new Dictionary<string, Channel>();

    /// <summary>
    /// The validation commands, run in order on the prepared files, before the release commit.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> Validation { get; init; } = [["dotnet", "test", "--configuration", "Release"]];

    private readonly IReadOnlyList<string>? pack;

    /// <summary>
    /// The pack command. npr adds its output directory, and replaces <c>{release-version}</c> in its arguments. The default passes the version when the version file does not have it, because the tag is on the source commit.
    /// </summary>
    public IReadOnlyList<string> Pack
    {
        get => pack ?? (TagUpdates == TagUpdates.None ? ["dotnet", "pack", "--configuration", "Release", "-p:Version={release-version}"] : ["dotnet", "pack", "--configuration", "Release"]);
        init => pack = value;
    }

    /// <summary>
    /// The command that builds the release assets after packing, or null. It runs from the repository root on the release commit.
    /// </summary>
    public IReadOnlyList<string>? PackageCommand { get; init; }

    /// <summary>
    /// The command that checks the retained copies of the release assets, or null.
    /// </summary>
    public IReadOnlyList<string>? ArtifactCheckCommand { get; init; }

    /// <summary>
    /// Repository-relative globs of the files to attach to the GitHub Release, besides the packages.
    /// </summary>
    public IReadOnlyList<string> Assets { get; init; } = [];

    /// <summary>
    /// The SBOM that the project builds or npr generates, or null. The release attaches it to the GitHub Release.
    /// </summary>
    public SbomSource? Sbom { get; init; }

    /// <summary>
    /// Globs of package paths, such as <c>build/*.props</c>, that the content audit allows although Git does not have their bytes.
    /// </summary>
    public IReadOnlyList<string> GeneratedFiles { get; init; } = [];

    /// <summary>
    /// Files to download after the release commit and before packing, from the current workflow run, this repository's releases, or the web.
    /// </summary>
    public IReadOnlyList<Download> Download { get; init; } = [];

    /// <summary>
    /// The command that runs after <c>npr release</c> succeeds, or null.
    /// </summary>
    public IReadOnlyList<string>? SuccessCommand { get; init; }

    /// <summary>
    /// The command that runs after <c>npr release</c> fails, or null.
    /// </summary>
    public IReadOnlyList<string>? FailureCommand { get; init; }

    /// <summary>
    /// The command of a project that runs npr with its own hooks, or null to run npr itself. npr appends its own arguments.
    /// </summary>
    public IReadOnlyList<string>? Runner { get; init; }

    /// <summary>
    /// The author name of release commits and tags, or null for the GitHub Actions bot in a workflow and Git's configuration elsewhere. The <c>npr</c> command applies it. A program that runs the engine sets <see cref="ReleaseOptions.Identity"/>.
    /// </summary>
    public string? GitUserName { get; init; }

    /// <summary>
    /// The author email of release commits and tags, or null for the GitHub Actions bot in a workflow and Git's configuration elsewhere. The <c>npr</c> command applies it. A program that runs the engine sets <see cref="ReleaseOptions.Identity"/>.
    /// </summary>
    public string? GitUserEmail { get; init; }

    /// <summary>
    /// Where a release goes, written <c>"destinations": ["nuget", "github"]</c>, the default. <c>["nuget"]</c> creates no GitHub Release, and <c>["github"]</c> publishes nothing to nuget.org.
    /// </summary>
    public IReadOnlyList<Destination> Destinations { get; init; } = [Destination.NuGet, Destination.GitHub];

    /// <summary>
    /// The registry repositories that get the container images of a release, when <see cref="Destinations"/> includes <see cref="Destination.Container"/>.
    /// </summary>
    public IReadOnlyList<ContainerTarget> Containers { get; init; } = [];

    /// <summary>
    /// The floating tags that each stable release moves to its commit, written <c>"floating-tags": ["major", "minor"]</c>. It is empty by default, which moves no tag.
    /// </summary>
    public IReadOnlyList<FloatingTag> FloatingTags { get; init; } = [];

    /// <summary>
    /// Whether a release creates a GitHub Release, because <see cref="Destinations"/> includes GitHub.
    /// </summary>
    public bool ReleasesOnGitHub => Destinations.Contains(Destination.GitHub);

    /// <summary>
    /// The default branch, or null to discover it.
    /// </summary>
    public string? DefaultBranch { get; init; }

    /// <summary>
    /// The exact names of the branches a release may run from, or null for the default branch only.
    /// </summary>
    public IReadOnlyList<string>? Branches { get; init; }

    /// <summary>
    /// The GitHub repository as owner/name, or null to discover it.
    /// </summary>
    public string? GitHubRepository { get; init; }

    /// <summary>
    /// How many times to look for the published packages.
    /// </summary>
    public int VerificationAttempts { get; init; } = 6;

    /// <summary>
    /// The seconds between visibility checks.
    /// </summary>
    public int VerificationDelaySeconds { get; init; } = 5;

    /// <summary>
    /// Loads <c>npr.json</c> from a repository root, or returns the defaults when it is absent.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="path">An explicit relative path, or null for <c>npr.json</c>.</param>
    /// <returns>The configuration.</returns>
    /// <exception cref="ReleaseException">The file is invalid, has unknown settings, or an explicit file is missing.</exception>
    public static Configuration Load(string root, string? path = null)
    {
        var full = RepositoryPath.Resolve(root, path ?? FileName, "config");
        if (!File.Exists(full))
        {
            return path is null ? new Configuration() : throw new ReleaseException($"The configuration file \"{path}\" does not exist.");
        }

        return Parse(File.ReadAllText(full), path ?? FileName);
    }

    /// <summary>
    /// Parses configuration JSON.
    /// </summary>
    /// <param name="json">The JSON object.</param>
    /// <param name="name">The file name, used in errors.</param>
    /// <returns>The configuration.</returns>
    /// <exception cref="ReleaseException">The JSON is invalid or has unknown settings.</exception>
    public static Configuration Parse(string json, string name = FileName)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
        }
        catch (JsonException exception)
        {
            throw new ReleaseException($"{name} is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ReleaseException($"{name} must contain a JSON object.");
            }

            var config = new Configuration();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    throw new ReleaseException($"{name} sets \"{property.Name}\" more than once.");
                }

                var value = property.Value;
                var setting = $"{name} setting \"{property.Name}\"";
                config = property.Name switch
                {
                    "version-file" => config with { VersionFile = String(value, setting) },
                    "remote" => config with { Remote = RemoteName(String(value, setting), setting) },
                    "timezone" => config with { Timezone = TimeZoneId(String(value, setting), setting) },
                    "changelog" => config with { Changelog = String(value, setting) },
                    "changelog-format" => config with { ChangelogFormat = Format(String(value, setting), setting) },
                    "placeholder" => config with { Placeholder = String(value, setting) },
                    "next-version" => config with { NextVersion = Next(String(value, setting), setting) },
                    "branch-updates" => config with { BranchUpdates = Updates(String(value, setting), setting) },
                    "tag-updates" => config with { TagUpdates = Tagging(String(value, setting), setting) },
                    "workflow" => config with { Workflow = WorkflowName(String(value, setting), setting) },
                    "channels" => config with { Channels = ChannelMap(value, setting) },
                    "version-references" => config with { VersionReferences = References(value, setting) },
                    "release-references" => config with { ReleaseReferences = References(value, setting) },
                    "validation" => config with { Validation = Commands(value, setting) },
                    "pack" => config with { Pack = Command(value, setting) },
                    "runner" => config with { Runner = Command(value, setting) },
                    "success-command" => config with { SuccessCommand = Command(value, setting) },
                    "failure-command" => config with { FailureCommand = Command(value, setting) },
                    "package-command" => config with { PackageCommand = Command(value, setting) },
                    "artifact-check-command" => config with { ArtifactCheckCommand = Command(value, setting) },
                    "assets" => config with { Assets = AssetPatterns(value, setting, "artifacts/assets/*.zip") },
                    "sbom" => config with { Sbom = SbomSetting(value, setting) },
                    "download" => config with { Download = Downloads(value, setting) },
                    "generated-files" => config with { GeneratedFiles = PackagePatterns(value, setting) },
                    "destinations" => config with { Destinations = Channel.DestinationList(value, setting, "[\"nuget\", \"github\"]", containers: true) },
                    "containers" => config with { Containers = ContainerEntries(value, setting) },
                    "floating-tags" => config with { FloatingTags = NuGetPackageRelease.FloatingTags.Kinds(value, setting) },
                    "default-branch" => config with { DefaultBranch = String(value, setting) },
                    "branches" => config with { Branches = BranchNames(value, setting) },
                    "git-user-name" => config with { GitUserName = GitIdentity(String(value, setting), setting) },
                    "git-user-email" => config with { GitUserEmail = GitIdentity(String(value, setting), setting) },
                    "github-repository" => config with { GitHubRepository = Repository(String(value, setting), setting) },
                    "verification-attempts" => config with { VerificationAttempts = Integer(value, setting, 1, 60) },
                    "verification-delay-seconds" => config with { VerificationDelaySeconds = Integer(value, setting, 0, 60) },
                    _ => throw new ReleaseException($"{name} has an unknown setting \"{property.Name}\"."),
                };
            }

            return config.Validated(name);
        }
    }

    internal static string GitIdentity(string value, string name) =>
        !string.IsNullOrWhiteSpace(value) && value.IndexOfAny(['\r', '\n']) < 0
            ? value
            : throw new ReleaseException($"{name} must be a Git identity that is not empty and has no line breaks.");

    /// <summary>
    /// Creates the changelog editor, or returns null when the changelog is disabled or absent, or when GitHub generates the release notes.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <returns>The changelog editor and its path, or null.</returns>
    public (Changelog Editor, string Path)? ChangelogFor(string root)
    {
        if (ChangelogFormat is ChangelogFormat.Disabled or ChangelogFormat.GitHubReleaseNotes)
        {
            return null;
        }

        var path = RepositoryPath.Resolve(root, Changelog, "changelog");
        if (!File.Exists(path))
        {
            return ChangelogFormat == ChangelogFormat.Automatic && Placeholder is null
                ? null
                : throw new ReleaseException($"The changelog \"{Changelog}\" does not exist.");
        }

        var format = ChangelogFormat == ChangelogFormat.Automatic ? NuGetPackageRelease.Changelog.Detect(File.ReadAllText(path)) : ChangelogFormat;
        if (format == ChangelogFormat.KeepAChangelog && Placeholder is not null)
        {
            throw new ReleaseException("placeholder only applies to Intridea changelogs.");
        }

        return (NuGetPackageRelease.Changelog.For(format, Placeholder), path);
    }

    /// <summary>
    /// The release date in the configured time zone.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <returns>The date.</returns>
    public DateOnly ReleaseDate(DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(Timezone)).DateTime);

    // A release that pushes only its tag cannot commit a next version, and one that commits nothing has nothing for the branch.
    internal void CheckBranchUpdates(string name)
    {
        if (TagUpdates == TagUpdates.None && BranchUpdates != BranchUpdates.None)
        {
            throw new ReleaseException($"{name} sets \"tag-updates\" to \"none\", which releases the source commit as it is, so \"branch-updates\" must be \"none\".");
        }

        if (BranchUpdates == BranchUpdates.None && NextVersion.Kind != NextVersionKind.Disabled)
        {
            throw new ReleaseException($"{name} sets \"next-version\" to \"{NextVersion}\", but a release with \"branch-updates\" set to \"none\" does not change the branch. Remove \"next-version\", or set it to \"disabled\".");
        }
    }

    private Configuration Validated(string name)
    {
        if (ChangelogFormat is ChangelogFormat.Disabled or ChangelogFormat.KeepAChangelog or ChangelogFormat.GitHubReleaseNotes && Placeholder is not null)
        {
            throw new ReleaseException($"{name} sets \"placeholder\", which only applies to Intridea changelogs.");
        }

        if (Destinations.Contains(Destination.Container) != (Containers.Count > 0))
        {
            throw new ReleaseException(Containers.Count > 0
                ? $"{name} sets \"containers\" without \"container\" in \"destinations\"."
                : $"{name} lists \"container\" in \"destinations\" without \"containers\".");
        }

        if (Containers.Count > 0 && (!ReleasesOnGitHub || Assets.Count == 0))
        {
            throw new ReleaseException($"{name} sets \"containers\", which needs \"github\" in \"destinations\", and \"assets\" that provide the image files.");
        }

        if (ChangelogFormat == ChangelogFormat.GitHubReleaseNotes && !ReleasesOnGitHub)
        {
            throw new ReleaseException($"{name} sets \"changelog-format\" to \"github-release-notes\", which needs \"github\" in \"destinations\".");
        }

        if (Placeholder is not null)
        {
            _ = new IntrideaChangelog(Placeholder);
        }

        // A maintenance branch could choose a version that belongs to a newer line.
        if (Workflow == ReleaseWorkflow.Semantic && Branches is not null)
        {
            throw new ReleaseException($"{name} sets \"branches\", which a semantic workflow does not support.");
        }

        if (Workflow == ReleaseWorkflow.Semantic && NextVersion.Explicit is { IsPrerelease: true } prerelease)
        {
            throw new ReleaseException($"{name} sets \"next-version\" to the prerelease {prerelease}, and a semantic workflow releases only stable versions.");
        }

        if (Channels.Where(channel => channel.Value.Destinations.Contains(Destination.GitHub)).Select(channel => channel.Key).FirstOrDefault() is { } github && !ReleasesOnGitHub)
        {
            throw new ReleaseException($"{name} sets the channel \"{github}\", which releases on GitHub, so it needs \"github\" in \"destinations\", or the channel's \"destinations\" [\"nuget\"].");
        }

        CheckBranchUpdates(name);
        if (Assets.Count == 0 && Sbom is not ({ Path: not null } or { Include.Count: > 0 }) && (PackageCommand is not null || ArtifactCheckCommand is not null))
        {
            throw new ReleaseException($"{name} sets \"{(PackageCommand is not null ? "package-command" : "artifact-check-command")}\" without \"assets\", an \"sbom\" path, or an \"sbom\" with \"include\".");
        }

        if (Assets.Count > 0 && PackageCommand is null && Download.Count == 0)
        {
            throw new ReleaseException($"{name} sets \"assets\" without \"package-command\" or \"download\", which provide them.");
        }

        if (Assets.Count > 0 && ArtifactCheckCommand is null)
        {
            throw new ReleaseException($"{name} sets \"assets\" without \"artifact-check-command\", which checks them.");
        }

        if (Assets.Count > 0 && !ReleasesOnGitHub)
        {
            throw new ReleaseException($"{name} sets \"assets\", which needs \"github\" in \"destinations\".");
        }

        if (Sbom is not null && !ReleasesOnGitHub)
        {
            throw new ReleaseException($"{name} sets \"sbom\", which needs \"github\" in \"destinations\".");
        }

        return this;
    }

    private static List<ContainerTarget> ContainerEntries(JsonElement value, string setting)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
        {
            throw new ReleaseException($"{setting} must be a non-empty array of objects.");
        }

        var entries = new List<ContainerTarget>();
        var seen = new HashSet<(string, string)>();
        foreach (var item in value.EnumerateArray())
        {
            var entry = Container(item, $"{setting} entry {entries.Count + 1}");
            if (!seen.Add((entry.Registry.ToLowerInvariant(), entry.Repository)))
            {
                throw new ReleaseException($"{setting} lists {entry.Name} more than once.");
            }

            entries.Add(entry);
        }

        return entries;
    }

    private static ContainerTarget Container(JsonElement value, string setting)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ReleaseException($"{setting} must be an object.");
        }

        string? registry = null, repository = null, username = null, token = null;
        var auth = ContainerAuth.GitHubToken;
        List<string>? images = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw new ReleaseException($"{setting} sets \"{property.Name}\" more than once.");
            }

            var name = $"{setting} setting \"{property.Name}\"";
            switch (property.Name)
            {
                case "registry":
                    registry = RegistryHost(String(property.Value, name), name);
                    break;
                case "repository":
                    repository = String(property.Value, name);
                    if (!ContainerRepository().IsMatch(repository))
                    {
                        throw new ReleaseException($"{name} must be lowercase letters, digits, '.', '_', and '-' in parts separated by '/', such as owner/widget.");
                    }

                    break;
                case "images":
                    images = property.Value.ValueKind == JsonValueKind.Array && property.Value.GetArrayLength() > 0
                        ? [.. property.Value.EnumerateArray().Select(pattern => Glob.Parse(String(pattern, name), name).Pattern)]
                        : throw new ReleaseException($"{name} must be a non-empty array of globs over asset names.");
                    break;
                case "auth":
                    auth = String(property.Value, name) switch
                    {
                        "github-token" => ContainerAuth.GitHubToken,
                        "variables" => ContainerAuth.Variables,
                        _ => throw new ReleaseException($"{name} must be \"github-token\" or \"variables\"."),
                    };
                    break;
                case "username-variable":
                    username = String(property.Value, name);
                    break;
                case "token-variable":
                    token = String(property.Value, name);
                    break;
                default:
                    throw new ReleaseException($"{setting} has an unknown setting \"{property.Name}\".");
            }
        }

        if (registry is null || repository is null || images is null)
        {
            throw new ReleaseException($"{setting} needs \"registry\", \"repository\", and \"images\".");
        }

        if (auth == ContainerAuth.GitHubToken && (username ?? token) is not null)
        {
            throw new ReleaseException($"{setting} takes \"username-variable\" and \"token-variable\" only with \"auth\": \"variables\".");
        }

        if (auth == ContainerAuth.Variables && (username is null || token is null))
        {
            throw new ReleaseException($"{setting} with \"auth\": \"variables\" needs \"username-variable\" and \"token-variable\".");
        }

        var entry = new ContainerTarget { Registry = registry, Repository = repository, Images = images, Auth = auth, UsernameVariable = username, TokenVariable = token };
        entry.CheckLogin(setting);
        return entry;
    }

    // A host, with an optional port, and nothing that would change which server a URL goes to.
    private static string RegistryHost(string value, string setting) =>
        value.IndexOfAny(['/', '\\', '?', '#', '@', '%']) < 0 && !value.Any(char.IsWhiteSpace)
            && Uri.TryCreate($"https://{value}/", UriKind.Absolute, out var url) && url.Host.Length > 0 && url.AbsolutePath == "/"
            ? value
            : throw new ReleaseException($"{setting} must be a registry host, such as ghcr.io.");

    [GeneratedRegex(@"\A[a-z0-9]+(?:[._-]+[a-z0-9]+)*(?:/[a-z0-9]+(?:[._-]+[a-z0-9]+)*)*\z")]
    private static partial Regex ContainerRepository();

    private static string String(JsonElement value, string setting) =>
        value.ValueKind == JsonValueKind.String && value.GetString()!.Trim().Length > 0
            ? value.GetString()!
            : throw new ReleaseException($"{setting} must be a non-empty string.");

    internal static int Integer(JsonElement value, string setting, int minimum, int maximum) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= minimum && number <= maximum
            ? number
            : throw new ReleaseException($"{setting} must be a whole number from {minimum} to {maximum}.");

    private static IReadOnlyList<string> Command(JsonElement value, string setting) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && item.GetString()!.Length > 0)
            ? [.. value.EnumerateArray().Select(item => item.GetString()!)]
            : throw new ReleaseException($"{setting} must be a non-empty array of non-empty strings, such as [\"dotnet\", \"test\"].");

    private static IReadOnlyList<IReadOnlyList<string>> Commands(JsonElement value, string setting) =>
        value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Select((item, index) => Command(item, $"{setting} item {index + 1}"))]
            : throw new ReleaseException($"{setting} must be an array of commands, such as [[\"dotnet\", \"test\"]].");

    private static IReadOnlyList<string> BranchNames(JsonElement value, string setting) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && item.GetString()!.Trim().Length > 0)
            ? [.. value.EnumerateArray().Select(item => item.GetString()!)]
            : throw new ReleaseException($"{setting} must be a non-empty array of branch names, such as [\"master\", \"1-2-stable\"].");

    private static IReadOnlyList<string> AssetPatterns(JsonElement value, string setting, string example)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0 || !value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && item.GetString()!.Length > 0))
        {
            throw new ReleaseException($"{setting} must be a non-empty array of globs, such as [\"{example}\"].");
        }

        var patterns = value.EnumerateArray().Select(item => item.GetString()!).ToList();
        foreach (var pattern in patterns)
        {
            if (!IsInside(pattern))
            {
                throw new ReleaseException($"{setting} must be relative paths inside the repository with forward slashes, without . or .. segments or a colon, not \"{pattern}\".");
            }

            _ = Glob.Parse(pattern, setting);
        }

        return patterns;
    }

    private static bool IsInside(string path) =>
        !path.Contains('\\', StringComparison.Ordinal) && !path.Contains(':', StringComparison.Ordinal) && !path.Split('/').Any(segment => segment is "" or "." or "..");

    private static SbomSource SbomSetting(JsonElement value, string setting)
    {
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } path)
        {
            return SbomSource.FromPath(SbomPath(path, setting));
        }

        if (value.ValueKind != JsonValueKind.Object || !value.EnumerateObject().Any())
        {
            throw new ReleaseException($"{setting} must be a path, such as \"artifacts/widget.spdx.json\", or {{ \"generate\": \"cyclonedx\" }}.");
        }

        SbomFormat? format = null;
        IReadOnlyList<string>? include = null;
        foreach (var property in value.EnumerateObject())
        {
            if (property.Name switch { "generate" => format is not null, "include" => include is not null, _ => false })
            {
                throw new ReleaseException($"{setting} sets \"{property.Name}\" more than once.");
            }

            switch (property.Name)
            {
                case "generate":
                    format = property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == "cyclonedx"
                        ? SbomFormat.CycloneDx
                        : throw new ReleaseException($"{setting} must set \"generate\" to \"cyclonedx\", the only format that npr generates.");
                    break;
                case "include":
                    include = IncludePatterns(property.Value, $"{setting} \"include\"");
                    break;
                default:
                    throw new ReleaseException($"{setting} has an unknown setting \"{property.Name}\".");
            }
        }

        return SbomSource.Generate(format ?? throw new ReleaseException($"{setting} sets \"include\" without \"generate\": \"cyclonedx\"."), include);
    }

    private static IReadOnlyList<string> IncludePatterns(JsonElement value, string setting)
    {
        var patterns = AssetPatterns(value, setting, "artifacts/portal.cdx.json");
        if (patterns.GroupBy(pattern => pattern).FirstOrDefault(group => group.Count() > 1) is { } repeated)
        {
            throw new ReleaseException($"{setting} lists \"{repeated.Key}\" more than once.");
        }

        // The names that globs find are checked when the files exist.
        return patterns.Where(pattern => !Glob.HasWildcards(pattern)).GroupBy(pattern => pattern.Split('/')[^1]).FirstOrDefault(group => group.Count() > 1) is { } same
            ? throw new ReleaseException($"{setting} lists two files with the name {same.Key}. Rename one.")
            : patterns;
    }

    private static string SbomPath(string path, string setting) => IsInside(path) && !path.Split('/').Contains(".git")
        ? path
        : throw new ReleaseException($"{setting} must be the relative path of a file inside the repository with forward slashes, without . or .. segments or a colon, not \"{path}\".");

    private static IReadOnlyList<string> PackagePatterns(JsonElement value, string setting)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0 || !value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && item.GetString()!.Length > 0))
        {
            throw new ReleaseException($"{setting} must be a non-empty array of package paths or globs, such as [\"build/*.props\"].");
        }

        var patterns = value.EnumerateArray().Select(item => item.GetString()!).ToList();
        foreach (var pattern in patterns)
        {
            if (pattern.StartsWith('/') || pattern.Contains('\\', StringComparison.Ordinal) || pattern.Split('/').Any(segment => segment is "" or "." or ".."))
            {
                throw new ReleaseException($"{setting} must be paths inside the package with forward slashes, without . or .. segments, not \"{pattern}\".");
            }

            _ = Glob.Parse(pattern, setting);
        }

        return patterns;
    }

    private static IReadOnlyList<Download> Downloads(JsonElement value, string setting) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
            ? [.. value.EnumerateArray().Select((item, index) => NuGetPackageRelease.Download.Parse(item, $"{setting} item {index + 1}"))]
            : throw new ReleaseException($"{setting} must be a non-empty array of downloads, such as [{{\"artifact\": \"binary-*\", \"into\": \"artifacts/downloads\"}}].");

    private static IReadOnlyList<Reference> References(JsonElement value, string setting) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
            ? [.. value.EnumerateArray().Select((item, index) => Reference.Parse(item, $"{setting} item {index + 1}"))]
            : throw new ReleaseException($"{setting} must be a non-empty array of references, such as [{{\"file\": \"README.md\", \"pattern\": \"--version (\\\\d+\\\\.\\\\d+\\\\.\\\\d+)\"}}].");

    private static string RemoteName(string value, string setting) =>
        value.StartsWith('-') || value.Any(char.IsWhiteSpace)
            ? throw new ReleaseException($"{setting} must be a Git remote name.")
            : value;

    private static Dictionary<string, Channel> ChannelMap(JsonElement value, string setting)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ReleaseException($"{setting} must be an object of channels, such as {{\"next\": {{}}}}.");
        }

        var channels = new Dictionary<string, Channel>(StringComparer.Ordinal);
        foreach (var channel in value.EnumerateObject())
        {
            if (!NuGetPackageRelease.PrereleaseChannel.IsValidName(channel.Name))
            {
                throw new ReleaseException($"{setting} has the channel \"{channel.Name}\", but a channel name must be lowercase letters, digits, and hyphens, starting with a letter, and not {string.Join(", ", NuGetPackageRelease.PrereleaseChannel.Reserved)}.");
            }

            if (!channels.TryAdd(channel.Name, Channel.Parse(channel.Value, $"{setting} channel \"{channel.Name}\"")))
            {
                throw new ReleaseException($"{setting} has the channel \"{channel.Name}\" more than once.");
            }
        }

        return channels;
    }

    private static string Repository(string value, string setting) =>
        value.Split('/') is [{ Length: > 0 } owner, { Length: > 0 } repo] && !owner.Any(char.IsWhiteSpace) && !repo.Any(char.IsWhiteSpace)
            ? value
            : throw new ReleaseException($"{setting} must look like \"owner/name\".");

    private static string TimeZoneId(string value, string setting)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(value);
            return value;
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new ReleaseException($"{setting} must be a known time zone such as \"UTC\" or \"America/New_York\", not \"{value}\".", exception);
        }
    }

    private static ChangelogFormat Format(string value, string setting) => value switch
    {
        "automatic" => ChangelogFormat.Automatic,
        "intridea" => ChangelogFormat.Intridea,
        "keep-a-changelog" => ChangelogFormat.KeepAChangelog,
        "disabled" => ChangelogFormat.Disabled,
        "github-release-notes" => ChangelogFormat.GitHubReleaseNotes,
        _ => throw new ReleaseException($"{setting} must be \"automatic\", \"intridea\", \"keep-a-changelog\", \"disabled\" or \"github-release-notes\"."),
    };

    private static ReleaseWorkflow WorkflowName(string value, string setting) => value switch
    {
        "numeric" => ReleaseWorkflow.Numeric,
        "semantic" => ReleaseWorkflow.Semantic,
        _ => throw new ReleaseException($"{setting} must be \"numeric\" or \"semantic\"."),
    };

    private static BranchUpdates Updates(string value, string setting) => value switch
    {
        "push" => BranchUpdates.Push,
        "pull-request" => BranchUpdates.PullRequest,
        "none" => BranchUpdates.None,
        _ => throw new ReleaseException($"{setting} must be \"push\", \"pull-request\" or \"none\"."),
    };

    private static TagUpdates Tagging(string value, string setting) => value switch
    {
        "commit" => TagUpdates.Commit,
        "none" => TagUpdates.None,
        _ => throw new ReleaseException($"{setting} must be \"commit\" or \"none\"."),
    };

    private static NextVersion Next(string value, string setting)
    {
        if (value == "patch")
        {
            return NextVersion.Patch;
        }

        if (value == "disabled")
        {
            return NextVersion.Disabled;
        }

        try
        {
            return new NextVersion(NextVersionKind.Explicit, ReleaseVersion.Parse(value));
        }
        catch (ReleaseException exception)
        {
            throw new ReleaseException($"{setting} must be \"patch\", \"disabled\" or a version such as \"1.2.3\".", exception);
        }
    }
}

/// <summary>
/// The settings of one channel in <c>channels</c> of <c>npr.json</c>.
/// </summary>
public sealed record Channel
{
    /// <summary>
    /// Where the channel releases, written <c>"destinations": ["github", "nuget"]</c>. The default is GitHub only.
    /// </summary>
    public IReadOnlyList<Destination> Destinations { get; init; } = [Destination.GitHub];

    /// <summary>
    /// How many builds of the channel to keep on GitHub, written <c>"keep": 10</c>, or null to keep all. Each build deletes the GitHub prereleases of older builds, and their tags unless the channel publishes to nuget.org.
    /// </summary>
    public int? Keep { get; init; }

    internal static Channel Parse(JsonElement value, string setting)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ReleaseException($"{setting} must be an object, such as {{}}.");
        }

        var settings = new Channel();
        foreach (var property in value.EnumerateObject())
        {
            settings = property.Name switch
            {
                "destinations" => settings with { Destinations = DestinationList(property.Value, $"{setting} setting \"destinations\"", "[\"github\"]") },
                "keep" => settings with { Keep = Configuration.Integer(property.Value, $"{setting} setting \"keep\"", 1, 1000) },
                _ => throw new ReleaseException($"{setting} has an unknown setting \"{property.Name}\"."),
            };
        }

        if (settings.Keep is not null && !settings.Destinations.Contains(Destination.GitHub))
        {
            throw new ReleaseException($"{setting} sets \"keep\", which deletes GitHub prereleases, so its \"destinations\" must include \"github\".");
        }

        return settings;
    }

    internal static IReadOnlyList<Destination> DestinationList(JsonElement value, string setting, string example, bool containers = false)
    {
        var message = $"{setting} must list one or more of {(containers ? "\"nuget\", \"github\", and \"container\"" : "\"nuget\" and \"github\"")}, such as {example}.";
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
        {
            throw new ReleaseException(message);
        }

        var destinations = new List<Destination>();
        foreach (var item in value.EnumerateArray())
        {
            var destination = item.ValueKind != JsonValueKind.String ? throw new ReleaseException(message) : item.GetString() switch
            {
                "nuget" => Destination.NuGet,
                "github" => Destination.GitHub,
                "container" when containers => Destination.Container,
                _ => throw new ReleaseException(message),
            };
            if (destinations.Contains(destination))
            {
                throw new ReleaseException($"{setting} lists \"{item.GetString()}\" more than once.");
            }

            destinations.Add(destination);
        }

        return destinations;
    }
}
