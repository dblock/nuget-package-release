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
    /// Writes the release version and dates the changelog.
    /// </summary>
    Prepare,

    /// <summary>
    /// Commits the release.
    /// </summary>
    Commit,

    /// <summary>
    /// Packs once and verifies the packages in a consumer.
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
public sealed record ReleaseResult(ReleaseVersion Version, string Tag, string Commit, IReadOnlyList<ReleasedPackage> Packages, ReleaseVersion? NextVersion, string? DevelopmentCommit, VerificationStatus Verification, int Attempts);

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
    /// An empty or new directory outside the repository for the packages, the consumer, and the bundle.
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
    /// The GitHub client, or null to skip the GitHub Release.
    /// </summary>
    public GitHubClient? GitHub { get; init; }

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

    private NprConfig Config => options.Config;

    /// <summary>
    /// Runs the release.
    /// </summary>
    /// <param name="mode">Whether to stop after the local tag.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="ReleaseException">A step failed.</exception>
    public ReleaseResult Run(ReleaseMode mode)
    {
        ArgumentNullException.ThrowIfNull(options);
        git = Git.Open(options.Root, options.Runner, options.Identity);
        var root = git.Root;
        var artifacts = Path.GetFullPath(options.ArtifactDirectory);
        if (Inside(artifacts, root) || InsideRepository(artifacts, root))
        {
            throw new ReleaseException($"The artifact directory {artifacts} must be outside the repository.");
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

        Step(ReleaseStep.Guard, () => { });
        Step(ReleaseStep.Validate, () =>
        {
            foreach (var command in Config.Validation)
            {
                options.Progress($"Running {ProcessRunner.Display(command)}.");
                options.Runner.Check(command, root, Variables());
            }
        });

        string notes = $"Release {version}.";
        var commit = guard.ReleaseCommit;
        if (commit is null)
        {
            Step(ReleaseStep.Prepare, () => notes = Prepare(root, versionFile) ?? notes, editable: true);
            Step(ReleaseStep.Commit, () => commit = git.CommitAll($"Release {version}."));
        }
        else
        {
            notes = Notes(root) ?? notes;
            options.Progress($"Reusing the release commit {commit} of {tag}.");
        }

        Step(ReleaseStep.Pack, () =>
        {
            packages = new Packer(options.Runner).Pack(root, Config.Pack, version, Path.Combine(artifacts, "packages"));
            var report = new PackageConsumer(options.Runner).Verify(packages, options.ConsumerSources, Path.Combine(artifacts, "consumer"));
            options.Progress($"Packed {string.Join(", ", packages.All.Select(package => package.FileName))}.");
            if (report.Skipped.Count > 0)
            {
                options.Progress($"The consumer check skipped {string.Join(", ", report.Skipped)}, which are neither libraries nor tools.");
            }
        });

        Step(ReleaseStep.Tag, () =>
        {
            if (guard.ReleaseCommit is null)
            {
                git.Tag(tag, $"Release {version}.");
            }

            git.Bundle(Path.Combine(artifacts, "release.bundle"), guard.Branch, tag);
        });

        var outcomes = packages!.All.ToDictionary(package => package.Path, package => "pending");
        if (mode == ReleaseMode.Prepare)
        {
            return Result(tag, commit!, outcomes, null, VerificationStatus.Pending, 0);
        }

        Step(ReleaseStep.Publish, () => Publish(Path.Combine(artifacts, "published"), outcomes));
        Step(ReleaseStep.Push, () => Push(remote, guard.Branch, tag, commit!));
        if (options.GitHub is { } github && Config.GitHubRelease)
        {
            Step(ReleaseStep.Host, () =>
            {
                var result = github.Publish(tag, tag, notes, [.. packages.All.Select(package => package.Path)]);
                options.Progress($"{(result.Created ? "Created" : "Reconciled")} the GitHub Release {tag}.");
            });
        }

        string? developmentCommit = null;
        if (next is not null)
        {
            Step(ReleaseStep.Next, () => developmentCommit = Next(root, versionFile.RelativePath, remote, guard.Branch), editable: true);
        }

        var (status, attempts) = (VerificationStatus.Pending, 0);
        Step(ReleaseStep.Verify, () => (status, attempts) = Verify(Path.Combine(artifacts, "verified")));
        return Result(tag, commit!, outcomes, developmentCommit, status, attempts);
    }

    private (string Branch, ReleaseVersion Version, string? ReleaseCommit) Guard(string root, string remote, VersionFile versionFile)
    {
        var branch = options.DefaultBranch ?? Config.DefaultBranch ?? git.RemoteDefaultBranch(remote)
            ?? throw new ReleaseException($"Could not find the default branch of {remote}. Set \"default-branch\" in {NprConfig.FileName}.");
        if (git.CurrentBranch() != branch)
        {
            throw new ReleaseException($"Releases run on the default branch {branch}, not on {git.CurrentBranch() ?? "a detached HEAD"}.");
        }

        git.RequireClean();
        var head = git.Commit("HEAD")!;
        var remoteTip = git.RemoteBranch(remote, branch) ?? throw new ReleaseException($"{remote} has no branch {branch}.");
        git.Fetch(remote, branch);
        var released = options.Version ?? versionFile.Version;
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

        return (branch, released, localTag);
    }

    private string? Prepare(string root, VersionFile versionFile)
    {
        if (versionFile.Version != version)
        {
            File.WriteAllText(versionFile.Path, versionFile.WithVersion(version));
        }

        if (Config.ChangelogFor(root) is not { } changelog)
        {
            return null;
        }

        var release = changelog.Editor.Release(File.ReadAllText(changelog.Path), version, Config.ReleaseDate(options.Clock.GetUtcNow()));
        File.WriteAllText(changelog.Path, release.Source);
        return release.Notes;
    }

    private string? Notes(string root) => Config.ChangelogFor(root) is { } changelog
        ? changelog.Editor.Release(File.ReadAllText(changelog.Path), version, Config.ReleaseDate(options.Clock.GetUtcNow())).Notes
        : null;

    private void Publish(string downloads, Dictionary<string, string> outcomes)
    {
        string? key = null;
        foreach (var package in packages!.All.OrderBy(package => package.IsSymbols))
        {
            if (!package.IsSymbols && Published(package, downloads))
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
            if (outcome == PushOutcome.AlreadyExists && !package.IsSymbols && !Published(package, downloads))
            {
                throw new ReleaseException($"nuget.org already has {package.Id} {version}, but does not serve it yet. Run the release again once it does.");
            }

            outcomes[package.Path] = outcome == PushOutcome.Published ? "published" : "reused";
            options.Progress($"{(outcome == PushOutcome.Published ? "Published" : "Kept the existing")} {package.FileName}.");
        }
    }

    private bool Published(PackageFile package, string downloads)
    {
        if (!options.NuGet.Versions(package.Id).Contains(version.ToString()))
        {
            return false;
        }

        Directory.CreateDirectory(downloads);
        var path = Path.Combine(downloads, package.FileName);
        if (!options.NuGet.Download(package.Id, version.ToString(), path))
        {
            return false;
        }

        if (PackageFile.Read(path).ContentDigest != package.ContentDigest)
        {
            throw new ReleaseException($"nuget.org already has {package.Id} {version} with other contents. nuget.org never replaces a version, so release a new version instead.");
        }

        File.Delete(path);
        return true;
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
        if (Config.ChangelogFor(root) is { } changelog)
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

    private (VerificationStatus Status, int Attempts) Verify(string downloads)
    {
        var attempts = 0;
        foreach (var package in packages!.Packages)
        {
            var visible = false;
            for (var attempt = 1; attempt <= Config.VerificationAttempts && !visible; attempt++)
            {
                attempts++;
                visible = Published(package, downloads);
                if (!visible && attempt < Config.VerificationAttempts)
                {
                    options.Sleep(TimeSpan.FromSeconds(Config.VerificationDelaySeconds));
                }
            }

            if (!visible)
            {
                options.Progress($"nuget.org did not serve {package.Id} {version} after {Config.VerificationAttempts} attempts.");
                return (VerificationStatus.NotVisible, attempts);
            }
        }

        options.Progress($"nuget.org serves every package of {version} with the released contents.");
        return (VerificationStatus.Verified, attempts);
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
        new(version, tag, commit, [.. packages!.All.Select(package => new ReleasedPackage(package.Id, package.FileName, package.ContentDigest, outcomes[package.Path]))], developmentCommit is null ? null : next, developmentCommit, status, attempts);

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
