namespace NuGetPackageRelease;

/// <summary>
/// The steps of a release, in the order they run.
/// </summary>
public enum ReleaseStep
{
    /// <summary>
    /// Checks the branch, the work tree, the remote, the version, and the tag.
    /// </summary>
    Capture,

    /// <summary>
    /// Writes the release version and dates the changelog, or generates the release notes.
    /// </summary>
    Prepare,

    /// <summary>
    /// Runs the validation commands on the prepared files, before the release commit.
    /// </summary>
    Validate,

    /// <summary>
    /// Commits the release.
    /// </summary>
    Commit,

    /// <summary>
    /// Downloads files, packs once, verifies the packages in a consumer, and builds, keeps, and checks the release assets.
    /// </summary>
    Build,

    /// <summary>
    /// Creates the local tag and the recovery bundle.
    /// </summary>
    Tag,

    /// <summary>
    /// Publishes the packages to nuget.org.
    /// </summary>
    Publish,

    /// <summary>
    /// Pushes the release commit and tag together. A channel prerelease pushes only its tag, before <see cref="Publish"/>.
    /// </summary>
    Push,

    /// <summary>
    /// Creates or updates the GitHub Release.
    /// </summary>
    Host,

    /// <summary>
    /// Moves the floating tags, such as <c>v1</c> and <c>v1.2</c>, to the release commit. It runs only for a stable release with <see cref="Configuration.FloatingTags"/>.
    /// </summary>
    FloatingTags,

    /// <summary>
    /// Advances to the next development version, commits, and pushes.
    /// </summary>
    Next,

    /// <summary>
    /// Waits until nuget.org serves the released packages and compares them.
    /// </summary>
    Verify,
}

/// <summary>
/// How far a run goes.
/// </summary>
public enum ReleaseMode
{
    /// <summary>
    /// Stops after the local tag, without publishing or pushing.
    /// </summary>
    Prepare,

    /// <summary>
    /// Runs every step.
    /// </summary>
    Release,

    /// <summary>
    /// Runs the steps up to the local tag as the first phase of a release, and keeps the manifest of the prepared files. Unlike <see cref="Prepare"/>, a failure runs the failure callbacks.
    /// </summary>
    PreparePhase,

    /// <summary>
    /// Completes a release that <see cref="PreparePhase"/> prepared in the same checkout: checks the kept files against their manifest and the preserved artifact, then publishes them without packing again, pushes, hosts, advances, and verifies.
    /// </summary>
    PublishPhase,
}

/// <summary>
/// Whether nuget.org serves the released packages.
/// </summary>
public enum VerificationStatus
{
    /// <summary>
    /// Nothing was published yet.
    /// </summary>
    Pending,

    /// <summary>
    /// nuget.org serves every package with the released contents.
    /// </summary>
    Verified,

    /// <summary>
    /// nuget.org did not serve every package within the time limit.
    /// </summary>
    NotVisible,
}

/// <summary>
/// What happened to one package in a release.
/// </summary>
/// <param name="Id">The package ID.</param>
/// <param name="FileName">The file name.</param>
/// <param name="ContentDigest">The content digest.</param>
/// <param name="Outcome">Whether the package was published now, already published with the same contents, or not published yet.</param>
public sealed record ReleasedPackage(string Id, string FileName, string ContentDigest, string Outcome);

/// <summary>
/// The outcome of a release.
/// </summary>
/// <param name="Version">The released version.</param>
/// <param name="Tag">The tag.</param>
/// <param name="Commit">The release commit.</param>
/// <param name="Packages">The packages and symbol packages.</param>
/// <param name="NextVersion">The next development version, when one was committed.</param>
/// <param name="DevelopmentCommit">The commit with the next development version.</param>
/// <param name="Verification">Whether nuget.org serves the packages.</param>
/// <param name="Attempts">How many times verification looked.</param>
public sealed record ReleaseResult(ReleaseVersion Version, string Tag, string Commit, IReadOnlyList<ReleasedPackage> Packages, ReleaseVersion? NextVersion, string? DevelopmentCommit, VerificationStatus Verification, int Attempts)
{
    /// <summary>
    /// The build provenance attestation of the published files and container images, or null without one.
    /// </summary>
    public ReleaseAttestation? Attestation { get; init; }

    /// <summary>
    /// The SBOM attestation of the published files and container images, or null without one.
    /// </summary>
    public ReleaseAttestation? SbomAttestation { get; init; }

    /// <summary>
    /// The files that each attestation covers: the packages, the release assets with the SBOM, and their inventory, or empty without an attestation.
    /// </summary>
    public IReadOnlyList<ReleaseAsset> AttestedFiles { get; init; } = [];

    /// <summary>
    /// The container images that each attestation covers, or empty without an attestation or without images.
    /// </summary>
    public IReadOnlyList<ReleaseImage> AttestedImages { get; init; } = [];

    /// <summary>
    /// The release assets with the SBOM, and the inventory that lists them, or empty without any.
    /// </summary>
    public IReadOnlyList<ReleaseAsset> Assets { get; init; } = [];

    /// <summary>
    /// The prerelease channel of a channel prerelease, or null for a release of the version file.
    /// </summary>
    public string? PrereleaseChannel { get; init; }

    /// <summary>
    /// The floating tags that point at the release commit, such as <c>v1</c> and <c>v1.2</c>. It is empty without <see cref="Configuration.FloatingTags"/>.
    /// </summary>
    public IReadOnlyList<string> FloatingTags { get; init; } = [];

    /// <summary>
    /// The URL of the pull request that brings the release to its branch, or null when the release has none.
    /// </summary>
    public string? PullRequest { get; init; }
}

/// <summary>
/// A kind of attestation that a workflow creates for the files and container images of a release.
/// </summary>
public enum AttestationKind
{
    /// <summary>
    /// <c>build-provenance</c>: which workflow run signed the files and images.
    /// </summary>
    BuildProvenance,

    /// <summary>
    /// <c>sbom</c>: the SBOM of <see cref="Configuration.Sbom"/>, signed for the files and images.
    /// </summary>
    Sbom,
}

/// <summary>
/// An attestation that the workflow created for the prepared files and container images before the publish phase.
/// </summary>
/// <param name="Id">The attestation ID.</param>
/// <param name="Url">The URL of the attestation, when the workflow reported one.</param>
public sealed record ReleaseAttestation(string Id, string? Url);

/// <summary>
/// The outcome of a preflight, which checks what a release needs without changing anything.
/// </summary>
/// <param name="Version">The version that a release would publish.</param>
/// <param name="Tag">The tag.</param>
/// <param name="Branch">The branch that a release would push.</param>
/// <param name="Checks">What each check found, including warnings.</param>
public sealed record PreflightResult(ReleaseVersion Version, string Tag, string Branch, IReadOnlyList<string> Checks);

/// <summary>
/// What a hook sees.
/// </summary>
/// <param name="Step">The step.</param>
/// <param name="Root">The repository root.</param>
/// <param name="Version">The release version.</param>
/// <param name="NextVersion">The next development version, or null when disabled.</param>
/// <param name="Packages">The packed packages, once the build step has run.</param>
/// <param name="Completed">The steps that already ran.</param>
public sealed record ReleaseHookContext(ReleaseStep Step, string Root, ReleaseVersion Version, ReleaseVersion? NextVersion, PackedPackages? Packages, IReadOnlyList<ReleaseStep> Completed)
{
    /// <summary>
    /// The <c>SOURCE_DATE_EPOCH</c> that the commands of the release get, or null when they get none. A hook that builds a file passes it on, so that a rerun builds the same file.
    /// </summary>
    public string? SourceDateEpoch { get; init; }
}

/// <summary>
/// Code that runs before or after release steps, in the order it was added.
/// Only prepare and next hooks may change files, and the release commits their changes.
/// </summary>
public sealed class LifecycleHooks
{
    private readonly List<(ReleaseStep Step, bool Before, Action<ReleaseHookContext> Hook)> hooks = [];
    private readonly List<Action<ReleaseResult>> successes = [];
    private readonly List<Action<Exception>> failures = [];

    /// <summary>
    /// Adds a hook that runs before a step.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="hook">The hook.</param>
    /// <returns>These hooks.</returns>
    public LifecycleHooks Before(ReleaseStep step, Action<ReleaseHookContext> hook) => Add(step, before: true, hook);

    /// <summary>
    /// Adds a hook that runs after a step.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="hook">The hook.</param>
    /// <returns>These hooks.</returns>
    public LifecycleHooks After(ReleaseStep step, Action<ReleaseHookContext> hook) => Add(step, before: false, hook);

    /// <summary>
    /// Adds a hook that runs once after a whole release succeeds, and not after a prepare. When it throws, npr reports that the release succeeded but the hook failed, and fails.
    /// </summary>
    /// <param name="hook">The hook, which gets the result.</param>
    /// <returns>These hooks.</returns>
    public LifecycleHooks OnSuccess(Action<ReleaseResult> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        successes.Add(hook);
        return this;
    }

    /// <summary>
    /// Adds a hook that runs once after a release fails, and not after a prepare. An exception that it throws is reported, and never replaces the error of the release.
    /// </summary>
    /// <param name="hook">The hook, which gets the error.</param>
    /// <returns>These hooks.</returns>
    public LifecycleHooks OnFailure(Action<Exception> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        failures.Add(hook);
        return this;
    }

    internal IReadOnlyList<Action<ReleaseResult>> Successes => successes;

    internal IReadOnlyList<Action<Exception>> Failures => failures;

    internal IEnumerable<Action<ReleaseHookContext>> For(ReleaseStep step, bool before) =>
        hooks.Where(hook => hook.Step == step && hook.Before == before).Select(hook => hook.Hook);

    private LifecycleHooks Add(ReleaseStep step, bool before, Action<ReleaseHookContext> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        hooks.Add((step, before, hook));
        return this;
    }
}

/// <summary>
/// The services and settings of a release.
/// </summary>
public sealed record ReleaseOptions
{
    /// <summary>
    /// A directory in the repository.
    /// </summary>
    public required string Root { get; init; }

    /// <summary>
    /// An empty or new directory outside the repository for the packages, the consumer, the release assets, and the bundle.
    /// </summary>
    public required string ArtifactDirectory { get; init; }

    /// <summary>
    /// The configuration.
    /// </summary>
    public Configuration Config { get; init; } = new();

    /// <summary>
    /// Runs <c>git</c>, <c>dotnet</c>, and the validation commands.
    /// </summary>
    public ProcessRunner Runner { get; init; } = new();

    /// <summary>
    /// The commit and tag identity, or null to use Git's configuration.
    /// </summary>
    public (string Name, string Email)? Identity { get; init; }

    /// <summary>
    /// The release version, instead of the version in the version file.
    /// A version such as <c>1.2.0-next.4</c> is a build of the channel <c>next</c> when the configuration declares that channel. It must be the next build of the channel, or the build that the commit already has.
    /// </summary>
    public ReleaseVersion? Version { get; init; }

    /// <summary>
    /// The default branch, instead of the configured or remote default branch.
    /// </summary>
    public string? DefaultBranch { get; init; }

    /// <summary>
    /// The prerelease channel, such as <c>next</c>, to release a channel prerelease of the checked-out commit instead of the version file, or null. It must be one of the <c>channels</c> of the configuration.
    /// A channel prerelease is <c>X.Y.Z-channel.N</c>, where <c>X.Y.Z</c> is the next stable version and <c>N</c> follows the highest tag of the channel on the remote. Its release commit is on no branch, and only its tag is pushed.
    /// </summary>
    public string? PrereleaseChannel { get; init; }

    /// <summary>
    /// The branch that started the run, such as the branch that CI tested before a <c>workflow_run</c>, or null when unknown.
    /// A channel prerelease of a detached HEAD builds this branch when it is a release branch, and the default branch otherwise.
    /// When the branches of the configuration leave out the default branch, the first listed branch takes its place.
    /// </summary>
    public string? SourceBranch { get; init; }

    /// <summary>
    /// The branch that a detached HEAD is released for, as if it were checked out, or null.
    /// It must be a release branch. A release that pushes to its branch still needs HEAD at the tip of the branch. A version that was already released from another commit is refused.
    /// </summary>
    public string? DetachedBranch { get; init; }

    /// <summary>
    /// The nuget.org client, which publishes the packages.
    /// </summary>
    public required NuGetClient Publisher { get; init; }

    /// <summary>
    /// Returns the API key, called once and only when a package needs pushing.
    /// </summary>
    public required Func<string> ApiKey { get; init; }

    /// <summary>
    /// Checks the nuget.org credentials for a preflight without publishing, and describes what it found. Null skips the check.
    /// </summary>
    public Func<string>? CredentialsCheck { get; init; }

    /// <summary>
    /// The GitHub client of the remote that a preflight reads the rulesets from, or null when the remote is not on GitHub.
    /// </summary>
    public GitHubClient? Rulesets { get; init; }

    /// <summary>
    /// Publishes the images of <c>containers</c> to their registries, or null when there are none.
    /// </summary>
    public ContainerPublisher? Containers { get; init; }

    /// <summary>
    /// The GitHub client that makes the GitHub Release, or null to skip it.
    /// </summary>
    public GitHubClient? Host { get; init; }

    /// <summary>
    /// Opens the release pull requests on GitHub. A release needs it when <see cref="Configuration.BranchUpdates"/> is <see cref="BranchUpdates.PullRequest"/>.
    /// </summary>
    public GitHubClient? PullRequests { get; init; }

    /// <summary>
    /// The attempt of the workflow run. The branch may have moved since the first attempt of a release that opens a pull request.
    /// </summary>
    public int RunAttempt { get; init; } = 1;

    /// <summary>
    /// The release artifact that the publish phase downloads again and compares with the kept files before it publishes, or null to skip the check.
    /// </summary>
    public PreservedArtifact? PreservedArtifact { get; init; }

    /// <summary>
    /// Whether the publish phase fails without <see cref="PreservedArtifact"/>, as in GitHub Actions, where the workflow uploads the release artifact. The failure runs the failure callbacks.
    /// </summary>
    public bool RequirePreservedArtifact { get; init; }

    /// <summary>
    /// The build provenance attestation of the prepared files, which the publish phase records in its result.
    /// </summary>
    public ReleaseAttestation? Attestation { get; init; }

    /// <summary>
    /// The SBOM attestation of the prepared files, which the publish phase records in its result.
    /// </summary>
    public ReleaseAttestation? SbomAttestation { get; init; }

    /// <summary>
    /// The attestations that the workflow was asked for. The publish phase fails without <see cref="Attestation"/> or <see cref="SbomAttestation"/> of a kind in the list, and every phase fails when the list has <see cref="AttestationKind.Sbom"/> and the configuration has no SBOM. The failure runs the failure callbacks.
    /// </summary>
    public IReadOnlyList<AttestationKind> Attestations { get; init; } = [];

    /// <summary>
    /// Downloads the files of the <c>download</c> setting, or null when there are none.
    /// </summary>
    public FileDownloader? Downloader { get; init; }

    /// <summary>
    /// Generates the release notes instead of the changelog, or null to read the changelog. npr never reads or changes the changelog when this is set.
    /// </summary>
    public IReleaseNotesProvider? ReleaseNotes { get; init; }

    /// <summary>
    /// The sources the consumer check uses for dependencies outside the release.
    /// </summary>
    public IReadOnlyList<string> ConsumerSources { get; init; } = PackageConsumer.NuGetOrg;

    /// <summary>
    /// The clock, for the changelog date.
    /// </summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Waits between verification attempts.
    /// </summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

    /// <summary>
    /// Receives progress messages.
    /// </summary>
    public Action<string> Progress { get; init; } = _ => { };

    /// <summary>
    /// The hooks.
    /// </summary>
    public LifecycleHooks Hooks { get; init; } = new();
}

/// <summary>
/// Runs a release: capture, prepare, validate, commit, build, tag, publish, push, host, next, and verify.
/// </summary>
/// <param name="options">The services and settings.</param>
public sealed class ReleaseEngine(ReleaseOptions options)
{
    // An exact version of a declared channel is a build of that channel.
    private readonly ReleaseOptions options = options is { PrereleaseChannel: null } && PrereleaseChannel.Of(options.Version, options.Config) is { } named
        ? options with { PrereleaseChannel = named }
        : options;

    private readonly List<ReleaseStep> completed = [];
    private Git git = null!;
    private ReleaseVersion version = null!;
    private ReleaseVersion? next;
    private string? sourceDateEpoch;
    private PackedPackages? packages;
    private ReleaseAssets? assets;
    private List<ReleaseAsset> attested = [];
    private IReadOnlyList<ReleaseImage> images = [];

    // The commits that a release with a pull request leaves checked out when it fails and when it succeeds, so that the local branch matches the remote.
    private (string Failed, string Succeeded)? checkout;

    // A long history lists only the newest commits in the notes of a channel prerelease.
    private const int MaximumNoteCommits = 50;

    private Configuration Config => options.Config;

    private NuGetVerifier Verifier => new(options.Publisher, options.Sleep, options.Progress);

    /// <summary>
    /// Runs the release.
    /// </summary>
    /// <param name="mode">Whether to run every step, stop after the local tag, or run one phase of a release.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="ReleaseException">A step failed.</exception>
    public ReleaseResult Run(ReleaseMode mode)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (mode == ReleaseMode.Prepare)
        {
            try
            {
                return Release(mode);
            }
            catch
            {
                Return(checkout?.Failed);
                throw;
            }
        }

        ReleaseResult result;
        try
        {
            result = Release(mode);
        }
        catch (Exception exception)
        {
            // Any error of a step or a hook runs the failure callbacks, and is then rethrown unchanged.
            Return(checkout?.Failed);
            Failed(exception);
            throw;
        }

        // The prepare phase is only half of a release, so the publish phase runs the success callbacks.
        if (mode != ReleaseMode.PreparePhase)
        {
            Return(checkout?.Succeeded);
            Succeeded(result);
            Retain(result.Tag);
        }

        return result;
    }

    // Moves the branch of the checkout back, unless that would touch changes that the release did not commit.
    private void Return(string? commit)
    {
        try
        {
            if (commit is not null && git.Commit("HEAD") != commit && git.Status().Count == 0)
            {
                git.Advance(commit);
                options.Progress($"Returned the checkout to {commit}.");
            }
        }
        catch (ReleaseException exception)
        {
            options.Progress($"Returning the checkout to {commit} failed. {exception.Message}");
        }
    }

    // The success callbacks run once, after the whole release, and a failing one fails the command.
    private void Succeeded(ReleaseResult result)
    {
        foreach (var hook in options.Hooks.Successes)
        {
            try
            {
                hook(result);
            }
            catch (Exception exception)
            {
                throw new ReleaseException($"The release of {result.Tag} succeeded, but an OnSuccess hook failed. {exception.Message}", exception);
            }
        }

        if (Config.SuccessCommand is { } command)
        {
            try
            {
                Callback(command, new Dictionary<string, string?>(Variables())
                {
                    ["NPR_STATUS"] = "success",
                    ["NPR_TAG"] = result.Tag,
                    ["NPR_RELEASE_COMMIT"] = result.Commit,
                    ["NPR_VERIFICATION"] = System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(result.Verification.ToString()),
                });
            }
            catch (ReleaseException exception)
            {
                throw new ReleaseException($"The release of {result.Tag} succeeded, but the success-command failed. {exception.Message}", exception);
            }
        }
    }

    // The failure callbacks are best effort, and never replace the error of the release.
    private void Failed(Exception error)
    {
        foreach (var hook in options.Hooks.Failures)
        {
            try
            {
                hook(error);
            }
            catch (Exception exception)
            {
                options.Progress($"A failure hook failed: {exception.Message}");
            }
        }

        if (Config.FailureCommand is { } command)
        {
            try
            {
                Callback(command, new Dictionary<string, string?>
                {
                    ["NPR_STATUS"] = "failure",
                    ["NPR_RELEASE_VERSION"] = version?.ToString() ?? string.Empty,
                    ["NPR_NEXT_VERSION"] = next?.ToString() ?? string.Empty,
                    ["NPR_CHANNEL"] = options.PrereleaseChannel ?? string.Empty,
                    ["NPR_ERROR"] = error.Message,
                });
            }
            catch (Exception exception)
            {
                options.Progress($"The failure-command failed: {exception.Message}");
            }
        }
    }

    private void Callback(IReadOnlyList<string> command, Dictionary<string, string?> variables)
    {
        options.Progress($"Running {ProcessRunner.Display(command)}.");
        options.Runner.Check(command, git?.Root ?? Path.GetFullPath(options.Root), variables);
    }

    private ReleaseResult Release(ReleaseMode mode)
    {
        // Callbacks read these, so a second run never reports the state of the first.
        git = null!;
        version = null!;
        next = null;
        checkout = null;
        CheckReleaseNotes();
        CheckContainers();
        CheckSbom();
        Config.CheckBranchUpdates("The configuration");
        if (mode is ReleaseMode.Release or ReleaseMode.PublishPhase && options.PrereleaseChannel is null && ReleasesContainers && options.Host is null)
        {
            throw new ReleaseException(ContainersNeedGitHub);
        }

        // Without nuget.org, the GitHub Release is where the packages go.
        if (mode is ReleaseMode.Release or ReleaseMode.PublishPhase && options.PrereleaseChannel is null && !Config.Destinations.Contains(Destination.NuGet) && options.Host is null)
        {
            throw new ReleaseException(GitHubOnlyNeedsGitHub);
        }

        git = Git.Open(options.Root, options.Runner, options.Identity);
        var root = git.Root;
        var artifacts = Path.GetFullPath(options.ArtifactDirectory);
        if (Inside(artifacts, root) || InsideRepository(artifacts, root))
        {
            throw new ReleaseException($"The artifact directory {artifacts} must be outside the repository.");
        }

        if (mode == ReleaseMode.PublishPhase)
        {
            return PublishPrepared(root, artifacts);
        }

        if (Directory.Exists(artifacts) && Directory.EnumerateFileSystemEntries(artifacts).Any())
        {
            throw new ReleaseException($"The artifact directory {artifacts} must be empty.");
        }

        var remote = Config.Remote;
        var channel = CheckChannel();
        var versionFile = VersionFile.Find(root, Config.VersionFile);
        var guard = Capture(root, versionFile, channel, checkout: true);
        version = guard.Version;
        Remember(guard);
        CaptureTime(guard, channel);
        next = channel is null ? Config.NextVersion.After(version) : null;
        var tag = $"v{version}";

        // A channel release commit is on no branch, so neither a hook nor the release commit moves one.
        if (channel is not null)
        {
            git.Detach();
        }

        GuardStep(root, guard.ReleaseCommit is null);
        string notes = $"Release {version}.";
        string? generated = null;
        var commit = guard.ReleaseCommit;

        // A rerun from the commit the release started from builds its release commit, which the remote already has.
        if (channel is null && commit is not null)
        {
            if (git.LocalTag(tag) is null)
            {
                git.FetchTag(remote, tag);
            }

            if (git.Commit("HEAD") != commit)
            {
                git.Advance(commit);
                options.Progress($"Moved {guard.Branch} to the release commit {commit} of {tag}.");
            }
        }

        // The files that Prepare changed, which a failure before the release commit puts back.
        IReadOnlyList<string>? edits = null;
        try
        {
            if (commit is null)
            {
                Step(ReleaseStep.Prepare, () =>
                {
                    // Notes are generated from the commit the release starts from, before any file changes.
                    generated = channel is null ? Generate(guard.Source, tag) : ChannelNotes(guard.Source, tag, channel, guard.Previous);
                    notes = (channel is null ? Prepare(root, versionFile) : PrepareChannel(versionFile)) ?? generated ?? notes;
                }, editable: true);
                edits = git.ChangedPaths();
                RequireUnchanged(edits);
            }
            else
            {
                notes = (channel is null ? Retained(tag) ?? Notes(root) : ChannelRetained(tag)) ?? notes;
                options.Progress($"Reusing the release commit {commit} of {tag}.");
            }

            Step(ReleaseStep.Validate, () => Validate(root));
            if (commit is null)
            {
                Step(ReleaseStep.Commit, () => commit = CommitRelease());
            }
        }
        catch when (commit is null)
        {
            Restore(edits);
            throw;
        }

        Step(ReleaseStep.Build, () =>
        {
            // Downloads come first, so the packages and the assets can include the files.
            if (Config.Download.Count > 0)
            {
                var downloader = options.Downloader ?? throw new ReleaseException("download needs a downloader in the release options.");
                downloader.Download(root, Config.Download, Path.Combine(artifacts, "downloads"), options.Runner, options.Progress);
            }

            packages = new Packer(Builder()).Pack(root, [.. Config.Pack.Select(argument => argument.Replace("{release-version}", version.ToString(), StringComparison.Ordinal))], version, Path.Combine(artifacts, "packages"));
            ContentAudit.Verify(git, commit!, packages.Packages, Config.GeneratedFiles, Config.Download.Select(entry => entry.Into));
            var report = new PackageConsumer(Builder()).Verify(packages, options.ConsumerSources, Path.Combine(artifacts, "consumer"));
            options.Progress($"Packed {string.Join(", ", packages.All.Select(package => package.FileName))}.");
            if (report.Skipped.Count > 0)
            {
                options.Progress($"The consumer check skipped {string.Join(", ", report.Skipped)}, which are neither libraries nor tools.");
            }

            if (Config.Assets.Count > 0 || Config.Sbom is not null)
            {
                assets = BuildAssets(root, artifacts, commit!);
            }

            // Before the tag, so that an unreadable image or a taken version stops the release while nothing is published.
            if (ReleasesContainers)
            {
                images = options.Containers!.Check(Config.Containers, assets ?? throw new ReleaseException("containers needs assets, which provide the image files."), version, PublishesImages, options.Progress);
            }
        });

        Step(ReleaseStep.Tag, () =>
        {
            if (guard.ReleaseCommit is null)
            {
                // The tag keeps generated notes, so publication and reruns reuse them without generating them again.
                git.Tag(tag, generated is null ? $"Release {version}.\n" : $"Release {version}.\n\n{generated}\n");
            }

            if (PushesBranch)
            {
                git.Bundle(Path.Combine(artifacts, ReleaseAssets.Bundle), guard.Branch, tag);
            }
            else
            {
                git.Bundle(Path.Combine(artifacts, ReleaseAssets.Bundle), tag);
            }

            // The manifest lets the publish phase check that it publishes exactly these files.
            PreparedRelease.Write(artifacts, version, tag, commit!, guard.Branch, channel, packages!, assets, images);
        });

        if (mode != ReleaseMode.Release)
        {
            return Result(tag, commit!, packages!.All.ToDictionary(package => package.Path, package => "pending"), null, VerificationStatus.Pending, 0);
        }

        return Complete(root, artifacts, versionFile.RelativePath, guard.Branch, guard.Latest, tag, commit!, notes);
    }

    // The publish phase runs in the checkout of the prepare phase, where the release commit and the tag are local.
    private ReleaseResult PublishPrepared(string root, string artifacts)
    {
        if (options.RequirePreservedArtifact && options.PreservedArtifact is null)
        {
            throw new ReleaseException("The publish phase in GitHub Actions needs the --artifact-id of the uploaded release artifact, so nothing is published. Check that the upload step succeeded.");
        }

        var channel = CheckChannel();
        var versionFile = VersionFile.Find(root, Config.VersionFile);

        // The files do not say which version a release that pushes only its tag has, but the prepared release does.
        var guard = Capture(root, versionFile, channel, LeavesBranch || Config.TagUpdates == TagUpdates.None ? PreparedRelease.Read(artifacts).Version : null);
        version = guard.Version;
        Remember(guard);
        CaptureTime(guard, channel);
        next = channel is null ? Config.NextVersion.After(version) : null;
        var tag = $"v{version}";
        if (guard.ReleaseCommit is not { } commit || commit != git.Commit("HEAD"))
        {
            throw new ReleaseException($"The tag {tag} is not at HEAD. Run npr release --phase prepare in this checkout first.");
        }

        var prepared = PreparedRelease.Read(artifacts);
        if (prepared.Channel != channel)
        {
            throw new ReleaseException($"The artifact directory {artifacts} was prepared {(prepared.Channel is null ? "without a channel" : $"for the channel {prepared.Channel}")}, so publish it {(prepared.Channel is null ? "without the channel" : $"with --release-version {prepared.Channel}")}.");
        }

        if (prepared.Version != version || prepared.Tag != tag || prepared.Commit != commit || prepared.Branch != guard.Branch)
        {
            throw new ReleaseException($"The artifact directory {artifacts} has {prepared.Tag} at {prepared.Commit} on {prepared.Branch}, not {tag} at {commit} on {guard.Branch}.");
        }

        prepared.Verify(artifacts);
        packages = Packer.Read(Path.Combine(artifacts, PreparedRelease.PackagesDirectory), version);
        assets = prepared.Assets(artifacts);
        completed.AddRange([ReleaseStep.Capture, ReleaseStep.Prepare, ReleaseStep.Validate, ReleaseStep.Commit, ReleaseStep.Build, ReleaseStep.Tag]);
        if (options.PreservedArtifact is { } preserved)
        {
            preserved.Verify(artifacts, prepared.Paths, Path.Combine(artifacts, "preserved.zip"), options.Sleep);
            options.Progress($"Verified the artifact {PreservedArtifact.Name(preserved.Run, preserved.Attempt)} against the prepared files.");
        }

        if (Config.Sbom is not null && assets?.Sbom is null)
        {
            throw new ReleaseException($"The prepared release has no SBOM, but {Configuration.FileName} sets \"sbom\", so nothing is published. Run npr release --phase prepare again.");
        }

        if (options.Attestations.Contains(AttestationKind.BuildProvenance) && options.Attestation is null)
        {
            throw new ReleaseException("The release asked for build provenance attestations, but the workflow created none, so nothing is published.");
        }

        if (options.Attestations.Contains(AttestationKind.Sbom) && options.SbomAttestation is null)
        {
            throw new ReleaseException("The release asked for SBOM attestations, but the workflow created none, so nothing is published.");
        }

        if (PublishesImages)
        {
            options.Containers!.CheckLogins(Config.Containers);
        }

        if (options.Attestation is not null || options.SbomAttestation is not null)
        {
            attested = [.. prepared.Files.Where(file => file.Path != ReleaseAssets.Bundle).Select(file => new ReleaseAsset(Path.GetFileName(file.Path), file.Size, file.Sha256))];
            images = PublishesImages ? CheckImages(prepared) : [];
            var names = string.Join(", ", attested.Select(file => file.Name).Concat(images.Select(image => image.Name)));
            if (options.Attestation is { } provenance)
            {
                options.Progress($"The attestation {provenance.Id} covers {names}.");
            }

            if (options.SbomAttestation is { } sbom)
            {
                options.Progress($"The SBOM attestation {sbom.Id} covers {names}.");
            }
        }

        options.Progress($"Publishing the prepared {tag} without packing again.");
        var notes = (channel is null ? Retained(tag) ?? Notes(root) : ChannelRetained(tag)) ?? $"Release {version}.";
        return Complete(root, artifacts, versionFile.RelativePath, guard.Branch, guard.Latest, tag, commit, notes);
    }

    private ReleaseResult Complete(string root, string artifacts, string versionPath, string branch, bool latest, string tag, string commit, string notes)
    {
        var remote = Config.Remote;
        var channel = options.PrereleaseChannel;

        // A channel prerelease goes only to the destinations of its channel.
        var destinations = channel is null ? Config.Destinations : Config.Channels[channel].Destinations;
        var publishes = destinations.Contains(Destination.NuGet);
        var outcomes = packages!.All.ToDictionary(package => package.Path, package => publishes ? "pending" : "skipped");

        // A channel pushes its tag first, because the tag reserves its number. A version that nuget.org has then always has its tag, so no later build takes the number again.
        if (channel is not null)
        {
            Step(ReleaseStep.Push, () => PushTag(remote, tag, commit));
        }

        if (publishes)
        {
            Step(ReleaseStep.Publish, () => Publish(Path.Combine(artifacts, "published"), outcomes));
        }

        if (channel is null)
        {
            Step(ReleaseStep.Push, () =>
            {
                if (LeavesBranch)
                {
                    PushTag(remote, tag, commit);
                }
                else
                {
                    Push(remote, branch, tag, commit);
                }
            });
        }

        if (options.Host is { } github && Config.ReleasesOnGitHub && destinations.Contains(Destination.GitHub))
        {
            Step(ReleaseStep.Host, () =>
            {
                // The retained assets must still be the files that the artifact check saw.
                assets?.Verify();
                // A prerelease is never the latest GitHub Release.
                IReadOnlyList<string> files = [.. packages.All.Select(package => package.Path)];
                if (channel is null && !Config.Destinations.Contains(Destination.NuGet))
                {
                    files = github.WithoutAttachedPackages(tag, files);
                }

                var result = github.Publish(options.Sleep, tag, tag, notes, files, latest && !version.IsPrerelease, assets is null ? null : [.. assets.Paths], version.IsPrerelease);
                options.Progress($"{(result.Created ? "Created" : "Reconciled")} the GitHub Release {tag}.");

                // The registries follow the GitHub Release, and a channel or a prerelease publishes no image.
                if (channel is null && ReleasesContainers)
                {
                    if (version.IsPrerelease)
                    {
                        options.Progress($"{version} is a prerelease, so no container image is published.");
                    }
                    else
                    {
                        options.Containers!.Publish(Config.Containers, assets!, version, options.Progress);
                    }
                }
            });
        }

        IReadOnlyList<string> floating = [];
        if (channel is null && Config.FloatingTags.Count > 0)
        {
            // The tags follow the publication and the GitHub Release, so users of vX never get an unfinished release.
            if (version.IsPrerelease)
            {
                options.Progress($"{version} is a prerelease, so no floating tag moves.");
            }
            else
            {
                Step(ReleaseStep.FloatingTags, () => floating = FloatingTags.Move(git, remote, version, commit, Config.FloatingTags, options.Progress));
            }
        }

        // The branch gets the release from one pull request, unless an earlier run opened it or the branch has the release commit already.
        var pulls = OpensPullRequest ? Pulls(remote, branch) : null;
        PullRequest? pull = null;
        var brought = false;
        if (pulls is not null)
        {
            pull = Opening(() => pulls.Of(version));
            brought = pull is not null || (git.SourceOf(commit) != commit && HasCommit(remote, branch, commit));
        }

        string? developmentCommit = null;
        string? proposed = null;
        if (brought)
        {
            options.Progress(pull is null ? $"{remote}/{branch} already has the release commit of {tag}, so no pull request is opened." : $"{tag} already has the pull request {pull.Url}, so no other one is opened.");
            completed.Add(ReleaseStep.Next);
        }
        else if (next is not null && LaterVersion(versionPath, remote, branch, commit) is { } later)
        {
            options.Progress($"{remote}/{branch} already has version {later.Version}, so no next development version is committed.");
            developmentCommit = later.DevelopmentCommit;
            completed.Add(ReleaseStep.Next);
        }
        else if (next is not null)
        {
            Step(ReleaseStep.Next, () => proposed = developmentCommit = Next(root, versionPath, remote, branch), editable: true);
        }

        var (status, attempts) = (VerificationStatus.Pending, 0);
        if (publishes)
        {
            Step(ReleaseStep.Verify, () => (status, attempts) = Verifier.Verify(packages.Packages, Config.VerificationAttempts, TimeSpan.FromSeconds(Config.VerificationDelaySeconds), Path.Combine(artifacts, "verified")));
        }

        if (pulls is not null && !brought && (proposed is not null || git.SourceOf(commit) != commit))
        {
            pull = Opening(() =>
            {
                developmentCommit = proposed is null ? developmentCommit : pulls.Reuse(version, proposed);
                return pulls.Open(version, proposed is null ? commit : developmentCommit!, Proposal(root, remote, branch, tag, commit, proposed is null ? null : developmentCommit));
            });
            options.Progress($"Opened the pull request {pull!.Url}. Merge it into {branch} before the next release.");
        }

        return Result(tag, commit, outcomes, developmentCommit, status, attempts) with { FloatingTags = floating, PullRequest = pull?.Url };
    }

    /// <summary>
    /// Runs <see cref="Preflight"/> as the first step of a release, so a problem that it finds runs the failure callbacks.
    /// </summary>
    /// <returns>What the preflight checked.</returns>
    public PreflightResult PreflightRelease()
    {
        try
        {
            return Preflight();
        }
        catch (Exception exception)
        {
            Failed(exception);
            throw;
        }
    }

    /// <summary>
    /// Checks what a release needs without changing the working tree, the branches, the tags, the remote, nuget.org, or GitHub, and without running hooks: the capture checks, the changelog, a dry run of the push, the nuget.org credentials, and the GitHub rulesets that would block the push.
    /// </summary>
    /// <returns>What each check found.</returns>
    /// <exception cref="ReleaseException">The capture checks failed, or a check found a problem. The message lists every problem.</exception>
    public PreflightResult Preflight()
    {
        ArgumentNullException.ThrowIfNull(options);
        CheckReleaseNotes();
        CheckContainers();
        CheckSbom();
        Config.CheckBranchUpdates("The configuration");
        git = Git.Open(options.Root, options.Runner, options.Identity);
        var root = git.Root;
        var remote = Config.Remote;
        var channel = CheckChannel();
        var versionFile = VersionFile.Find(root, Config.VersionFile);
        var guard = Capture(root, versionFile, channel);
        version = guard.Version;
        var tag = $"v{version}";
        // The release commit that an earlier run pushed, while the checkout is still at the commit it was made from.
        var rerun = channel is null && guard.ReleaseCommit is { } earlier && git.RemoteTag(remote, tag) == earlier && (earlier != git.Commit("HEAD") || git.RemoteBranch(remote, guard.Branch) != earlier);
        var checks = new List<string>();
        var failures = new List<string>();
        void Check(Func<string?> check)
        {
            try
            {
                if (check() is { } found)
                {
                    checks.Add(found);
                    options.Progress(found);
                }
            }
            catch (ReleaseException exception)
            {
                failures.Add(exception.Message);
                options.Progress(exception.Message);
            }
        }

        Check(() =>
        {
            // A preflight runs no hooks, so it checks the download directories and the references without the capture step.
            FileDownloader.CheckDirectories(root, Config.Download, options.Runner);
            CheckReferences(guard.ReleaseCommit is null, options.Progress);
            var state = LeavesBranch ? $"The checkout is clean and on {remote}/{guard.Branch}, and {(guard.ReleaseCommit is null ? $"{tag} is not taken" : $"{(git.RemoteTag(remote, tag) is null ? "this checkout" : remote)} has {tag} from an earlier run of this release")}."
                : rerun ? $"{guard.Branch} is clean, and {remote} has {tag} from an earlier run of this release."
                : channel is null ? $"{guard.Branch} is clean and at the tip of {remote}/{guard.Branch}, and {tag} is not taken."
                : guard.ReleaseCommit is null ? $"The checkout is clean and on {remote}/{guard.Branch}, and the next prerelease of the {channel} channel is {tag}."
                : $"The checkout is clean and on {remote}/{guard.Branch}.";
            return state + (Config.Download.Count > 0 ? " The download directories are ignored by Git and empty." : string.Empty);
        });
        Check(() => LeavesBranch && guard.ReleaseCommit is not null ? $"{tag} was already released from {guard.Source}, so a release reuses its commit {guard.ReleaseCommit}."
            : rerun && guard.ReleaseCommit != git.Commit("HEAD") ? $"{tag} was released from HEAD, so a release reuses its commit {guard.ReleaseCommit}."
            : guard.ReleaseCommit is not null ? $"{tag} {(channel is null ? "is already at HEAD" : "was already released from HEAD")}, so a release reuses its commit."
            : channel is not null ? "A channel prerelease leaves the changelog unchanged."
            : options.ReleaseNotes is not null ? "GitHub generates the release notes when the release runs."
            : Notes(root) is null ? "There is no changelog to release."
            : $"The changelog has notes for {version}.");
        Check(() =>
        {
            if (!PushesBranch && guard.ReleaseCommit is { } released && git.RemoteTag(remote, tag) == released)
            {
                return $"{remote} already has {tag}, so a release pushes nothing.";
            }

            if (!PushesBranch)
            {
                // The tag of an earlier run that did not push it is only in its own checkout.
                git.PushTagDryRun(remote, tag);
                return $"{remote} would accept pushing {tag}.";
            }

            // The remote has the tag of a release that is rerun, so only the branch is left to push.
            if (guard.ReleaseCommit is { } made && git.RemoteTag(remote, tag) == made)
            {
                var tip = git.RemoteBranch(remote, guard.Branch)!;
                var behind = git.IsAncestor(tip, made);
                git.PushDryRun(remote, guard.Branch, behind ? made : tip, null);
                var accepted = $"{remote} would accept pushing {guard.Branch}.";
                return !behind && Config.NextVersion.After(version) is not null && LaterVersion(versionFile.RelativePath, remote, guard.Branch, made) is null
                    ? $"{accepted} It has other commits since the release commit, so the release will stop at the next development version, which takes a commit by hand."
                    : accepted;
            }

            git.PushDryRun(remote, guard.Branch, tag);
            return $"{remote} would accept pushing {guard.Branch} and {tag}.";
        });
        if (OpensPullRequest)
        {
            var pulls = Pulls(remote, guard.Branch);
            PullRequest? existing = null;
            if (guard.ReleaseCommit is null)
            {
                Check(() => "No pull request of an earlier release waits for its merge.");
            }
            else
            {
                Check(() => (existing = pulls.Of(version)) is null ? null : $"The release already has the pull request {existing.Url}.");
            }

            if (existing is null)
            {
                foreach (var check in pulls.Preflight(version, guard.ReleaseCommit is not null))
                {
                    Check(check);
                }
            }
        }

        Check(() => channel is not null && !Config.Channels[channel].Destinations.Contains(Destination.NuGet) ? $"The {channel} channel publishes nothing to nuget.org, so it needs no nuget.org credentials."
            : channel is null && !Config.Destinations.Contains(Destination.NuGet)
                ? options.Host is null ? throw new ReleaseException(GitHubOnlyNeedsGitHub) : "The release publishes nothing to nuget.org, so it needs no nuget.org credentials."
            : options.CredentialsCheck is { } credentials ? credentials() : "Skipped the nuget.org credentials, because no check is configured.");
        if (ReleasesContainers)
        {
            Check(() => channel is not null || version.IsPrerelease ? $"{version} publishes no container image, so the registries were not read."
                : options.Host is null ? throw new ReleaseException(ContainersNeedGitHub)
                : options.Containers!.Preflight(Config.Containers, version));
        }

        Check(() =>
        {
            if (options.Rulesets is not { } github)
            {
                return $"Skipped the GitHub rulesets, because {remote} is not on GitHub.";
            }

            if (channel is not null && guard.ReleaseCommit is not null)
            {
                return $"Skipped the GitHub rulesets, because {tag} already exists.";
            }

            var (blockers, warnings) = GitHubRules.Check(github, PushesBranch ? guard.Branch : null, tag, deletesTags: channel is not null && Config.Channels[channel] is { Keep: not null } settings && !settings.Destinations.Contains(Destination.NuGet), floatingTags: channel is null && !version.IsPrerelease ? FloatingTags.Names(version, Config.FloatingTags) : []);
            failures.AddRange(blockers);
            foreach (var problem in blockers)
            {
                options.Progress(problem);
            }

            checks.AddRange(warnings);
            foreach (var warning in warnings)
            {
                options.Progress(warning);
            }

            return blockers.Count == 0 ? $"No ruleset of {github.Repository} blocks {(PushesBranch ? $"pushing {guard.Branch} or " : string.Empty)}creating {tag}{(channel is null && !version.IsPrerelease && Config.FloatingTags.Count > 0 ? $" or moving {string.Join(" and ", FloatingTags.Names(version, Config.FloatingTags))}" : string.Empty)}." : null;
        });

        if (failures.Count > 0)
        {
            throw new ReleaseException($"The preflight found {(failures.Count == 1 ? "a problem" : $"{failures.Count} problems")}:\n{string.Join("\n", failures)}");
        }

        return new PreflightResult(version, tag, guard.Branch, checks);
    }

    private const string ContainersNeedGitHub = "Container publication follows the GitHub Release, and this release has none, because the repository is not on GitHub.";

    private const string GitHubOnlyNeedsGitHub = "\"destinations\" has no \"nuget\", so the release needs a GitHub Release, and it has none, because the repository is not on GitHub.";

    // A stable or manual release that pushes only its tag. A channel prerelease always does, with its own rules.
    private bool TagOnly => options.PrereleaseChannel is null && Config.BranchUpdates == BranchUpdates.None;

    private bool OpensPullRequest => options.PrereleaseChannel is null && Config.BranchUpdates == BranchUpdates.PullRequest;

    private bool PushesBranch => options.PrereleaseChannel is null && Config.BranchUpdates == BranchUpdates.Push;

    // The release pushes its tag, and not its branch.
    private bool LeavesBranch => TagOnly || OpensPullRequest;

    private ReleasePullRequests Pulls(string remote, string branch) => new(
        options.PullRequests ?? throw new ReleaseException($"\"branch-updates\" is \"pull-request\", which needs a repository on GitHub, and {remote} is not. Set \"github-repository\" in {Configuration.FileName}."),
        git,
        remote,
        branch,
        IsBuild);

    // Everything is published when the pull request is opened, so an error says how to finish.
    private T Opening<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (ReleaseException exception)
        {
            throw new ReleaseException($"{version} is released, but its pull request could not be opened. Release again with the version {version} to open it.\n{exception.Message}", exception);
        }
    }

    private string Proposal(string root, string remote, string branch, string tag, string commit, string? development)
    {
        var source = git.SourceOf(commit);
        var body = new System.Text.StringBuilder($"This pull request brings release {version} to `{branch}`. The release is already published.\n\n");
        if (commit != source)
        {
            body.Append(System.Globalization.CultureInfo.InvariantCulture, $"- {commit} is the release commit, tagged `{tag}`.\n");
        }

        if (development is not null)
        {
            body.Append(System.Globalization.CultureInfo.InvariantCulture, $"- {development} prepares for {next} development.\n");
        }

        body.Append("\nMerge it before the next release. Any merge method works.\n");
        if (ChangelogFile(root) is { } changelog && git.RemoteBranch(remote, branch) is { } tip)
        {
            git.Fetch(remote, branch);
            var path = Path.GetRelativePath(root, changelog.Path).Replace('\\', '/');
            if (git.Differs(source, tip, path))
            {
                options.Progress($"{path} changed on {branch} after the source commit of the release. Move any entry that merges into the {version} section before you merge the pull request.");
                body.Append(System.Globalization.CultureInfo.InvariantCulture, $"\n> [!WARNING]\n> `{path}` changed on `{branch}` after the source commit of this release. An entry that was added since then can merge into the {version} section without a conflict. Move such an entry to the unreleased section before merging.\n");
            }
        }

        return body.ToString();
    }

    private void Remember(GuardResult guard)
    {
        if (OpensPullRequest)
        {
            var head = git.Commit("HEAD")!;
            var ahead = head == guard.ReleaseCommit && !(git.RemoteBranch(Config.Remote, guard.Branch) is { } tip && git.IsAncestor(head, tip));
            checkout = (head, ahead ? guard.Source : head);
        }
    }

    // A release without a next version changes a workflow file only when the file does not have the version yet.
    private WorkflowFiles Workflows => TagOnly ? WorkflowFiles.RefuseChanges : WorkflowFiles.Refuse;

    private bool ReleasesContainers => Config.Destinations.Contains(Destination.Container);

    // Prereleases and channels publish no image.
    private bool PublishesImages => ReleasesContainers && options.PrereleaseChannel is null && !version.IsPrerelease;

    // The workflow attested the digests in the manifest, so they must be the digests that this phase pushes.
    private List<ReleaseImage> CheckImages(PreparedRelease prepared)
    {
        List<ReleaseImage> built = [.. ContainerPublisher.Indexes(Config.Containers, assets ?? throw new ReleaseException("The prepared release has no release assets, which provide the image files.")).Select(entry => new ReleaseImage(entry.Name, entry.Index.Digest))];
        if (!built.SequenceEqual(prepared.Images))
        {
            string Names(IReadOnlyList<ReleaseImage> list) => list.Count == 0 ? "no images" : string.Join(", ", list.Select(image => $"{image.Name} as {image.Digest}"));
            throw new ReleaseException($"The attestation covers {Names(prepared.Images)}, but the release would push {Names(built)}, so nothing is published. Prepare and publish with the same version of npr.");
        }

        return built;
    }

    private void CheckContainers()
    {
        if (ReleasesContainers && options.Containers is null)
        {
            throw new ReleaseException("containers needs a container publisher in the release options.");
        }

        // A configuration that code builds is refused here too, before anything runs.
        foreach (var entry in Config.Containers)
        {
            entry.CheckLogin($"The container entry {entry.Name}");
        }
    }

    private void CheckSbom()
    {
        if (options.Attestations.Contains(AttestationKind.Sbom) && Config.Sbom is null)
        {
            throw new ReleaseException($"SBOM attestations need \"sbom\" in {Configuration.FileName}, which names the SBOM of the release or asks npr to generate one.");
        }
    }

    private void CheckReleaseNotes()
    {
        if (Config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes && (options.ReleaseNotes is null || !Config.ReleasesOnGitHub))
        {
            throw new ReleaseException("changelog-format \"github-release-notes\" needs a release notes provider and a GitHub Release.");
        }
    }

    // A misconfigured download directory fails before validation. The build step checks again before it downloads.
    private void GuardStep(string root, bool prepares) => Step(ReleaseStep.Capture, () =>
    {
        FileDownloader.CheckDirectories(root, Config.Download, options.Runner);
        CheckReferences(prepares);
    });

    // A renamed file or a reworded line stops the release before any change. Only a preflight reports the files of globs here, because a release does so when it sets them.
    private void CheckReferences(bool prepares, Action<string>? progress = null)
    {
        var changes = new List<string>();
        foreach (var reference in Config.VersionReferences)
        {
            changes.AddRange(reference.Check(git, version, "version-references", progress, Workflows));
        }

        // A channel leaves the release references alone, so it may have one in a workflow.
        var applied = options.PrereleaseChannel is null;
        foreach (var reference in Config.ReleaseReferences)
        {
            var changed = reference.Check(git, version, "release-references", applied ? progress : null, applied ? Workflows : WorkflowFiles.Allow);
            changes.AddRange(applied ? changed : []);
        }

        if (prepares)
        {
            RequireUnchanged(changes);
        }
    }

    // A tag on the source commit has none of the changes that a release would commit.
    private void RequireUnchanged(IEnumerable<string> changes)
    {
        var files = changes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (Config.TagUpdates == TagUpdates.None && files.Count > 0)
        {
            throw new ReleaseException($"\"tag-updates\" set to \"none\" releases the source commit as it is, but preparing the release changes {string.Join(", ", files)}.");
        }
    }

    private ReleaseAssets BuildAssets(string root, string artifacts, string commit)
    {
        var variables = new Dictionary<string, string?>(Variables())
        {
            ["NPR_RELEASE_COMMIT"] = commit,
        };
        var directory = Path.Combine(artifacts, "assets");
        var status = git.Status();

        // Before the package command, which can restore again for another platform.
        var documents = Config.Sbom?.Format is null ? null : DescribePackages(root, artifacts, status);
        if (Config.PackageCommand is { } command)
        {
            RunCommand("package-command", command, root, variables, status, commit, directory: null);
        }

        var retained = documents is not null ? GenerateSbom(root, documents, Retain) : Retain(Config.Sbom?.Path is { } path ? Sbom.Find(root, path) : null);
        variables["NPR_ASSET_DIRECTORY"] = directory;
        variables.Remove("SOURCE_DATE_EPOCH");
        if (Config.ArtifactCheckCommand is { } check)
        {
            RunCommand("artifact-check-command", check, root, variables, status, commit, directory);
        }

        retained.Verify();
        if (documents is null || Config.Assets.Count > 0)
        {
            options.Progress($"Built and checked the release assets {string.Join(", ", retained.Files.Select(file => file.Name))}.");
        }

        return retained;

        // The inventory is named after the first package, since a release has one version but may have many packages.
        ReleaseAssets Retain(string? sbom) => ReleaseAssets.Retain(root, Config.Assets, sbom, directory, packages!.Packages[0].Id, version, commit, packages.All.Select(package => package.FileName));
    }

    private IReadOnlyList<CycloneDxDocument> DescribePackages(string root, string artifacts, IReadOnlyList<string> status)
    {
        var published = Config.Destinations.Contains(Destination.NuGet) || Config.Channels.Values.Any(channel => channel.Destinations.Contains(Destination.NuGet));
        var documents = new SbomGenerator(Builder()).Describe(root, packages!.Packages, artifacts, published);
        var after = git.Status();
        if (!after.SequenceEqual(status))
        {
            throw new ReleaseException($"Generating the SBOM changed files in the repository, so nothing is published:\n{string.Join("\n", after)}");
        }

        return documents;
    }

    // Adds the images among the assets and the files that the project includes to the packages. npr does not know what other assets contain.
    private ReleaseAssets GenerateSbom(string root, IReadOnlyList<CycloneDxDocument> documents, Func<string, ReleaseAssets> retain)
    {
        var assets = ReleaseAssets.Select(root, Config.Assets);
        if (assets.FirstOrDefault(asset => string.Equals(Path.GetFileName(asset), Config.Sbom!.FileName, StringComparison.OrdinalIgnoreCase)) is { } taken)
        {
            throw new ReleaseException($"The release asset {ReleaseAssets.Relative(root, taken)} has the name of the generated SBOM. Rename it, or set \"sbom\" to its path to publish it instead.");
        }

        var time = DateTimeOffset.FromUnixTimeSeconds(long.Parse(sourceDateEpoch!, System.Globalization.CultureInfo.InvariantCulture));
        var included = IncludedComponents.Of(root, Config.Sbom!.Include);
        var bytes = CycloneDxDocument.Merge(documents, ImageComponents.Of(ReleasesContainers ? Config.Containers : [], assets, version), [.. included.Select(file => file.Contents)], time);
        if (bytes.Length > Sbom.MaximumSize)
        {
            throw new ReleaseException("The generated SBOM is larger than 16 MiB, the most that GitHub attests, so nothing is published.");
        }

        var temporary = Directory.CreateTempSubdirectory("npr-sbom-").FullName;
        try
        {
            var file = Path.Combine(temporary, Config.Sbom!.FileName);
            File.WriteAllBytes(file, bytes);
            var retained = retain(file);
            options.Progress($"Generated the SBOM {Config.Sbom.FileName} of {string.Join(", ", packages!.Packages.Select(package => package.Id))} with {SbomGenerator.Tool} {SbomGenerator.ToolVersion}{(included.Count > 0 ? $", with the contents of {string.Join(", ", included.Select(file => file.File))}" : string.Empty)}.");
            return retained;
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    // Commands get the release identity in placeholders and variables, and must not change the repository.
    private void RunCommand(string setting, IReadOnlyList<string> command, string root, Dictionary<string, string?> variables, IReadOnlyList<string> status, string commit, string? directory)
    {
        IReadOnlyList<string> expanded = [command[0], .. command.Skip(1).Select(argument =>
        {
            argument = argument.Replace("{release-version}", version.ToString(), StringComparison.Ordinal).Replace("{release-commit}", commit, StringComparison.Ordinal);
            return directory is null ? argument : argument.Replace("{artifact-directory}", directory, StringComparison.Ordinal);
        })];
        options.Progress($"Running {ProcessRunner.Display(expanded)}.");
        options.Runner.Check(expanded, root, variables);
        var after = git.Status();
        if (!after.SequenceEqual(status))
        {
            throw new ReleaseException($"The {setting} changed files in the repository. Write its output to a directory that Git ignores:\n{string.Join("\n", after)}");
        }
    }

    // Without a change, the tag of a release that pushes only its tag points to the source commit.
    private string CommitRelease() =>
        Config.TagUpdates == TagUpdates.None ? git.Commit("HEAD")!
        : !LeavesBranch ? git.CommitAll($"Release {version}.")
        : git.ChangedPaths().Count == 0 ? git.Commit("HEAD")!
        : git.CommitAll($"Release {version}.\n\n{Git.BranchUpdatesTrailer}: {(TagOnly ? "none" : "pull-request")}");

    private GuardResult Capture(string root, VersionFile versionFile, string? channel, ReleaseVersion? prepared = null, bool checkout = false) =>
        channel is not null ? ChannelGuard(Config.Remote, versionFile, channel, prepared, checkout)
        : LeavesBranch ? TagGuard(root, Config.Remote, versionFile, prepared)
        : Guard(Config.Remote, versionFile);

    private (string Branch, string Default) ReleaseBranch(string remote)
    {
        var defaultBranch = options.DefaultBranch ?? Config.DefaultBranch ?? git.RemoteDefaultBranch(remote)
            ?? throw new ReleaseException($"Could not find the default branch of {remote}. Set \"default-branch\" in {Configuration.FileName}.");
        var branch = git.CurrentBranch() ?? options.DetachedBranch;
        if (Config.Branches is { } branches)
        {
            // The names are exact, and the list replaces the default branch.
            if (branch is null || !branches.Contains(branch, StringComparer.Ordinal))
            {
                throw new ReleaseException($"Releases run on the branches {string.Join(", ", branches)}, not on {branch ?? "a detached HEAD"}.");
            }
        }
        else if (branch != defaultBranch)
        {
            throw new ReleaseException($"Releases run on the default branch {defaultBranch}, not on {branch ?? "a detached HEAD"}.");
        }

        return (branch, defaultBranch);
    }

    private GuardResult Guard(string remote, VersionFile versionFile)
    {
        var (branch, defaultBranch) = ReleaseBranch(remote);
        git.RequireClean();
        var head = git.Commit("HEAD")!;
        var remoteTip = git.RemoteBranch(remote, branch) ?? throw new ReleaseException($"{remote} has no branch {branch}.");
        git.Fetch(remote, branch);
        var released = Config.Workflow == ReleaseWorkflow.Semantic ? Semantic(versionFile, head) : options.Version ?? versionFile.Version;
        var tag = $"v{released}";
        var localTag = git.LocalTag(tag);
        var remoteTag = git.RemoteTag(remote, tag);

        // A release from another branch patches an older line, so it must not replace the latest GitHub Release.
        var latest = branch == defaultBranch;

        // A rerun of a workflow checks out the commit the release started from, or the release commit, while the branch may be at or past the release commit.
        if (remoteTag is not null && (localTag is null || localTag == remoteTag) && (remoteTag != head || remoteTip != head) && IsReleaseOf(remoteTag, head, remoteTip, released))
        {
            // A later release on the branch makes this run stale.
            if (remoteTag != remoteTip)
            {
                RequireNewer(remote, branch, released, remoteTip);
            }

            return new(branch, latest, released, head, remoteTag, null);
        }

        if (localTag is not null && localTag != head)
        {
            throw new ReleaseException($"The tag {tag} already points to {localTag}, not to HEAD {head}.");
        }

        if (remoteTag is not null && remoteTag != localTag)
        {
            throw new ReleaseException($"The tag {tag} already exists on {remote}.");
        }

        if (localTag is not null && released != versionFile.Version)
        {
            throw new ReleaseException($"The tag {tag} is at HEAD, but {versionFile.RelativePath} has version {versionFile.Version}.");
        }

        if (head != remoteTip && (localTag is null || !git.IsAncestor(remoteTip, head)))
        {
            throw new ReleaseException($"{branch} is at {head}, not at the tip of {remote}/{branch}, {remoteTip}. Pull or reset to {remote}/{branch} first.");
        }

        // A tag at HEAD makes this a rerun of that release. Any other version is new.
        if (localTag is null)
        {
            RequireNewer(remote, branch, released, head);
        }

        return new(branch, latest, released, head, localTag, null);
    }

    // A release that leaves its branch alone, which may move on meanwhile. Without a pull request, it starts from any commit of the branch.
    private GuardResult TagGuard(string root, string remote, VersionFile versionFile, ReleaseVersion? prepared)
    {
        var (branch, defaultBranch) = ReleaseBranch(remote);
        if (TagOnly && options.Version is null && prepared is null && Config.Workflow != ReleaseWorkflow.Semantic)
        {
            throw new ReleaseException("A release with \"branch-updates\" set to \"none\" needs an exact version, because the branch does not keep the released version. Pass it with --release-version, such as --release-version 1.2.0.");
        }

        git.RequireClean();
        git.RequireFullHistory();
        var head = git.Commit("HEAD")!;
        var remoteTip = git.RemoteBranch(remote, branch) ?? throw new ReleaseException($"{remote} has no branch {branch}.");
        git.Fetch(remote, branch);

        // The release commit of an earlier run in this checkout is on top of its source commit. A rebased one is a commit of the branch.
        var source = git.IsAncestor(head, remoteTip) ? head : git.SourceOf(head);
        if (!git.IsAncestor(source, remoteTip))
        {
            throw new ReleaseException($"The source commit {source} is not on {remote}/{branch}. A release that pushes only its tag starts from a commit that {branch} already has, so push it first.");
        }

        // The branch has the old version and changelog until the last pull request is merged.
        var pulls = OpensPullRequest ? Pulls(remote, branch) : null;
        var released = options.Version ?? prepared ?? (Config.Workflow == ReleaseWorkflow.Semantic ? TagVersion(source, remoteTip) : versionFile.Version);
        if (released is null)
        {
            pulls?.RequireMerged(remoteTip);
            released = FromCommits(source);
        }

        if (Config.Workflow == ReleaseWorkflow.Semantic && released.IsPrerelease)
        {
            throw new ReleaseException($"The semantic workflow releases only stable versions, not {released}. Pass a stable version, or release prereleases with the numeric workflow.");
        }

        var tag = $"v{released}";
        var localTag = git.LocalTag(tag);
        var remoteTag = git.RemoteTag(remote, tag);
        if (localTag is not null && remoteTag is not null && localTag != remoteTag)
        {
            throw new ReleaseException($"The local tag {tag} points to {localTag}, but {remote} has it at {remoteTag}. Delete it with git tag -d {tag}.");
        }

        if (remoteTag is not null && localTag is null)
        {
            git.FetchTagCommits(remote, [tag]);
        }

        if ((remoteTag ?? localTag) is { } commit)
        {
            var made = IsReleaseFrom(commit, source, remoteTip, released);
            // A named commit is never replaced with another one.
            if (!made && options.DetachedBranch is null && remoteTag is not null && options.Version is not null && head == source && git.SourceOf(commit, released) is var earlier && git.IsAncestor(earlier, remoteTip) && IsReleaseFrom(commit, earlier, remoteTip, released))
            {
                // The branch moved on since the release that this version names.
                options.Progress($"{tag} was already released from {earlier}, so this run finishes it.");
                (made, source, head) = (true, earlier, earlier);
            }

            if (!made)
            {
                pulls?.RequireMerged(remoteTip);
                throw new ReleaseException(remoteTag is null
                    ? $"The local tag {tag} points to {commit}, which is not a release of {source}, and {remote} does not have it. Delete it with git tag -d {tag}."
                    : $"{tag} is already released from another commit, {git.SourceOf(commit, released)}, not from {source}. Release a higher version.");
            }

            if (head != source && head != commit)
            {
                throw new ReleaseException($"HEAD {head} is not the release commit {commit} of {tag}. {ResetAdvice(source)}");
            }

            // npr tags the source commit only when a release changes nothing in it, which a tag made by hand does not promise. With "tag-updates" set to "none", the version file never has the version.
            if (commit == source)
            {
                if (Config.TagUpdates == TagUpdates.Commit && git.FileAt(commit, versionFile.RelativePath) is { } contents && VersionFile.VersionIn(contents) is var found && found != released)
                {
                    throw new ReleaseException($"The tag {tag} is at {source}, but {versionFile.RelativePath} has version {found} there.");
                }

                if (TagOnly)
                {
                    RequireDatedNotes(root, released, commit);
                }

                // The branch has the release commit after its pull request is merged.
                source = git.SourceOf(commit, released);
            }

            // An older release that is finished late must not replace the latest GitHub Release.
            var superseded = git.ReleaseTags(remote, version => !version.IsPrerelease && version > released).Any(later => git.Belongs(later, remoteTip));
            return new(branch, branch == defaultBranch && !superseded, released, source, commit, null);
        }

        if (head != source)
        {
            throw new ReleaseException($"HEAD {head} is the commit of an earlier release from {source}, without the tag {tag}. {ResetAdvice(source)}");
        }

        if (pulls is not null)
        {
            pulls.RequireMerged(remoteTip);

            // Only a later attempt of a workflow run releases a commit that the branch has moved on from.
            if (head != remoteTip && options.RunAttempt <= 1)
            {
                throw new ReleaseException($"{branch} is at {head}, not at the tip of {remote}/{branch}, {remoteTip}. Pull or reset to {remote}/{branch} first.");
            }

            // The release would date the changelog entries of a release that was made meanwhile a second time.
            if (head != remoteTip && git.ReleaseTags(remote, _ => true).FirstOrDefault(release => !IsBuild(release) && git.IsAncestor(head, release.Commit) && git.Belongs(release, remoteTip)) is { } later)
            {
                throw new ReleaseException($"{later.Name} was already released from {head} or a later commit of {branch}, so its changes would be released again. Start a new release from the tip of {branch}.");
            }

            pulls.RequireBranchFree(released);
        }

        // The branch may have released a higher version from a later commit already.
        RequireNewer(remote, branch, released, remoteTip);
        if (TagOnly)
        {
            RequireDatedNotes(root, released, source);
        }

        return new(branch, branch == defaultBranch, released, source, null, null);
    }

    // A channel build without a release commit has its tag on a commit of the branch, but it is no release of the branch.
    // A manual prerelease that changed nothing has such a tag too, but its version file has its version.
    private bool IsBuild(ReleaseTag tag) =>
        Config.Channels.Keys.Any(channel => PrereleaseChannel.Parse(tag.Name, channel) is not null)
        && git.Subject(tag.Commit) != $"Release {tag.Version}."
        && (git.FileAt(tag.Commit, VersionFile.Find(git.Root, Config.VersionFile).RelativePath) is not { } contents || VersionFile.VersionIn(contents) != tag.Version);

    private static string ResetAdvice(string source) => $"Run git reset --keep {source} first.";

    // The version of a release that an earlier run made from the same commit, which the semantic workflow finishes.
    private ReleaseVersion? TagVersion(string source, string remoteTip)
    {
        foreach (var batch in git.ReleaseTags(Config.Remote, version => !version.IsPrerelease).Chunk(50))
        {
            var parents = git.Parents(batch.Select(tag => tag.Commit));
            if (batch.FirstOrDefault(tag => (tag.Commit == source || parents.GetValueOrDefault(tag.Commit) == source) && IsReleaseFrom(tag.Commit, source, remoteTip, tag.Version)) is { } made)
            {
                options.Progress($"{made.Name} was already released from {source}, so this run finishes it.");
                return made.Version;
            }
        }

        return null;
    }

    // Whether a tagged commit is a release of a source commit: the commit itself, or the release commit on top of it.
    private bool IsReleaseFrom(string commit, string source, string remoteTip, ReleaseVersion released) =>
        commit == source
        || (git.Subject(commit) == $"Release {released}." && git.SourceOf(commit) == source)
        // The branch has the release commit when the setting changed after the release.
        || IsReleaseOf(commit, source, remoteTip, released);

    // The branch never gets the date that a release adds, so a pull request adds it before the release.
    private void RequireDatedNotes(string root, ReleaseVersion released, string commit)
    {
        if (ChangelogFile(root) is not { } changelog)
        {
            return;
        }

        var path = Path.GetRelativePath(root, changelog.Path).Replace('\\', '/');
        var advice = $"{path} has no dated section for {released}, and a release with \"branch-updates\" set to \"none\" does not date it on the branch. Date the section in a pull request first.";
        var contents = git.FileAt(commit, path) ?? throw new ReleaseException(advice);
        string dated;
        try
        {
            dated = changelog.Editor.Release(contents, released, Config.ReleaseDate(options.Clock.GetUtcNow())).Source;
        }
        catch (ReleaseException exception)
        {
            throw new ReleaseException($"{advice}\n{exception.Message}", exception);
        }

        if (dated != contents)
        {
            throw new ReleaseException(advice);
        }
    }

    // Whether a commit on the branch is the release commit of a version, made from HEAD or checked out as HEAD.
    private bool IsReleaseOf(string commit, string head, string remoteTip, ReleaseVersion released) =>
        git.IsAncestor(commit, remoteTip)
        && (commit == head || git.Commit($"{commit}^") == head)
        && git.Commit($"{commit}^2") is null
        && git.Subject(commit) == $"Release {released}.";

    // A new version is higher than every release tagged in the history of the branch, so an older line still releases from its own branch.
    // A channel prerelease, which names its version file, is compared with stable releases only, so a manual prerelease does not block it.
    private void RequireNewer(string remote, string branch, ReleaseVersion released, string head, string? channelVersionFile = null)
    {
        // A shallow clone hides releases.
        git.RequireFullHistory();

        var tagged = git.ReleaseTags(remote, version => version > released && (channelVersionFile is null || !version.IsPrerelease)).FirstOrDefault(tag => !IsBuild(tag) && git.Belongs(tag, head));
        if (tagged is not null)
        {
            throw new ReleaseException($"The version {released} must be higher than {tagged.Version}, which {tagged.Name} released in the history of {branch}. {Advice(tagged.Name, channelVersionFile)}");
        }
    }

    private string Advice(string tag, string? channelVersionFile) => channelVersionFile is null
        ? "Release a higher version, or release an older line from a maintenance branch."
        : Config.Workflow == ReleaseWorkflow.Semantic
            ? $"Build a commit that contains {tag}."
            : $"Build a newer commit, or set {channelVersionFile} to a higher version.";

    private bool HasCommit(string remote, string branch, string commit)
    {
        if (git.RemoteBranch(remote, branch) is not { } tip)
        {
            return false;
        }

        git.Fetch(remote, branch);
        return git.IsAncestor(commit, tip);
    }

    // A channel release needs the configured channel, and an exact version must be a build of it.
    private string? CheckChannel()
    {
        if (options.PrereleaseChannel is not { } channel)
        {
            return null;
        }

        if (!Config.Channels.ContainsKey(channel))
        {
            throw new ReleaseException(Config.Channels.Count == 0
                ? $"{Configuration.FileName} declares no channels, so npr releases no {channel} prereleases. Add \"channels\": {{\"{channel}\": {{}}}} to opt in."
                : $"{Configuration.FileName} declares no channel {channel}. The declared channels are {string.Join(", ", Config.Channels.Keys.Order(StringComparer.Ordinal))}.");
        }

        return options.Version is not { } given || PrereleaseChannel.Parse($"v{given}", channel) is not null
            ? channel
            : throw new ReleaseException($"The version {given} is not a build of the {channel} channel, such as {given.Major}.{given.Minor}.{given.Patch}-{channel}.1. Give only the name of the channel.");
    }

    // An exact version never replaces the version that the channel chooses. It only checks it.
    private void RequireRequested(string channel, ReleaseVersion build)
    {
        if (options.Version is { } given && given != build)
        {
            throw new ReleaseException($"The version {given} is not the build of the {channel} channel to release, which is {build}. Release {build}, or give only the name of the channel.");
        }
    }

    // A channel prerelease builds a commit of the release branch, and never pushes to a branch.
    private GuardResult ChannelGuard(string remote, VersionFile versionFile, string channel, ReleaseVersion? preparedBuild, bool checkout)
    {
        var defaultBranch = options.DefaultBranch ?? Config.DefaultBranch ?? git.RemoteDefaultBranch(remote)
            ?? throw new ReleaseException($"Could not find the default branch of {remote}. Set \"default-branch\" in {Configuration.FileName}.");

        // The default branch releases, or the listed branches, which replace it. A workflow checks out the commit that CI tested, with a detached HEAD.
        IReadOnlyList<string> branches = Config.Branches is { } listed
            ? [.. listed.OrderByDescending(name => name == defaultBranch)]
            : [defaultBranch];
        var described = Config.Branches is { } names ? $"the branches {string.Join(", ", names)}" : $"the default branch {defaultBranch}";
        var current = git.CurrentBranch() ?? options.DetachedBranch;
        if (current is not null && !branches.Contains(current, StringComparer.Ordinal))
        {
            throw new ReleaseException($"Channel prereleases run on {described}, not on {current}.");
        }

        git.RequireClean();
        var head = git.Commit("HEAD")!;

        // The release commit of a prepare phase in this checkout is HEAD, with its tag, and the commit it was built from is its parent.
        // Without a release commit, HEAD is the commit it was built from, and a local tag there can be left from an earlier run. Only the publish phase knows which one it prepared.
        var commits = Config.TagUpdates == TagUpdates.Commit;
        var subject = git.Subject(head);
        var prepared = git.TagsAt(head, "v*")
            .Select(tag => (Tag: tag, Build: PrereleaseChannel.Parse(tag, channel)))
            .Where(tag => tag.Build is not null && (commits ? subject == $"Release {tag.Tag[1..]}." : tag.Tag == $"v{preparedBuild}"))
            .OrderByDescending(tag => tag.Build!.Value.Stable).ThenByDescending(tag => tag.Build!.Value.Number)
            .Select(tag => tag.Tag)
            .FirstOrDefault();
        var source = prepared is null || !commits ? head : git.Commit($"{head}^") ?? head;

        // A detached HEAD builds the branch that CI ran on when it is a release branch, and the first release branch otherwise, which is the default branch unless "branches" leaves it out.
        // A prepared release has passed this check already, and its publish phase may not know which branch that was.
        var branch = current
            ?? (options.SourceBranch is { } started && branches.Contains(started, StringComparer.Ordinal) ? started
                : prepared is null ? branches[0]
                : branches.FirstOrDefault(name => HasCommit(remote, name, source)) ?? branches[0]);
        if (git.RemoteBranch(remote, branch) is not { } remoteTip)
        {
            throw new ReleaseException($"{remote} has no branch {branch}.");
        }

        git.Fetch(remote, branch);
        if (!git.IsAncestor(source, remoteTip))
        {
            throw new ReleaseException($"{source} is not on {remote}/{branch}. A channel prerelease releases only commits that {branch} already has.");
        }

        // A tag of the other kind is from before "tag-updates" changed, so it is no build of this setting.
        var tags = git.RemoteTags(remote, "v*");
        var channelTags = tags.Select(tag => (tag.Key, Commit: tag.Value, Parsed: PrereleaseChannel.Parse(tag.Key, channel)))
            .Where(tag => tag.Parsed is not null)
            .Select(tag => (Tag: tag.Key, tag.Commit, tag.Parsed!.Value.Stable, tag.Parsed!.Value.Number))
            .OrderByDescending(tag => tag.Stable).ThenByDescending(tag => tag.Number)
            .ToList();
        if (prepared is not null)
        {
            var preparedVersion = ReleaseVersion.Parse(prepared[1..]);
            if (commits && versionFile.Version != preparedVersion)
            {
                throw new ReleaseException($"The tag {prepared} is at HEAD, but {versionFile.RelativePath} has version {versionFile.Version}.");
            }

            if (tags.TryGetValue(prepared, out var taken) && taken != head)
            {
                throw new ReleaseException(Taken(prepared, remote, taken));
            }

            RequireRequested(channel, preparedVersion);
            return new(branch, false, preparedVersion, source, head, Previous(channelTags.Select(tag => tag.Tag), preparedVersion, source));
        }

        // A rerun after the tag was pushed finds the tag of a build of the same commit, and reconciles that release.
        // It keeps the version of the build, also when a stable release or a change of the version file would give a new build another one.
        var sources = git.TagSources(remote, channelTags.Select(tag => (tag.Tag, tag.Commit)));
        foreach (var tag in channelTags.Where(tag => sources.GetValueOrDefault(tag.Tag) == (source, commits)))
        {
            var reused = PrereleaseChannel.Version(tag.Stable, channel, tag.Number);
            RequireRequested(channel, reused);
            if (checkout)
            {
                if (git.LocalTag(tag.Tag) is null)
                {
                    git.FetchTag(remote, tag.Tag);
                }

                if (git.LocalTag(tag.Tag) != tag.Commit)
                {
                    throw new ReleaseException($"The local tag {tag.Tag} is not the tag on {remote}. Delete it with git tag -d {tag.Tag}.");
                }

                git.Detach(tag.Commit);
                options.Progress($"{remote} already has {tag.Tag}, which a previous run released from {source}, so this run reconciles it.");
            }

            return new(branch, false, reused, source, tag.Commit, Previous(channelTags.Select(tag => tag.Tag), reused, source));
        }

        // The branch gets another version from the pull request of the last release.
        if (Config.BranchUpdates == BranchUpdates.PullRequest && Config.Workflow != ReleaseWorkflow.Semantic)
        {
            Pulls(remote, branch).RequireNoneOpen(remoteTip);
        }

        // A stable release since an earlier job chose the version changes the next version, but the chosen build still comes before that release.
        var chosen = options.Version is { } given && BaseBeforeRelease(versionFile, PrereleaseChannel.Parse($"v{given}", channel)!.Value.Stable, source, remoteTip, tags) is { } earlier && given == NextBuild(earlier) ? earlier : null;

        // The highest channel version must be the newest build, so a late run of an older commit does not take a higher one.
        if (Newest(channelTags.Where(tag => chosen is null || tag.Stable <= chosen).Select(tag => (tag.Tag, tag.Commit)), sources, remote, branch, remoteTip, branches) is { } newest && sources.GetValueOrDefault(newest.Tag).Source is { } built && !git.IsAncestor(built, source))
        {
            throw new ReleaseException($"{newest.Tag} was built from {built}, which {source} does not contain, so a prerelease of {source} would be numbered after newer code. Release a newer commit.");
        }

        var stable = chosen ?? ChannelBase(versionFile, source, remoteTip);
        if (chosen is null && Config.BranchUpdates == BranchUpdates.None && Config.Workflow != ReleaseWorkflow.Semantic && tags.ContainsKey($"v{stable}"))
        {
            throw new ReleaseException($"{stable} is already released from another branch, so a {channel} prerelease of {branch} cannot come before it. Set {versionFile.RelativePath} to a higher version.");
        }

        var created = NextBuild(stable);

        // The source may be an older commit than the tip, so the build is compared with everything released on the branch.
        if (chosen is null)
        {
            RequireNewer(remote, branch, created, remoteTip, versionFile.RelativePath);
        }

        RequireRequested(channel, created);
        if (git.LocalTag($"v{created}") is not null)
        {
            throw new ReleaseException($"The local tag v{created} is not on {remote}. Delete it with git tag -d v{created}.");
        }

        return new(branch, false, created, source, null, Previous(channelTags.Select(tag => tag.Tag), created, source));

        ReleaseVersion NextBuild(ReleaseVersion stable) =>
            PrereleaseChannel.Version(stable, channel, channelTags.Where(tag => tag.Stable == stable).Select(tag => tag.Number).FirstOrDefault() + 1);
    }

    // The base of a chosen build, when tag-only builds had it before the last stable releases of the branch, or null.
    private ReleaseVersion? BaseBeforeRelease(VersionFile versionFile, ReleaseVersion chosen, string source, string tip, IReadOnlyDictionary<string, string> tags)
    {
        if (Config.BranchUpdates != BranchUpdates.None || Config.Workflow == ReleaseWorkflow.Semantic)
        {
            return null;
        }

        git.RequireFullHistory();
        if (git.LatestRelease(Config.Remote, tip) is not { } latest || latest.Version < chosen)
        {
            return null;
        }

        // Another branch may have released it.
        if (tags.ContainsKey($"v{chosen}") && git.LatestRelease(Config.Remote, tip, except: release => release.Version > chosen)?.Version != chosen)
        {
            return null;
        }

        var before = git.LatestRelease(Config.Remote, tip, except: release => release.Version >= chosen);
        if (versionFile.Version != chosen && (before is null || versionFile.Version > before.Version || before.Version.NextPatch != chosen))
        {
            return null;
        }

        if (before is not null)
        {
            RequireCode(before, source);
        }

        return chosen;
    }

    // The version of a build does not depend on its commit, so a late run of an older one would get a higher version than newer code.
    private void RequireCode(ReleaseTag released, string source)
    {
        var built = git.SourceOf(released.Commit, released.Version);
        if (!git.IsAncestor(built, source))
        {
            throw new ReleaseException($"{released.Name} was released from {built}, which {source} does not contain, so a prerelease of {source} would be numbered after newer code. Release a newer commit.");
        }
    }

    // The newest build of the channel that this branch has to number after. A build of another release branch belongs to another line.
    private (string Tag, string Commit)? Newest(IEnumerable<(string Tag, string Commit)> builds, IReadOnlyDictionary<string, (string Source, bool Committed)> sources, string remote, string branch, string tip, IReadOnlyList<string> branches)
    {
        var others = new List<string>();
        foreach (var name in branches.Where(name => name != branch))
        {
            if (git.RemoteBranch(remote, name) is { } other)
            {
                git.Fetch(remote, name);
                others.Add(other);
            }
        }

        foreach (var build in builds)
        {
            if (sources.GetValueOrDefault(build.Tag).Source is not { } built || git.IsAncestor(built, tip) || !others.Any(other => git.IsAncestor(built, other)))
            {
                return build;
            }
        }

        return null;
    }

    // The next stable version: the version file, or the version that the commits choose in the semantic workflow.
    // Tag-only releases leave the version file as it is, so it counts only while it is higher than the last stable release of the branch, and can be a placeholder.
    private ReleaseVersion ChannelBase(VersionFile versionFile, string source, string tip)
    {
        var current = versionFile.Version;
        if (current.IsPrerelease)
        {
            throw new ReleaseException($"A channel prerelease needs a stable version in {versionFile.RelativePath}, not {current}.");
        }

        if (Config.Workflow != ReleaseWorkflow.Semantic)
        {
            if (Config.BranchUpdates != BranchUpdates.None)
            {
                return current;
            }

            git.RequireFullHistory();
            if (git.LatestRelease(Config.Remote, tip) is not { } released)
            {
                return current;
            }

            RequireCode(released, source);
            return released.Version >= current ? released.Version.NextPatch : current;
        }

        git.RequireFullHistory();
        if (git.LatestRelease(Config.Remote, source) is not { } previous)
        {
            return FirstSemanticVersion;
        }

        // Commits without a feature or a fix still build, as prereleases of the next patch version.
        return ConventionalCommits.Next(previous.Version, Changes(previous.Commit, source)) ?? previous.Version.NextPatch;
    }

    // The previous tag of any kind: the highest channel tag before this version, or the highest stable tag, whichever is higher.
    private string? Previous(IEnumerable<string> channelTags, ReleaseVersion created, string source) =>
        channelTags.Append(git.LatestRelease(Config.Remote, source)?.Name)
            .OfType<string>()
            .Select(tag => (Tag: tag, Version: ReleaseVersion.Parse(tag[1..])))
            .Where(tag => tag.Version < created)
            .OrderByDescending(tag => tag.Version)
            .Select(tag => tag.Tag)
            .FirstOrDefault();

    // The files of a release whose tag is on the source commit keep their version.
    private void SetVersion(VersionFile versionFile)
    {
        if (Config.TagUpdates == TagUpdates.Commit && versionFile.Version != version)
        {
            File.WriteAllText(versionFile.Path, versionFile.WithVersion(version));
        }
    }

    // Only the version file and the version references change: the changelog and the release references describe stable releases.
    private string? PrepareChannel(VersionFile versionFile)
    {
        SetVersion(versionFile);
        foreach (var reference in Config.VersionReferences)
        {
            reference.Apply(git, version, "version-references", options.Progress);
        }

        return null;
    }

    // The notes of a channel prerelease come from the provider, or else list the commits since the last stable release.
    private string ChannelNotes(string source, string tag, string channel, string? previous)
    {
        string notes;
        if (options.ReleaseNotes is { } provider)
        {
            notes = provider.Generate(new ReleaseNotesRequest(version, tag, source, previous));
        }
        else
        {
            var stable = git.LatestRelease(Config.Remote, source);
            var commits = Changes(stable?.Commit, source);
            var lines = commits.AsEnumerable().Reverse().Take(MaximumNoteCommits)
                .Select(commit => $"- {commit.Message.Split('\n')[0].Trim()} ({commit.Id[..Math.Min(7, commit.Id.Length)]})")
                .ToList();
            if (commits.Count > MaximumNoteCommits)
            {
                lines.Add($"- And {commits.Count - MaximumNoteCommits} more.");
            }

            notes = lines.Count == 0
                ? $"A {channel} prerelease of {source}."
                : $"A {channel} prerelease of {source}, with the commits since {stable?.Name ?? "the first commit"}:\n\n{string.Join("\n", lines)}";
        }

        if (!Changelog.HasNotes(notes))
        {
            throw new ReleaseException($"The generated release notes of {tag} are empty.");
        }

        options.Progress($"Generated the release notes of {tag}.");
        return notes;
    }

    // A channel release always keeps its notes in its tag.
    private string? ChannelRetained(string tag)
    {
        var message = git.TagMessage(tag) ?? string.Empty;
        var subject = $"Release {version}.\n\n";
        var retained = message.StartsWith(subject, StringComparison.Ordinal) ? message[subject.Length..] : string.Empty;
        retained = retained.EndsWith('\n') ? retained[..^1] : retained;
        return retained.Length > 0 ? retained : null;
    }

    private string Taken(string tag, string remote, string other) => $"The tag {tag} appeared on {remote} at {other} while this release ran, so another {(options.PrereleaseChannel is null ? "release took it. Release a higher version, and keep releases" : "channel prerelease took its number. Run the release again, and keep channel prereleases")} in one concurrency group.";

    // Retention runs after the release succeeded, so a failed deletion leaves a complete release, and the next build prunes again.
    private void Retain(string tag)
    {
        if (options.PrereleaseChannel is not { } channel || Config.Channels[channel].Keep is not { } keep)
        {
            return;
        }

        if (options.Host is not { } github || !Config.ReleasesOnGitHub)
        {
            options.Progress($"Skipped the retention of the {channel} channel, because {(Config.ReleasesOnGitHub ? "the release has no GitHub repository" : "the top-level \"destinations\" do not include \"github\"")}.");
            return;
        }

        try
        {
            Prune(github, Config.Remote, channel, tag, keep);
        }
        catch (ReleaseException exception)
        {
            throw new ReleaseException($"The release of {tag} succeeded, but pruning the older builds of the {channel} channel failed. The next build prunes again. {exception.Message}", exception);
        }
    }

    // The most builds that one run prunes, to stay below GitHub's limits on writes. Later builds prune the rest.
    private const int MaximumPruned = 20;

    // Retention ranks the builds of this channel by the tags on the remote, which also decide the next number, so the highest tags always stay, and so does the current build.
    // It deletes the GitHub Release of an older build when it is a published prerelease, then the tag, unless the channel publishes to nuget.org, whose packages point at the tagged commit.
    // A tag without a release is pruned again, so a failed tag deletion is retried by the next build.
    private void Prune(GitHubClient github, string remote, string channel, string tag, int keep)
    {
        var keepsTags = Config.Channels[channel].Destinations.Contains(Destination.NuGet);
        var older = git.RemoteTags(remote, "v*").Keys
            .Select(name => (Tag: name, Build: PrereleaseChannel.Parse(name, channel)))
            .Where(build => build.Build is not null)
            .OrderByDescending(build => build.Build!.Value.Stable)
            .ThenByDescending(build => build.Build!.Value.Number)
            .Skip(keep)
            .Where(build => build.Tag != tag)
            .Select(build => build.Tag)
            .ToList();

        // From the highest down. A channel without nuget.org deletes the tags it prunes, so later builds reach the rest. A channel with nuget.org keeps them, so it only ever looks at the highest older builds, where each build prunes the one that fell off the end.
        for (var index = 0; index < older.Count; index++)
        {
            var name = older[index];
            if (index == MaximumPruned)
            {
                options.Progress(keepsTags
                    ? $"Looked at the {MaximumPruned} highest older builds of the {channel} channel, which keeps its tags for nuget.org, so retention looks no further."
                    : $"Left {older.Count - index} older builds of the {channel} channel for later builds, which prune {MaximumPruned} at most.");
                return;
            }

            var release = github.FindRelease(name);

            // A published release that is no prerelease is no build to prune, and keeps its tag.
            if (release is { Prerelease: false })
            {
                continue;
            }

            if (release is not null)
            {
                github.DeleteRelease(release.Id);
                options.Progress($"Deleted the GitHub prerelease {name}, keeping the highest {keep} builds of the {channel} channel.");
            }

            if (!keepsTags)
            {
                git.DeleteRemoteTag(remote, name);
                options.Progress($"Deleted the tag {name} from {remote}.");
            }
        }
    }

    // A tag that another run pushed meanwhile stops this one, and a rerun finds its own tag there.
    private void PushTag(string remote, string tag, string commit)
    {
        var remoteTag = git.RemoteTag(remote, tag);
        if (remoteTag == commit)
        {
            options.Progress($"{remote} already has {tag}.");
            return;
        }

        if (remoteTag is not null)
        {
            throw new ReleaseException(Taken(tag, remote, remoteTag));
        }

        try
        {
            git.PushTag(remote, tag);
        }
        catch (ReleaseException exception) when (git.RemoteTag(remote, tag) is { } other && other != commit)
        {
            throw new ReleaseException(Taken(tag, remote, other), exception);
        }

        options.Progress($"Pushed {tag} to {remote}, without pushing a branch.");
    }

    // A rerun on a release commit keeps its version. Otherwise the commits since the last release tag choose it, unless a version is given.
    private static readonly ReleaseVersion FirstSemanticVersion = new(1, 0, 0);

    private ReleaseVersion Semantic(VersionFile versionFile, string head)
    {
        var rerun = options.Version ?? versionFile.Version;
        if (rerun.IsPrerelease)
        {
            throw new ReleaseException($"The semantic workflow releases only stable versions, not {rerun}. Set a stable version in {versionFile.RelativePath}, or release prereleases with the numeric workflow.");
        }

        if (git.LocalTag($"v{rerun}") == head)
        {
            return rerun;
        }

        // A shallow clone has no tags, which would look like a first release.
        git.RequireFullHistory();
        if (options.Version is not { } given)
        {
            return FromCommits(head);
        }

        return git.LatestRelease(Config.Remote, head) is { } previous && given <= previous.Version
            ? throw new ReleaseException($"The version {given} must be greater than the last release {previous.Version}.")
            : given;
    }

    // The commits of a release pull request say nothing about the next release.
    private List<CommitMessage> Changes(string? since, string commit) =>
        [.. git.CommitsSince(since, commit).Where(change => !ReleasePullRequests.IsReleaseCommit(change.Message))];

    private ReleaseVersion FromCommits(string head)
    {
        // The first release has no tag to compare with.
        if (git.LatestRelease(Config.Remote, head) is not { } previous)
        {
            options.Progress($"Found no release tag, so the first release is {FirstSemanticVersion}.");
            return FirstSemanticVersion;
        }

        var commits = Changes(previous.Commit, head);
        var version = ConventionalCommits.Next(previous.Version, commits)
            ?? throw new ReleaseException($"No commit since {previous.Name} is a feature, a fix, or a breaking change, so there is nothing to release. Use Conventional Commits, such as \"fix: ...\", or pass a version.");
        options.Progress($"Chose {version} from {commits.Count} {(commits.Count == 1 ? "commit" : "commits")} since {previous.Name}.");
        return version;
    }

    // Validation sees the files as they will be committed, and must leave them and the rest of the checkout as it found them.
    private void Validate(string root)
    {
        var before = git.Snapshot();
        foreach (var command in Config.Validation)
        {
            options.Progress($"Running {ProcessRunner.Display(command)}.");
            options.Runner.Check(command, root, Variables());
        }

        // The release and development commits add every file, so validation output must be ignored.
        var after = git.Snapshot();
        var changed = before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Where(path => before.GetValueOrDefault(path) != after.GetValueOrDefault(path))
            .ToList();
        var status = git.StatusEntries();
        CleanCheckout.Require([
            .. status.Where(entry => changed.Any(path => path == entry.Path || (entry.Path.EndsWith('/') && path.StartsWith(entry.Path, StringComparison.Ordinal)))),
            // A reverted edit, or a removed new file of a hook, leaves no status entry.
            .. changed.Where(path => !after.ContainsKey(path)).Select(path => (File.Exists(Path.Combine(git.Root, path)) ? " M" : " D", path)),
        ]);
    }

    // The error that stopped the release is the one to report, so a failure to restore only adds a message.
    private void Restore(IReadOnlyList<string>? edits)
    {
        try
        {
            git.Restore(edits ?? git.ChangedPaths());
            var left = git.Status();
            if (left.Count > 0)
            {
                options.Progress($"Restored the release files. npr left these other changes in the checkout:\n{string.Join("\n", left)}");
            }
        }
        catch (ReleaseException exception)
        {
            options.Progress($"Restoring the release files failed. {exception.Message}");
        }
    }

    private string? Prepare(string root, VersionFile versionFile)
    {
        SetVersion(versionFile);
        foreach (var reference in Config.VersionReferences)
        {
            reference.Apply(git, version, "version-references", options.Progress, Workflows);
        }

        foreach (var reference in Config.ReleaseReferences)
        {
            reference.Apply(git, version, "release-references", options.Progress, Workflows);
        }

        if (ChangelogFile(root) is not { } changelog)
        {
            return null;
        }

        var release = changelog.Editor.Release(File.ReadAllText(changelog.Path), version, Config.ReleaseDate(options.Clock.GetUtcNow()));
        File.WriteAllText(changelog.Path, release.Source);
        return release.Notes;
    }

    private string? Notes(string root) => ChangelogFile(root) is { } changelog
        ? changelog.Editor.Release(File.ReadAllText(changelog.Path), version, Config.ReleaseDate(options.Clock.GetUtcNow())).Notes
        : null;

    // A release notes provider replaces the changelog, which is then never read or changed.
    private (Changelog Editor, string Path)? ChangelogFile(string root) => options.ReleaseNotes is null ? Config.ChangelogFor(root) : null;

    private string? Generate(string source, string tag)
    {
        if (options.ReleaseNotes is not { } provider)
        {
            return null;
        }

        // Several versions can be released from one commit without the branch, and the notes of each start at the release before that commit.
        var previous = git.LatestRelease(Config.Remote, source, except: release => LeavesBranch && git.SourceOf(release.Commit, release.Version) == source);
        var notes = provider.Generate(new ReleaseNotesRequest(version, tag, source, previous?.Name));
        if (!Changelog.HasNotes(notes))
        {
            throw new ReleaseException($"The generated release notes of {tag} are empty.");
        }

        options.Progress($"Generated the release notes of {tag}.");
        return notes;
    }

    // Generated notes follow the subject that npr writes and an empty line, and the tag message ends with one more line break.
    private string? Retained(string tag)
    {
        var message = git.TagMessage(tag) ?? string.Empty;
        var subject = $"Release {version}.\n\n";
        var retained = message.StartsWith(subject, StringComparison.Ordinal) ? message[subject.Length..] : string.Empty;
        retained = retained.EndsWith('\n') ? retained[..^1] : retained;
        if (options.ReleaseNotes is null)
        {
            return retained.Length == 0
                ? null
                : throw new ReleaseException($"The tag {tag} keeps generated release notes, but no release notes provider is set. Set changelog-format to \"github-release-notes\" to release it.");
        }

        return retained.Length > 0
            ? retained
            : throw new ReleaseException($"The tag {tag} was prepared without generated release notes, and npr generates them only before the release commit. Release it with the changelog-format it was prepared with.");
    }

    private void Publish(string downloads, Dictionary<string, string> outcomes)
    {
        string? key = null;
        foreach (var package in packages!.All.OrderBy(package => package.IsSymbols))
        {
            if (!package.IsSymbols && Verifier.Published(package, downloads))
            {
                outcomes[package.Path] = "reused";
                options.Progress($"{package.Id} {version} is already on nuget.org with the same contents.");
                continue;
            }

            if (package.IsSymbols && outcomes[packages.Packages.Single(main => main.Id == package.Id).Path] == "reused")
            {
                // nuget.org does not serve symbol packages for comparison, so they are pushed again and a conflict means they are there.
                options.Progress($"Pushing {package.FileName} again, since its package was already published.");
            }

            key ??= options.ApiKey();
            var outcome = options.Publisher.Push(package, key);
            if (outcome == PushOutcome.AlreadyExists && !package.IsSymbols && !Verifier.Published(package, downloads))
            {
                throw new ReleaseException($"nuget.org already has {package.Id} {version}, but does not serve it yet. Run the release again once it does.");
            }

            outcomes[package.Path] = outcome == PushOutcome.Published ? "published" : "reused";
            options.Progress($"{(outcome == PushOutcome.Published ? "Published" : "Kept the existing")} {package.FileName}.");
        }
    }

    private void Push(string remote, string branch, string tag, string commit)
    {
        var remoteTag = git.RemoteTag(remote, tag);
        if (remoteTag == commit)
        {
            // The branch may be gone from the remote, and fetching a missing branch fails.
            var remoteTip = git.RemoteBranch(remote, branch);
            if (remoteTip is not null)
            {
                git.Fetch(remote, branch);
                if (git.IsAncestor(commit, remoteTip))
                {
                    options.Progress($"{remote} already has {tag} and the release commit.");
                    return;
                }
            }

            git.Push(remote, branch);
            return;
        }

        git.PushAtomic(remote, branch, tag);
        options.Progress($"Pushed {branch} and {tag} to {remote}.");
    }

    // The version that the branch moved on to after the release commit, with the next development commit of an earlier run, or null when the branch still has the released version.
    private (ReleaseVersion Version, string? DevelopmentCommit)? LaterVersion(string versionPath, string remote, string branch, string commit)
    {
        var tip = git.RemoteBranch(remote, branch);
        if (tip is null || tip == commit)
        {
            return null;
        }

        git.Fetch(remote, branch);
        if (!git.IsAncestor(commit, tip) || git.Contents(tip, versionPath) is not { } contents || VersionFile.VersionIn(contents) is not { } found || found == version)
        {
            return null;
        }

        return (found, git.CommitsSince(commit, tip).FirstOrDefault(message => message.Message == $"Prepare for {next} development.")?.Id);
    }

    private string Next(string root, string versionPath, string remote, string branch)
    {
        // The hooks before this step may already have edited files, so the version file is read again.
        var versionFile = VersionFile.Find(root, versionPath);
        File.WriteAllText(versionFile.Path, versionFile.WithVersion(next!));
        try
        {
            foreach (var reference in Config.VersionReferences)
            {
                reference.Apply(git, next!, "version-references", options.Progress);
            }
        }
        catch (ReleaseException exception)
        {
            throw new ReleaseException($"{version} is released, but setting the next development version failed. Commit {next} to {branch} by hand.\n{exception.Message}", exception);
        }

        if (ChangelogFile(root) is { } changelog)
        {
            File.WriteAllText(changelog.Path, changelog.Editor.Next(File.ReadAllText(changelog.Path), version, next!));
        }

        var commit = git.CommitAll($"Prepare for {next} development.");
        if (!PushesBranch)
        {
            options.Progress($"Committed the next development version {next}.");
            return commit;
        }

        try
        {
            git.Push(remote, branch);
        }
        catch (ReleaseException exception)
        {
            throw new ReleaseException($"{version} is released, but pushing the next development version failed. Commit {next} to {branch} by hand.\n{exception.Message}", exception);
        }

        options.Progress($"Pushed the next development version {next}.");
        return commit;
    }

    private void Step(ReleaseStep step, Action action, bool editable = false)
    {
        RunHooks(step, before: true, editable);
        var head = git.Head();
        action();
        if (step is not (ReleaseStep.Commit or ReleaseStep.Next))
        {
            RequireHead(head, $"A command of the {Name(step)} step");
        }

        completed.Add(step);
        RunHooks(step, before: false, editable && step != ReleaseStep.Next);
    }

    private void RunHooks(ReleaseStep step, bool before, bool editable)
    {
        foreach (var hook in options.Hooks.For(step, before))
        {
            var snapshot = editable ? null : git.Snapshot();
            var head = git.Head();
            var name = $"A hook {(before ? "before" : "after")} the {Name(step)} step";
            hook(new ReleaseHookContext(step, git.Root, version, next, packages, [.. completed]) { SourceDateEpoch = sourceDateEpoch });

            // The branch may move on after the release commit is tagged and published.
            if (!editable || step != ReleaseStep.Next)
            {
                RequireHead(head, name);
            }

            if (snapshot is not null && !Same(snapshot, git.Snapshot()))
            {
                throw new ReleaseException($"{name} changed files. Only hooks of the prepare step and hooks before the next step may change files.");
            }
        }
    }

    // Git tags HEAD and pushes the branch, so both must stay at the commit that the packages are built from.
    private void RequireHead((string? Commit, string? Branch) head, string name)
    {
        var now = git.Head();
        if (now.Commit != head.Commit)
        {
            throw new ReleaseException($"{name} moved HEAD from {head.Commit} to {now.Commit}. Commands and hooks must not make a commit or check out another one. Undo it with \"git reset --keep {head.Commit}\" before the next release.");
        }

        if (now.Branch != head.Branch)
        {
            throw new ReleaseException($"{name} switched from {head.Branch ?? "a detached HEAD"} to {now.Branch ?? "a detached HEAD"}. Commands and hooks must not switch branches.");
        }
    }

    private static string Name(ReleaseStep step) => step.ToString().ToLowerInvariant();

    private static bool Same(Dictionary<string, string> first, Dictionary<string, string> second) =>
        first.Count == second.Count && first.All(entry => second.GetValueOrDefault(entry.Key) == entry.Value);

    // Builds take the time of the commit that the release started from, so a rerun gets the same time as the first run.
    private void CaptureTime(GuardResult guard, string? channel)
    {
        var captured = PushesBranch && guard.ReleaseCommit is { } released && git.Subject(released) == $"Release {version}."
            ? git.Commit($"{released}^") ?? released
            : guard.Source;
        sourceDateEpoch = git.CommitTime(captured).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // Commands that build take the source date and the version from their environment.
    private ProcessRunner Builder() => new(new Dictionary<string, string?>(options.Runner.Environment) { ["SOURCE_DATE_EPOCH"] = sourceDateEpoch, ["NPR_RELEASE_VERSION"] = version.ToString() });

    private Dictionary<string, string?> Variables()
    {
        var variables = new Dictionary<string, string?>
        {
            ["NPR_RELEASE_VERSION"] = version.ToString(),
            ["NPR_NEXT_VERSION"] = next?.ToString() ?? string.Empty,
            ["NPR_CHANNEL"] = options.PrereleaseChannel ?? string.Empty,
        };

        // A null value would remove a variable that the caller set.
        if (sourceDateEpoch is not null)
        {
            variables["SOURCE_DATE_EPOCH"] = sourceDateEpoch;
        }

        return variables;
    }

    private ReleaseResult Result(string tag, string commit, Dictionary<string, string> outcomes, string? developmentCommit, VerificationStatus status, int attempts) =>
        new(version, tag, commit, [.. packages!.All.Select(package => new ReleasedPackage(package.Id, package.FileName, package.ContentDigest, outcomes[package.Path]))], developmentCommit is null ? null : next, developmentCommit, status, attempts)
        {
            Assets = assets is null ? [] : assets.Inventory is null ? assets.Files : [.. assets.Files, new ReleaseAsset(Path.GetFileName(assets.Inventory), new FileInfo(assets.Inventory).Length, assets.InventorySha256!)],
            Attestation = attested.Count > 0 ? options.Attestation : null,
            SbomAttestation = attested.Count > 0 ? options.SbomAttestation : null,
            AttestedFiles = attested,
            AttestedImages = attested.Count > 0 ? images : [],
            PrereleaseChannel = options.PrereleaseChannel,
        };

    // Git reports real paths, so this also catches a path that reaches the repository through a symbolic link.
    private bool InsideRepository(string path, string root)
    {
        var existing = path;
        while (!Directory.Exists(existing))
        {
            existing = Path.GetDirectoryName(existing)!;
        }

        var result = options.Runner.Run(["git", "rev-parse", "--show-toplevel"], existing);
        return result.Succeeded && Inside(Path.GetFullPath(result.Output.Trim()), root);
    }

    private static bool Inside(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }

    // What the guard found: the branch, whether the release may become the latest, the version, the commit the release starts from, the release commit when it exists, and the previous tag of a channel prerelease.
    private sealed record GuardResult(string Branch, bool Latest, ReleaseVersion Version, string Source, string? ReleaseCommit, string? Previous);
}
