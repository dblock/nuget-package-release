namespace NuGetPackageRelease;

/// <summary>
/// The steps of a release, in the order they run.
/// </summary>
public enum ReleaseStep
{
    /// <summary>
    /// Checks the branch, the work tree, the remote, the version, and the tag.
    /// </summary>
    Guard,

    /// <summary>
    /// Runs the validation commands.
    /// </summary>
    Validate,

    /// <summary>
    /// Writes the release version and dates the changelog, or generates the release notes.
    /// </summary>
    Prepare,

    /// <summary>
    /// Commits the release.
    /// </summary>
    Commit,

    /// <summary>
    /// Downloads files, packs once, verifies the packages in a consumer, and builds, keeps, and checks the release assets.
    /// </summary>
    Pack,

    /// <summary>
    /// Creates the local tag and the recovery bundle.
    /// </summary>
    Tag,

    /// <summary>
    /// Publishes the packages to nuget.org.
    /// </summary>
    Publish,

    /// <summary>
    /// Pushes the release commit and tag together.
    /// </summary>
    Push,

    /// <summary>
    /// Creates or updates the GitHub Release.
    /// </summary>
    Host,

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
    /// The build provenance attestation of the published files, or null without one.
    /// </summary>
    public ReleaseAttestation? Attestation { get; init; }

    /// <summary>
    /// The files that the attestation covers: the packages, the release assets, and their inventory, or empty without an attestation.
    /// </summary>
    public IReadOnlyList<ReleaseAsset> AttestedFiles { get; init; } = [];

    /// <summary>
    /// The release assets and the inventory that lists them, or empty without assets.
    /// </summary>
    public IReadOnlyList<ReleaseAsset> Assets { get; init; } = [];
}

/// <summary>
/// A build provenance attestation that the workflow created for the prepared files before the publish phase.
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
/// <param name="Packages">The packed packages, once the pack step has run.</param>
/// <param name="Completed">The steps that already ran.</param>
public sealed record ReleaseStepContext(ReleaseStep Step, string Root, ReleaseVersion Version, ReleaseVersion? NextVersion, PackedPackages? Packages, IReadOnlyList<ReleaseStep> Completed);

/// <summary>
/// Code that runs before or after release steps, in the order it was added.
/// Only prepare and next hooks may change files, and the release commits their changes.
/// </summary>
public sealed class ReleaseHooks
{
    private readonly List<(ReleaseStep Step, bool Before, Action<ReleaseStepContext> Hook)> hooks = [];
    private readonly List<Action<ReleaseResult>> successes = [];
    private readonly List<Action<Exception>> failures = [];

    /// <summary>
    /// Adds a hook that runs before a step.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="hook">The hook.</param>
    /// <returns>These hooks.</returns>
    public ReleaseHooks Before(ReleaseStep step, Action<ReleaseStepContext> hook) => Add(step, before: true, hook);

    /// <summary>
    /// Adds a hook that runs after a step.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="hook">The hook.</param>
    /// <returns>These hooks.</returns>
    public ReleaseHooks After(ReleaseStep step, Action<ReleaseStepContext> hook) => Add(step, before: false, hook);

    /// <summary>
    /// Adds a hook that runs once after a whole release succeeds, and not after a prepare. When it throws, npr reports that the release succeeded but the hook failed, and fails.
    /// </summary>
    /// <param name="hook">The hook, which gets the result.</param>
    /// <returns>These hooks.</returns>
    public ReleaseHooks OnSuccess(Action<ReleaseResult> hook)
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
    public ReleaseHooks OnFailure(Action<Exception> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        failures.Add(hook);
        return this;
    }

    internal IReadOnlyList<Action<ReleaseResult>> Successes => successes;

    internal IReadOnlyList<Action<Exception>> Failures => failures;

    internal IEnumerable<Action<ReleaseStepContext>> For(ReleaseStep step, bool before) =>
        hooks.Where(hook => hook.Step == step && hook.Before == before).Select(hook => hook.Hook);

    private ReleaseHooks Add(ReleaseStep step, bool before, Action<ReleaseStepContext> hook)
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
    public NprConfig Config { get; init; } = new();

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
    /// </summary>
    public ReleaseVersion? Version { get; init; }

    /// <summary>
    /// The default branch, instead of the configured or remote default branch.
    /// </summary>
    public string? DefaultBranch { get; init; }

    /// <summary>
    /// The nuget.org client.
    /// </summary>
    public required NuGetClient NuGet { get; init; }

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
    /// The GitHub client, or null to skip the GitHub Release.
    /// </summary>
    public GitHubClient? GitHub { get; init; }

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
    /// Whether the publish phase fails without <see cref="Attestation"/>, because the workflow was asked to attest the files. The failure runs the failure callbacks.
    /// </summary>
    public bool RequireAttestation { get; init; }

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
    public ReleaseHooks Hooks { get; init; } = new();
}

/// <summary>
/// Runs a release: guard, validate, prepare, commit, pack, tag, publish, push, host, next, and verify.
/// </summary>
/// <param name="options">The services and settings.</param>
public sealed class ReleaseEngine(ReleaseOptions options)
{
    private readonly List<ReleaseStep> completed = [];
    private Git git = null!;
    private ReleaseVersion version = null!;
    private ReleaseVersion? next;
    private PackedPackages? packages;
    private ReleaseAssets? assets;
    private List<ReleaseAsset> attested = [];

    private NprConfig Config => options.Config;

    private NuGetVerifier Verifier => new(options.NuGet, options.Sleep, options.Progress);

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
            return Release(mode);
        }

        ReleaseResult result;
        try
        {
            result = Release(mode);
        }
        catch (Exception exception)
        {
            // Any error of a step or a hook runs the failure callbacks, and is then rethrown unchanged.
            Failed(exception);
            throw;
        }

        // The prepare phase is only half of a release, so the publish phase runs the success callbacks.
        if (mode != ReleaseMode.PreparePhase)
        {
            Succeeded(result);
        }

        return result;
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
        CheckReleaseNotes();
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
        var versionFile = VersionFile.Find(root, Config.VersionFile);
        var guard = Guard(root, remote, versionFile);
        version = guard.Version;
        next = Config.NextVersion.After(version);
        var tag = $"v{version}";

        GuardStep(root);
        Step(ReleaseStep.Validate, () =>
        {
            foreach (var command in Config.Validation)
            {
                options.Progress($"Running {ProcessRunner.Display(command)}.");
                options.Runner.Check(command, root, Variables());
            }

            // The release and development commits add every file, so validation output must be ignored.
            CleanCheckout.Require(git.StatusEntries());
        });

        string notes = $"Release {version}.";
        string? generated = null;
        var commit = guard.ReleaseCommit;
        if (commit is null)
        {
            Step(ReleaseStep.Prepare, () =>
            {
                // Notes are generated from the commit the release starts from, before any file changes.
                generated = Generate(guard.Source, tag);
                notes = Prepare(root, versionFile) ?? generated ?? notes;
            }, editable: true);
            Step(ReleaseStep.Commit, () => commit = git.CommitAll($"Release {version}."));
        }
        else
        {
            notes = Retained(tag) ?? Notes(root) ?? notes;
            options.Progress($"Reusing the release commit {commit} of {tag}.");
        }

        Step(ReleaseStep.Pack, () =>
        {
            // Downloads come first, so the packages and the assets can include the files.
            if (Config.Download.Count > 0)
            {
                var downloader = options.Downloader ?? throw new ReleaseException("download needs a downloader in the release options.");
                downloader.Download(root, Config.Download, Path.Combine(artifacts, "downloads"), options.Runner, options.Progress);
            }

            packages = new Packer(options.Runner).Pack(root, Config.Pack, version, Path.Combine(artifacts, "packages"));
            ContentAudit.Verify(git, commit!, packages.Packages, Config.ContentAuditAllow, Config.Download.Select(entry => entry.Into));
            var report = new PackageConsumer(options.Runner).Verify(packages, options.ConsumerSources, Path.Combine(artifacts, "consumer"));
            options.Progress($"Packed {string.Join(", ", packages.All.Select(package => package.FileName))}.");
            if (report.Skipped.Count > 0)
            {
                options.Progress($"The consumer check skipped {string.Join(", ", report.Skipped)}, which are neither libraries nor tools.");
            }

            if (Config.Assets.Count > 0)
            {
                assets = BuildAssets(root, Path.Combine(artifacts, "assets"), commit!);
            }
        });

        Step(ReleaseStep.Tag, () =>
        {
            if (guard.ReleaseCommit is null)
            {
                // The tag keeps generated notes, so publication and reruns reuse them without generating them again.
                git.Tag(tag, generated is null ? $"Release {version}.\n" : $"Release {version}.\n\n{generated}\n");
            }

            git.Bundle(Path.Combine(artifacts, ReleaseAssets.Bundle), guard.Branch, tag);

            // The manifest lets the publish phase check that it publishes exactly these files.
            PreparedRelease.Write(artifacts, version, tag, commit!, guard.Branch, packages!, assets);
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

        var versionFile = VersionFile.Find(root, Config.VersionFile);
        var guard = Guard(root, Config.Remote, versionFile);
        version = guard.Version;
        next = Config.NextVersion.After(version);
        var tag = $"v{version}";
        if (guard.ReleaseCommit is not { } commit)
        {
            throw new ReleaseException($"The tag {tag} is not at HEAD. Run npr release --phase prepare in this checkout first.");
        }

        var prepared = PreparedRelease.Read(artifacts);
        if (prepared.Version != version || prepared.Tag != tag || prepared.Commit != commit || prepared.Branch != guard.Branch)
        {
            throw new ReleaseException($"The artifact directory {artifacts} has {prepared.Tag} at {prepared.Commit} on {prepared.Branch}, not {tag} at {commit} on {guard.Branch}.");
        }

        prepared.Verify(artifacts);
        packages = Packer.Read(Path.Combine(artifacts, PreparedRelease.PackagesDirectory), version);
        assets = prepared.Assets(artifacts);
        completed.AddRange([ReleaseStep.Guard, ReleaseStep.Validate, ReleaseStep.Prepare, ReleaseStep.Commit, ReleaseStep.Pack, ReleaseStep.Tag]);
        if (options.PreservedArtifact is { } preserved)
        {
            preserved.Verify(artifacts, prepared.Paths, Path.Combine(artifacts, "preserved.zip"));
            options.Progress($"Verified the artifact {PreservedArtifact.Name(preserved.Run, preserved.Attempt)} against the prepared files.");
        }

        if (options.RequireAttestation && options.Attestation is null)
        {
            throw new ReleaseException("The release asked for build provenance attestations, but the workflow created none, so nothing is published.");
        }

        if (options.Attestation is { } attestation)
        {
            attested = [.. prepared.Files.Where(file => file.Path != ReleaseAssets.Bundle).Select(file => new ReleaseAsset(Path.GetFileName(file.Path), file.Size, file.Sha256))];
            options.Progress($"The attestation {attestation.Id} covers {string.Join(", ", attested.Select(file => file.Name))}.");
        }

        options.Progress($"Publishing the prepared {tag} without packing again.");
        var notes = Retained(tag) ?? Notes(root) ?? $"Release {version}.";
        return Complete(root, artifacts, versionFile.RelativePath, guard.Branch, guard.Latest, tag, commit, notes);
    }

    private ReleaseResult Complete(string root, string artifacts, string versionPath, string branch, bool latest, string tag, string commit, string notes)
    {
        var remote = Config.Remote;
        var outcomes = packages!.All.ToDictionary(package => package.Path, package => "pending");
        Step(ReleaseStep.Publish, () => Publish(Path.Combine(artifacts, "published"), outcomes));
        Step(ReleaseStep.Push, () => Push(remote, branch, tag, commit));
        if (options.GitHub is { } github && Config.GitHubRelease)
        {
            Step(ReleaseStep.Host, () =>
            {
                // The retained assets must still be the files that the artifact check saw.
                assets?.Verify();
                // A prerelease is never the latest GitHub Release.
                var result = github.Publish(tag, tag, notes, [.. packages.All.Select(package => package.Path)], latest && !version.IsPrerelease, assets is null ? null : [.. assets.Paths], version.IsPrerelease);
                options.Progress($"{(result.Created ? "Created" : "Reconciled")} the GitHub Release {tag}.");
            });
        }

        string? developmentCommit = null;
        if (next is not null)
        {
            Step(ReleaseStep.Next, () => developmentCommit = Next(root, versionPath, remote, branch), editable: true);
        }

        var (status, attempts) = (VerificationStatus.Pending, 0);
        Step(ReleaseStep.Verify, () => (status, attempts) = Verifier.Verify(packages.Packages, Config.VerificationAttempts, TimeSpan.FromSeconds(Config.VerificationDelaySeconds), Path.Combine(artifacts, "verified")));
        return Result(tag, commit, outcomes, developmentCommit, status, attempts);
    }

    /// <summary>
    /// Checks what a release needs without changing the working tree, the branches, the tags, the remote, nuget.org, or GitHub, and without running hooks: the guard, the changelog, a dry run of the push, the nuget.org credentials, and the GitHub rulesets that would block the push.
    /// </summary>
    /// <returns>What each check found.</returns>
    /// <exception cref="ReleaseException">The guard failed, or a check found a problem. The message lists every problem.</exception>
    public PreflightResult Preflight()
    {
        ArgumentNullException.ThrowIfNull(options);
        CheckReleaseNotes();
        git = Git.Open(options.Root, options.Runner, options.Identity);
        var root = git.Root;
        var remote = Config.Remote;
        var versionFile = VersionFile.Find(root, Config.VersionFile);
        var guard = Guard(root, remote, versionFile);
        version = guard.Version;
        var tag = $"v{version}";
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
            // A preflight runs no hooks, so it checks the download directories and the references without the Guard step.
            FileDownloader.CheckDirectories(root, Config.Download, options.Runner);
            CheckReferences(root);
            return $"{guard.Branch} is clean and at the tip of {remote}/{guard.Branch}, and {tag} is not taken." + (Config.Download.Count > 0 ? " The download directories are ignored by Git and empty." : string.Empty);
        });
        Check(() => guard.ReleaseCommit is not null ? $"{tag} is already at HEAD, so a release reuses its commit."
            : options.ReleaseNotes is not null ? "GitHub generates the release notes when the release runs."
            : Notes(root) is null ? "There is no changelog to release."
            : $"The changelog has notes for {version}.");
        Check(() =>
        {
            git.PushDryRun(remote, guard.Branch, tag);
            return $"{remote} would accept pushing {guard.Branch} and {tag}.";
        });
        Check(() => options.CredentialsCheck is { } credentials ? credentials() : "Skipped the nuget.org credentials, because no check is configured.");
        Check(() =>
        {
            if (options.Rulesets is not { } github)
            {
                return $"Skipped the GitHub rulesets, because {remote} is not on GitHub.";
            }

            var (blockers, warnings) = GitHubRules.Check(github, guard.Branch, tag);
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

            return blockers.Count == 0 ? $"No ruleset of {github.Repository} blocks pushing {guard.Branch} or creating {tag}." : null;
        });

        if (failures.Count > 0)
        {
            throw new ReleaseException($"The preflight found {(failures.Count == 1 ? "a problem" : $"{failures.Count} problems")}:\n{string.Join("\n", failures)}");
        }

        return new PreflightResult(version, tag, guard.Branch, checks);
    }

    private void CheckReleaseNotes()
    {
        if (Config.ChangelogFormat == ChangelogFormat.GitHubReleaseNotes && (options.ReleaseNotes is null || !Config.GitHubRelease))
        {
            throw new ReleaseException("changelog-format \"github-release-notes\" needs a release notes provider and a GitHub Release.");
        }
    }

    // A misconfigured download directory fails before validation. The Pack step checks again before it downloads.
    private void GuardStep(string root) => Step(ReleaseStep.Guard, () =>
    {
        FileDownloader.CheckDirectories(root, Config.Download, options.Runner);
        CheckReferences(root);
    });

    // A renamed file or a reworded line stops the release before any change.
    private void CheckReferences(string root)
    {
        foreach (var reference in Config.VersionReferences)
        {
            reference.Check(root, "version-references");
        }

        foreach (var reference in Config.ReleaseReferences)
        {
            reference.Check(root, "release-references");
        }
    }

    private ReleaseAssets BuildAssets(string root, string directory, string commit)
    {
        var variables = new Dictionary<string, string?>(Variables())
        {
            ["NPR_RELEASE_COMMIT"] = commit,
            ["SOURCE_DATE_EPOCH"] = git.CommitTime(commit).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        var status = git.Status();
        if (Config.AssetsCommand is { } command)
        {
            RunCommand("assets-command", command, root, variables, status, commit, directory: null);
        }

        // The inventory is named after the first package, since a release has one version but may have many packages.
        var retained = ReleaseAssets.Retain(root, Config.Assets, directory, packages!.Packages[0].Id, version, commit, packages.All.Select(package => package.FileName));
        variables["NPR_ASSET_DIRECTORY"] = directory;
        variables.Remove("SOURCE_DATE_EPOCH");
        RunCommand("artifact-check-command", Config.ArtifactCheckCommand!, root, variables, status, commit, directory);
        retained.Verify();
        options.Progress($"Built and checked the release assets {string.Join(", ", retained.Files.Select(file => file.Name))}.");
        return retained;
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

    private (string Branch, bool Latest, ReleaseVersion Version, string Source, string? ReleaseCommit) Guard(string root, string remote, VersionFile versionFile)
    {
        var defaultBranch = options.DefaultBranch ?? Config.DefaultBranch ?? git.RemoteDefaultBranch(remote)
            ?? throw new ReleaseException($"Could not find the default branch of {remote}. Set \"default-branch\" in {NprConfig.FileName}.");
        var branch = git.CurrentBranch();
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

        git.RequireClean();
        var head = git.Commit("HEAD")!;
        var remoteTip = git.RemoteBranch(remote, branch) ?? throw new ReleaseException($"{remote} has no branch {branch}.");
        git.Fetch(remote, branch);
        var released = Config.Workflow == ReleaseWorkflow.Semantic ? Semantic(versionFile, head) : options.Version ?? versionFile.Version;
        var tag = $"v{released}";
        var localTag = git.LocalTag(tag);
        if (localTag is not null && localTag != head)
        {
            throw new ReleaseException($"The tag {tag} already points to {localTag}, not to HEAD {head}.");
        }

        var remoteTag = git.RemoteTag(remote, tag);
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

        // A release from another branch patches an older line, so it must not replace the latest GitHub Release.
        return (branch, branch == defaultBranch, released, head, localTag);
    }

    // A rerun on a release commit keeps its version. Otherwise the commits since the last release tag choose it, unless a version is given.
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

        // The first release has no tag to compare with, so it releases the version file, as a numeric release does.
        if (git.LatestReleaseTag(head) is not { } previous)
        {
            options.Progress($"Found no release tag, so the first release is the version in {versionFile.RelativePath}.");
            return rerun;
        }

        var previousVersion = ReleaseVersion.Parse(previous[1..]);
        if (options.Version is { } given)
        {
            return given > previousVersion
                ? given
                : throw new ReleaseException($"The version {given} must be greater than the last release {previousVersion}.");
        }

        var commits = git.CommitsSince(previous, head);
        var version = ConventionalCommits.Next(previousVersion, commits)
            ?? throw new ReleaseException($"No commit since {previous} is a feature, a fix, or a breaking change, so there is nothing to release. Use Conventional Commits, such as \"fix: ...\", or pass a version.");
        options.Progress($"Chose {version} from {commits.Count} {(commits.Count == 1 ? "commit" : "commits")} since {previous}.");
        return version;
    }

    private string? Prepare(string root, VersionFile versionFile)
    {
        if (versionFile.Version != version)
        {
            File.WriteAllText(versionFile.Path, versionFile.WithVersion(version));
        }

        foreach (var reference in Config.VersionReferences)
        {
            reference.Apply(root, version, "version-references");
        }

        foreach (var reference in Config.ReleaseReferences)
        {
            reference.Apply(root, version, "release-references");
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

        var notes = provider.Generate(new ReleaseNotesRequest(version, tag, source, git.LatestReleaseTag(source)));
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
            var outcome = options.NuGet.Push(package, key);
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

    private string Next(string root, string versionPath, string remote, string branch)
    {
        // The hooks before this step may already have edited files, so the version file is read again.
        var versionFile = VersionFile.Find(root, versionPath);
        File.WriteAllText(versionFile.Path, versionFile.WithVersion(next!));
        try
        {
            foreach (var reference in Config.VersionReferences)
            {
                reference.Apply(root, next!, "version-references");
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
        action();
        completed.Add(step);
        RunHooks(step, before: false, editable && step != ReleaseStep.Next);
    }

    private void RunHooks(ReleaseStep step, bool before, bool editable)
    {
        foreach (var hook in options.Hooks.For(step, before))
        {
            var status = editable ? null : git.Status();
            hook(new ReleaseStepContext(step, git.Root, version, next, packages, [.. completed]));
            if (status is not null && !status.SequenceEqual(git.Status()))
            {
                throw new ReleaseException($"A hook {(before ? "before" : "after")} the {step.ToString().ToLowerInvariant()} step changed files. Only hooks of the prepare step and hooks before the next step may change files.");
            }
        }
    }

    private Dictionary<string, string?> Variables() => new()
    {
        ["NPR_RELEASE_VERSION"] = version.ToString(),
        ["NPR_NEXT_VERSION"] = next?.ToString() ?? string.Empty,
    };

    private ReleaseResult Result(string tag, string commit, Dictionary<string, string> outcomes, string? developmentCommit, VerificationStatus status, int attempts) =>
        new(version, tag, commit, [.. packages!.All.Select(package => new ReleasedPackage(package.Id, package.FileName, package.ContentDigest, outcomes[package.Path]))], developmentCommit is null ? null : next, developmentCommit, status, attempts)
        {
            Assets = assets is null ? [] : [.. assets.Files, new ReleaseAsset(Path.GetFileName(assets.Inventory), new FileInfo(assets.Inventory).Length, assets.InventorySha256)],
            Attestation = attested.Count > 0 ? options.Attestation : null,
            AttestedFiles = attested,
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
}
