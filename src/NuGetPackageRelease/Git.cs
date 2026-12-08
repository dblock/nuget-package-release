namespace NuGetPackageRelease;

/// <summary>
/// The Git operations a release needs, run with the <c>git</c> command line in one repository.
/// </summary>
public sealed class Git
{
    private readonly ProcessRunner runner;
    private readonly IReadOnlyList<string> identity;

    private Git(string root, ProcessRunner runner, IReadOnlyList<string> identity)
    {
        Root = root;
        this.runner = runner;
        this.identity = identity;
    }

    /// <summary>
    /// The identity GitHub Actions uses for commits and tags.
    /// </summary>
    public static (string Name, string Email) ActionsIdentity { get; } = ("github-actions[bot]", "41898282+github-actions[bot]@users.noreply.github.com");

    /// <summary>
    /// The repository root.
    /// </summary>
    public string Root { get; }

    /// <summary>
    /// Opens the repository that contains a directory.
    /// </summary>
    /// <param name="directory">A directory inside the repository.</param>
    /// <param name="runner">The process runner, or null for the default.</param>
    /// <param name="identity">The commit and tag identity, or null to use Git's configuration.</param>
    /// <returns>The repository.</returns>
    /// <exception cref="ReleaseException">The directory is not inside a Git work tree.</exception>
    public static Git Open(string directory, ProcessRunner? runner = null, (string Name, string Email)? identity = null)
    {
        runner ??= new ProcessRunner();
        runner = new ProcessRunner(new Dictionary<string, string?>(runner.Environment) { ["GIT_TERMINAL_PROMPT"] = "0" });
        var result = runner.Run(["git", "rev-parse", "--show-toplevel"], directory);
        if (!result.Succeeded)
        {
            throw new ReleaseException($"{directory} is not inside a Git repository.");
        }

        var root = Path.GetFullPath(result.Output.Trim());
        IReadOnlyList<string> config = identity is { } value ? ["-c", $"user.name={value.Name}", "-c", $"user.email={value.Email}"] : [];
        return new Git(root, runner, config);
    }

    /// <summary>
    /// Returns the porcelain status lines, empty when the work tree is clean.
    /// </summary>
    /// <returns>The changed and untracked paths.</returns>
    public IReadOnlyList<string> Status()
    {
        var command = Command(["status", "--porcelain", "--untracked-files=normal"]);
        var result = runner.Run(command, Root);
        return result.Succeeded
            ? [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r'))]
            : throw ProcessRunner.Failure(command, result);
    }

    /// <summary>
    /// Fails unless the work tree has no changes or untracked files.
    /// </summary>
    /// <exception cref="ReleaseException">The work tree is dirty.</exception>
    public void RequireClean()
    {
        var status = Status();
        if (status.Count > 0)
        {
            throw new ReleaseException($"The work tree has uncommitted changes. Commit or remove them before releasing:\n{string.Join("\n", status)}");
        }
    }

    /// <summary>
    /// The checked-out branch, or null when HEAD is detached.
    /// </summary>
    /// <returns>The branch name.</returns>
    public string? CurrentBranch()
    {
        var result = Raw("symbolic-ref", "--short", "-q", "HEAD");
        return result.Succeeded ? result.Output.Trim() : null;
    }

    /// <summary>
    /// Resolves a revision to a full commit ID.
    /// </summary>
    /// <param name="revision">The revision.</param>
    /// <returns>The commit ID, or null when it does not exist.</returns>
    public string? Commit(string revision)
    {
        var result = Raw("rev-parse", "--verify", "--quiet", "--end-of-options", $"{revision}^{{commit}}");
        return result.Succeeded ? result.Output.Trim() : null;
    }

    /// <summary>
    /// The commit time of a revision, in seconds since the Unix epoch.
    /// </summary>
    /// <param name="revision">The revision.</param>
    /// <returns>The commit time.</returns>
    public long CommitTime(string revision) => long.Parse(Run("log", "-1", "--format=%ct", "--end-of-options", revision), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether one commit is an ancestor of, or the same as, another.
    /// </summary>
    /// <param name="ancestor">The possible ancestor.</param>
    /// <param name="descendant">The possible descendant.</param>
    /// <returns>True when <paramref name="ancestor"/> is reachable from <paramref name="descendant"/>.</returns>
    public bool IsAncestor(string ancestor, string descendant) => Raw("merge-base", "--is-ancestor", ancestor, descendant).Succeeded;

    /// <summary>
    /// The commit a remote branch points to, or null when it does not exist.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="branch">The branch.</param>
    /// <returns>The commit ID.</returns>
    public string? RemoteBranch(string remote, string branch) => RemoteRef(remote, $"refs/heads/{branch}");

    /// <summary>
    /// The commit a remote tag points to, or null when it does not exist.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="tag">The tag.</param>
    /// <returns>The commit ID.</returns>
    public string? RemoteTag(string remote, string tag) => RemoteRef(remote, $"refs/tags/{tag}");

    /// <summary>
    /// The branch a remote's HEAD points to, or null when it does not advertise one.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <returns>The default branch.</returns>
    public string? RemoteDefaultBranch(string remote)
    {
        foreach (var line in Run("ls-remote", "--symref", "--end-of-options", remote, "HEAD").Split('\n'))
        {
            var parts = line.Split('\t');
            if (parts is [var reference, "HEAD"] && reference.StartsWith("ref: refs/heads/", StringComparison.Ordinal))
            {
                return reference["ref: refs/heads/".Length..];
            }
        }

        return null;
    }

    /// <summary>
    /// Fetches a branch from a remote.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="branch">The branch.</param>
    public void Fetch(string remote, string branch) => Run("fetch", "--quiet", "--no-tags", "--end-of-options", remote, $"refs/heads/{branch}");

    /// <summary>
    /// Stages files and commits them.
    /// </summary>
    /// <param name="message">The commit message.</param>
    /// <param name="paths">Paths relative to the root.</param>
    /// <returns>The new commit ID.</returns>
    public string CommitFiles(string message, IEnumerable<string> paths)
    {
        Run([.. new[] { "add", "--" }.Concat(paths)]);
        Run("commit", "--quiet", "--no-verify", "-m", message);
        return Commit("HEAD")!;
    }

    /// <summary>
    /// Stages every change in the work tree and commits, even when nothing changed.
    /// </summary>
    /// <param name="message">The commit message.</param>
    /// <returns>The new commit ID.</returns>
    public string CommitAll(string message)
    {
        Run("add", "--all");
        Run("commit", "--quiet", "--no-verify", "--allow-empty", "-m", message);
        return Commit("HEAD")!;
    }

    /// <summary>
    /// Creates an annotated tag at HEAD.
    /// </summary>
    /// <param name="tag">The tag name.</param>
    /// <param name="message">The tag message.</param>
    public void Tag(string tag, string message) => Run("tag", "--annotate", "--message", message, "--end-of-options", tag, "HEAD");

    /// <summary>
    /// The commit a local tag points to, or null when it does not exist.
    /// </summary>
    /// <param name="tag">The tag name.</param>
    /// <returns>The commit ID.</returns>
    public string? LocalTag(string tag) => Commit($"refs/tags/{tag}");

    /// <summary>
    /// Writes a bundle with a branch and a tag, for recovery if a later step fails.
    /// </summary>
    /// <param name="path">The bundle path.</param>
    /// <param name="branch">The branch.</param>
    /// <param name="tag">The tag.</param>
    public void Bundle(string path, string branch, string tag) => Run("bundle", "create", "--quiet", path, $"refs/heads/{branch}", $"refs/tags/{tag}");

    /// <summary>
    /// Pushes a branch and a tag together, so that either both or neither move.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="branch">The branch.</param>
    /// <param name="tag">The tag.</param>
    /// <exception cref="ReleaseException">The remote rejected the push, for example because the branch moved.</exception>
    public void PushAtomic(string remote, string branch, string tag) =>
        Push(remote, "--atomic", "--end-of-options", remote, $"refs/heads/{branch}:refs/heads/{branch}", $"refs/tags/{tag}:refs/tags/{tag}");

    /// <summary>
    /// Pushes a branch.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="branch">The branch.</param>
    /// <exception cref="ReleaseException">The remote rejected the push.</exception>
    public void Push(string remote, string branch) => Push(remote, "--end-of-options", remote, $"refs/heads/{branch}:refs/heads/{branch}");

    private void Push(string remote, params string[] arguments)
    {
        var command = Command(["push", "--porcelain", .. arguments]);
        var result = runner.Run(command, Root);
        if (!result.Succeeded)
        {
            throw new ReleaseException($"Pushing to {remote} was rejected, and the remote did not change.\n{string.Join("\n", new[] { result.Error.Trim(), result.Output.Trim() }.Where(text => text.Length > 0))}");
        }
    }

    private string? RemoteRef(string remote, string reference)
    {
        var lines = Run("ls-remote", "--end-of-options", remote, reference, $"{reference}^{{}}").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t')).ToList();
        return (lines.FirstOrDefault(parts => parts[1] == $"{reference}^{{}}") ?? lines.FirstOrDefault(parts => parts[1] == reference))?[0];
    }

    private string Run(params string[] arguments) => runner.Check(Command(arguments), Root);

    private ProcessResult Raw(params string[] arguments) => runner.Run(Command(arguments), Root);

    private List<string> Command(IEnumerable<string> arguments) => ["git", .. identity, .. arguments];
}
