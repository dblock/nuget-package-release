using System.Text;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The Git operations a release needs, run with the <c>git</c> command line in one repository.
/// </summary>
public sealed partial class Git
{
    // The trailer of a release commit that is not pushed to the branch, with the "branch-updates" setting of the release.
    internal const string BranchUpdatesTrailer = "Branch-Updates";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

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
    /// Returns the files in the index, in the order of Git, without those that were deleted from the work tree. A submodule is one path. Files that a sparse checkout leaves out are listed.
    /// </summary>
    /// <returns>The paths, relative to the root, with forward slashes.</returns>
    internal IReadOnlyList<string> TrackedFiles()
    {
        var deleted = List("--deleted").ToHashSet(StringComparer.Ordinal);
        return [.. List("--cached").Distinct(StringComparer.Ordinal).Where(file => !deleted.Contains(file))];

        string[] List(string kind)
        {
            var command = Command(["ls-files", "-z", kind]);
            var result = runner.Run(command, Root, null, null, Utf8);
            return result.Succeeded ? result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : throw ProcessRunner.Failure(command, result);
        }
    }

    /// <summary>
    /// Returns the status codes and unquoted paths, empty when the work tree is clean. A rename or copy gives its new path.
    /// </summary>
    /// <returns>The two-letter status code and the path of each change.</returns>
    /// <param name="untracked">How to list untracked files: <c>normal</c> gives a new directory as one entry, <c>all</c> gives each file.</param>
    internal IReadOnlyList<(string Code, string Path)> StatusEntries(string untracked = "normal")
    {
        // The output is not trimmed, since a status code may start with a space.
        var command = Command(["status", "--porcelain", "-z", $"--untracked-files={untracked}"]);
        var result = runner.Run(command, Root);
        var fields = result.Succeeded ? result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : throw ProcessRunner.Failure(command, result);
        var entries = new List<(string Code, string Path)>();
        for (var index = 0; index < fields.Length; index++)
        {
            var code = fields[index][..2];
            entries.Add((code, fields[index][3..]));

            // With -z, a rename or copy is followed by its original path.
            if (code[0] is 'R' or 'C')
            {
                index++;
            }
        }

        return entries;
    }

    /// <summary>
    /// The state and contents of every changed or untracked file, to tell whether something changed a file that was already changed.
    /// </summary>
    internal Dictionary<string, string> Snapshot() =>
        // A file removed from the index and still in the work tree has two entries.
        StatusEntries("all").GroupBy(entry => entry.Path, StringComparer.Ordinal)
            .ToDictionary(path => path.Key, path => $"{string.Join(',', path.Select(entry => entry.Code))} {Contents(Path.Combine(Root, path.Key))}", StringComparer.Ordinal);

    /// <summary>
    /// The paths that differ from HEAD, with both paths of a rename, and the untracked paths.
    /// </summary>
    internal IReadOnlyList<string> ChangedPaths() =>
        [.. Run("diff", "--name-only", "-z", "--no-renames", "HEAD", "--").Split('\0', StringSplitOptions.RemoveEmptyEntries),
            .. StatusEntries().Where(entry => entry.Code == "??").Select(entry => entry.Path)];

    /// <summary>
    /// Puts the files that HEAD has back as HEAD has them, staged or not, and unstages the others, which stay in the work tree.
    /// </summary>
    internal void Restore(IReadOnlyList<string> paths)
    {
        // In batches, since a command line has a length limit on Windows.
        foreach (var batch in paths.Chunk(50))
        {
            Run(["--literal-pathspecs", "reset", "--quiet", "HEAD", "--", .. batch]);
            var tracked = Run(["--literal-pathspecs", "ls-tree", "-r", "-z", "--name-only", "HEAD", "--", .. batch]).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (tracked.Length > 0)
            {
                Run(["--literal-pathspecs", "checkout", "--quiet", "HEAD", "--", .. tracked]);
            }
        }
    }

    private static string Contents(string path)
    {
        if (new FileInfo(path).LinkTarget is { } target)
        {
            return target;
        }

        if (!File.Exists(path))
        {
            return string.Empty;
        }

        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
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
    /// The commit and the branch of HEAD. The branch is null when HEAD is detached.
    /// </summary>
    internal (string? Commit, string? Branch) Head() => (Commit("HEAD"), CurrentBranch());

    internal string Subject(string revision) => Run("log", "-1", "--format=%s", "--end-of-options", revision).Trim();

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

    // A release pushes its commit to a branch, unlike a channel build, which pushes only its tag.
    internal bool IsOnBranch(string commit) => Run("for-each-ref", "--contains", commit, "--format=%(refname)", "refs/heads", "refs/remotes").Length > 0;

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

    // The text of a file in a commit, or null when the commit has no such file.
    internal string? Contents(string commit, string path)
    {
        var result = Raw("cat-file", "blob", $"{commit}:{path}");
        return result.Succeeded ? result.Output : null;
    }

    // Moves the current branch to a commit, and refuses to overwrite a changed file.
    internal void Advance(string commit) => Run("reset", "--quiet", "--keep", commit, "--");

    /// <summary>
    /// Creates an annotated tag at HEAD, with the message exactly as given.
    /// </summary>
    /// <param name="tag">The tag name.</param>
    /// <param name="message">The tag message.</param>
    public void Tag(string tag, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // A file keeps long messages off the command line, and its UTF-8 bytes do not depend on the platform.
        var file = Path.Combine(Path.GetTempPath(), $"npr-tag-{Guid.NewGuid():N}.txt");
        File.WriteAllBytes(file, Utf8.GetBytes(message));
        try
        {
            Run("tag", "--annotate", "--cleanup=verbatim", "--file", file, "--end-of-options", tag, "HEAD");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// The message of an annotated tag, without a signature, or null for a lightweight or missing tag.
    /// </summary>
    /// <param name="tag">The tag name.</param>
    /// <returns>The message.</returns>
    public string? TagMessage(string tag)
    {
        var result = runner.Run(Command(["cat-file", "tag", $"refs/tags/{tag}"]), Root, null, null, Utf8);
        if (!result.Succeeded)
        {
            return null;
        }

        // Git ends the headers with an empty line, even before an empty message. Like Git, the last signature header starts the signature.
        var message = result.Output[(result.Output.IndexOf("\n\n", StringComparison.Ordinal) + 2)..];
        var signature = SignaturePattern().Match(message);
        return signature.Success ? message[..signature.Index] : message;
    }

    // The commit that places a release in the history of its branch. The release commit of a release that pushed only its tag says so in a trailer, and its parent is the source commit.
    internal string SourceOf(string commit) => Origin(commit).Source;

    // A tag without a release commit can be on the release commit of another version, which its branch has.
    internal string SourceOf(string commit, ReleaseVersion released) => Subject(commit) == $"Release {released}." ? SourceOf(commit) : commit;

    // The source commit of a release, and how the release updates the branch.
    internal (string Source, BranchUpdates Updates) Origin(string commit)
    {
        var fields = Run("log", "-1", $"--format=%s%x00%(trailers:key={BranchUpdatesTrailer},valueonly)", "--end-of-options", commit).Split('\0');
        BranchUpdates? updates = fields[1].Trim() switch
        {
            "pull-request" => BranchUpdates.PullRequest,
            "none" => BranchUpdates.None,
            _ => null,
        };
        return updates is { } setting
            && fields[0].StartsWith("Release ", StringComparison.Ordinal) && fields[0].EndsWith('.') && ReleaseVersion.TryParse(fields[0]["Release ".Length..^1]) is not null
            && Commit($"{commit}^") is { } parent
                ? (parent, setting)
                : (commit, BranchUpdates.Push);
    }

    // Whether a release belongs to the history of a commit. A channel prerelease does not, because its commit has no trailer and is on no branch.
    internal bool Belongs(ReleaseTag release, string history) => IsAncestor(SourceOf(release.Commit, release.Version), history);

    // The release tags of this checkout and of the remote, highest first. It fetches the commits of the others, but creates no tag.
    // A tag that is not on a commit is no release. A plain fetch leaves out the tag of a release that pushed only its tag, because no branch has its commit.
    internal IReadOnlyList<ReleaseTag> ReleaseTags(string? remote, Func<ReleaseVersion, bool> select)
    {
        List<ReleaseTag> Select(IEnumerable<(string Name, string Commit)> tags) =>
            [.. tags.Select(tag => (tag.Name, Version: ReleaseVersion.TryParse(tag.Name[1..]), tag.Commit)).Where(tag => tag.Version is not null && select(tag.Version)).Select(tag => new ReleaseTag(tag.Name, tag.Version!, tag.Commit))];

        // The peeled object of an annotated tag comes last.
        var releases = Select(Run("for-each-ref", "--format=%(refname:strip=2) %(objecttype) %(objectname) %(*objecttype) %(*objectname)", "refs/tags/v*")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(parts => parts[^2] == "commit")
            .Select(parts => (parts[0], parts[^1])));
        if (remote is not null)
        {
            var others = Select(RemoteTags(remote, "v*").Select(tag => (tag.Key, tag.Value))).Except(releases).ToList();

            // Batches keep each git command below the argument limit of Windows.
            foreach (var batch in others.Chunk(50))
            {
                try
                {
                    FetchTagCommits(remote, batch.Select(tag => tag.Name));
                }
                catch (ReleaseException) when (batch.Any(tag => RemoteTag(remote, tag.Name) != tag.Commit))
                {
                    // The retention of a channel deleted a tag since they were listed.
                    return ReleaseTags(remote, select);
                }
            }

            releases.AddRange(others.Where(tag => Commit(tag.Commit) is not null));
        }

        return [.. releases.OrderByDescending(tag => tag.Version)];
    }

    // The highest stable release that belongs to the history of a commit.
    internal ReleaseTag? LatestRelease(string? remote, string commit, Func<ReleaseTag, bool>? except = null) =>
        ReleaseTags(remote, version => !version.IsPrerelease).FirstOrDefault(release => except?.Invoke(release) != true && Belongs(release, commit));

    /// <summary>
    /// The highest stable release tag in this checkout, such as <c>v1.2.3</c>, that belongs to the history of a commit: the history has the tagged commit, or the source commit of a release that pushed only its tag.
    /// </summary>
    /// <param name="commit">The commit.</param>
    /// <returns>The tag, or null when there is none.</returns>
    public string? LatestReleaseTag(string commit) => LatestRelease(null, commit)?.Name;

    /// <summary>
    /// The full messages of the commits after a base, oldest first, including merges.
    /// </summary>
    /// <param name="since">The base commit, or null for all history.</param>
    /// <param name="commit">The last commit.</param>
    /// <returns>The commits.</returns>
    /// <exception cref="ReleaseException">The clone is shallow, so the history is incomplete.</exception>
    public IReadOnlyList<CommitMessage> CommitsSince(string? since, string commit)
    {
        RequireFullHistory();
        var range = since is null ? commit : $"{since}..{commit}";

        // A message cannot hold a NUL, so NULs separate the IDs and the messages. Topological order keeps a revert after the commit it reverts.
        var fields = Run("log", "--reverse", "--topo-order", "--format=%H%x00%B%x00", range, "--").Split('\0');
        var commits = new List<CommitMessage>();
        for (var index = 0; index + 1 < fields.Length; index += 2)
        {
            commits.Add(new CommitMessage(fields[index].Trim(), fields[index + 1].TrimEnd()));
        }

        return commits;
    }

    /// <summary>
    /// Fails when the clone is shallow, so that its history and tags are incomplete.
    /// </summary>
    /// <exception cref="ReleaseException">The clone is shallow.</exception>
    public void RequireFullHistory()
    {
        if (Run("rev-parse", "--is-shallow-repository").Trim() == "true")
        {
            throw new ReleaseException("The clone is shallow, so its commits and tags are incomplete. Fetch the full history, with fetch-depth: 0 in actions/checkout.");
        }
    }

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
    /// Writes a bundle with only a tag, for a channel prerelease, whose release commit is on no branch.
    /// </summary>
    /// <param name="path">The bundle path.</param>
    /// <param name="tag">The tag.</param>
    public void Bundle(string path, string tag) => Run("bundle", "create", "--quiet", path, $"refs/tags/{tag}");

    /// <summary>
    /// The tags of a remote that match a glob, such as <c>v*</c>, with the commits they point to.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="pattern">The glob, matched against the tag name.</param>
    /// <returns>The commit of each tag.</returns>
    public IReadOnlyDictionary<string, string> RemoteTags(string remote, string pattern)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parts in Run("ls-remote", "--tags", "--end-of-options", remote, $"refs/tags/{pattern}").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t')))
        {
            // An annotated tag is listed twice, and its peeled line names the commit.
            var name = parts[1]["refs/tags/".Length..];
            if (name.EndsWith("^{}", StringComparison.Ordinal))
            {
                tags[name[..^3]] = parts[0];
            }
            else
            {
                tags.TryAdd(name, parts[0]);
            }
        }

        return tags;
    }

    // The commit and the object of each remote tag. An annotated tag's object is not its commit, and a lease needs the object.
    internal IReadOnlyDictionary<string, (string Commit, string Object)> RemoteTagObjects(string remote, string pattern)
    {
        var tags = new Dictionary<string, (string Commit, string Object)>(StringComparer.Ordinal);
        foreach (var parts in Run("ls-remote", "--tags", "--end-of-options", remote, $"refs/tags/{pattern}").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t')))
        {
            var name = parts[1]["refs/tags/".Length..];
            var peeled = name.EndsWith("^{}", StringComparison.Ordinal);
            name = peeled ? name[..^3] : name;
            var found = tags.TryGetValue(name, out var tag);
            tags[name] = peeled ? (parts[0], found ? tag.Object : parts[0]) : (found ? tag.Commit : parts[0], parts[0]);
        }

        return tags;
    }

    // Creates a branch at a commit. The lease of a missing branch refuses to move one that appeared meanwhile.
    internal void PushNewBranch(string remote, string branch, string commit) =>
        Push(remote, $"--force-with-lease=refs/heads/{branch}:", "--end-of-options", remote, $"{commit}:refs/heads/{branch}");

    // Whether two commits make the same change to the same parent with the same message.
    internal bool SameChange(string first, string second)
    {
        string Change(string commit) => Run("log", "-1", "--format=%T %P%n%B", "--end-of-options", commit);
        return Change(first) == Change(second);
    }

    // Whether a file differs between two commits.
    internal bool Differs(string first, string second, string path) =>
        Run("--literal-pathspecs", "diff", "--name-only", "--no-renames", first, second, "--", path).Length > 0;

    // Points lightweight tags at a commit in one atomic push. Each tag moves only while it is still the given object, or still missing.
    internal void PushFloatingTags(string remote, string commit, IReadOnlyList<(string Name, string? Object)> tags) =>
        Push(remote, ["--atomic", .. tags.Select(tag => $"--force-with-lease=refs/tags/{tag.Name}:{tag.Object}"), "--end-of-options", remote, .. tags.Select(tag => $"{commit}:refs/tags/{tag.Name}")]);

    // The path from the repository root of a file that is relative to a directory inside it.
    internal string RepositoryPathOf(string directory, string relative)
    {
        string[] command = ["git", "rev-parse", "--show-prefix"];
        var result = runner.Run(command, directory);
        if (!result.Succeeded)
        {
            throw ProcessRunner.Failure(command, result);
        }

        var full = Path.GetFullPath(directory);
        return result.Output.Trim() + Path.GetRelativePath(full, Path.GetFullPath(Path.Combine(full, relative))).Replace('\\', '/');
    }

    // The text of a file at a commit, or null when the commit has no such file.
    internal string? FileAt(string commit, string path)
    {
        var result = runner.Run(Command(["cat-file", "blob", $"{commit}:{path}"]), Root, null, null, Utf8);
        return result.Succeeded ? result.Output : null;
    }

    /// <summary>
    /// Fetches the commits of remote tags without creating or changing local tags.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="tags">The tags.</param>
    public void FetchTagCommits(string remote, IEnumerable<string> tags)
    {
        var references = tags.Select(tag => $"refs/tags/{tag}").ToList();
        if (references.Count > 0)
        {
            Run(["fetch", "--quiet", "--no-tags", "--no-write-fetch-head", "--end-of-options", remote, .. references]);
        }
    }

    /// <summary>
    /// The first parent of each commit, in one <c>git</c> call. A commit without a parent is left out.
    /// </summary>
    /// <param name="commits">The commits, which must exist locally.</param>
    /// <returns>The first parent of each commit.</returns>
    public IReadOnlyDictionary<string, string> Parents(IEnumerable<string> commits) =>
        Describe(commits, []).Where(commit => commit.Value.Parent is not null).ToDictionary(commit => commit.Key, commit => commit.Value.Parent!, StringComparer.Ordinal);

    // The source commit of each remote tag of a channel build, and whether the build has a release commit, whose parent is the source. It fetches only the commits that the checkout does not have, but creates no tag.
    internal IReadOnlyDictionary<string, (string Source, bool Committed)> TagSources(string remote, IEnumerable<(string Tag, string Commit)> tags)
    {
        var sources = new Dictionary<string, (string Source, bool Committed)>(StringComparer.Ordinal);

        // Batches keep each git command below the argument limit of Windows, since tags accumulate with every build.
        foreach (var batch in tags.Chunk(50))
        {
            var found = Describe(batch.Select(tag => tag.Commit), ["--ignore-missing"]);
            var missing = batch.Where(tag => !found.ContainsKey(tag.Commit)).ToList();
            try
            {
                FetchTagCommits(remote, missing.Select(tag => tag.Tag));
            }
            catch (ReleaseException) when (missing.Any(tag => RemoteTag(remote, tag.Tag) != tag.Commit))
            {
                // The retention of a channel deleted a tag since they were listed.
                var current = RemoteTags(remote, "v*");
                missing = [.. missing.Where(tag => current.GetValueOrDefault(tag.Tag) == tag.Commit)];
                FetchTagCommits(remote, missing.Select(tag => tag.Tag));
            }

            var commits = found.Concat(Describe(missing.Select(tag => tag.Commit), [])).ToDictionary(StringComparer.Ordinal);
            foreach (var (tag, commit) in batch)
            {
                if (!commits.TryGetValue(commit, out var described))
                {
                    continue;
                }

                if (described.Subject != $"Release {tag[1..]}.")
                {
                    sources[tag] = (commit, false);
                }
                else if (described.Parent is { } parent)
                {
                    sources[tag] = (parent, true);
                }
            }
        }

        return sources;
    }

    private Dictionary<string, (string? Parent, string Subject)> Describe(IEnumerable<string> commits, IReadOnlyList<string> arguments)
    {
        var list = commits.Distinct(StringComparer.Ordinal).ToList();
        return list.Count == 0
            ? []
            // A partial clone would otherwise fetch each missing commit on its own.
            : runner.Check(Command(["rev-list", "--no-walk=unsorted", "--format=%H%x00%P%x00%s", .. arguments, .. list, "--"]), Root, arguments.Count == 0 ? null : new Dictionary<string, string?> { ["GIT_NO_LAZY_FETCH"] = "1" })
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('\0', 3))
                // Git writes a line with the ID before each formatted one.
                .Where(fields => fields.Length == 3)
                .ToDictionary(fields => fields[0], fields => (fields[1].Length == 0 ? null : fields[1].Split(' ')[0], fields[2]), StringComparer.Ordinal);
    }

    /// <summary>
    /// Fetches one tag from a remote as a local tag.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="tag">The tag.</param>
    public void FetchTag(string remote, string tag) => Run("fetch", "--quiet", "--no-tags", "--no-write-fetch-head", "--end-of-options", remote, $"refs/tags/{tag}:refs/tags/{tag}");

    /// <summary>
    /// The local tags that point to a commit and match a glob.
    /// </summary>
    /// <param name="commit">The commit.</param>
    /// <param name="pattern">The glob, such as <c>v*</c>.</param>
    /// <returns>The tag names.</returns>
    public IReadOnlyList<string> TagsAt(string commit, string pattern) =>
        [.. Run("tag", "--list", "--points-at", commit, "--end-of-options", pattern).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>
    /// Detaches HEAD at a commit, or at the current commit, keeping the changes in the work tree. Later commits then move no branch.
    /// </summary>
    /// <param name="commit">The commit, or null for HEAD.</param>
    public void Detach(string? commit = null) => Run(commit is null ? ["checkout", "--quiet", "--detach"] : ["checkout", "--quiet", "--detach", commit, "--"]);

    /// <summary>
    /// Pushes a tag, which the remote rejects when it already has the tag.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="tag">The tag.</param>
    /// <exception cref="ReleaseException">The remote rejected the push.</exception>
    public void PushTag(string remote, string tag) => Push(remote, "--end-of-options", remote, $"refs/tags/{tag}:refs/tags/{tag}");

    /// <summary>
    /// Deletes a tag from a remote. Only the retention of a channel deletes tags.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="tag">The tag.</param>
    /// <exception cref="ReleaseException">The remote rejected the push.</exception>
    public void DeleteRemoteTag(string remote, string tag) => Push(remote, "--end-of-options", remote, $":refs/tags/{tag}");

    /// <summary>
    /// Asks the remote whether it would accept HEAD as a new tag, without sending anything.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="tag">The tag.</param>
    /// <exception cref="ReleaseException">The remote would reject the push, or does not let this checkout push.</exception>
    public void PushTagDryRun(string remote, string tag)
    {
        var command = Command(["push", "--dry-run", "--porcelain", "--end-of-options", remote, $"HEAD:refs/tags/{tag}"]);
        var result = runner.Run(command, Root);
        if (!result.Succeeded)
        {
            throw new ReleaseException($"{remote} would reject pushing {tag}. The release pushes its tag, which takes push access, such as the contents: write permission in GitHub Actions.\n{string.Join("\n", new[] { result.Error.Trim(), result.Output.Trim() }.Where(text => text.Length > 0))}");
        }
    }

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

    /// <summary>
    /// The hash algorithm of the repository's objects, <c>sha1</c> or <c>sha256</c>.
    /// </summary>
    /// <returns>The object format.</returns>
    public string ObjectFormat() => Run("rev-parse", "--show-object-format").Trim();

    /// <summary>
    /// The object IDs of every file in a commit, in all directories.
    /// </summary>
    /// <param name="commit">The commit.</param>
    /// <returns>The blob IDs.</returns>
    public HashSet<string> BlobIds(string commit) =>
        [.. Run("ls-tree", "-r", "--full-tree", "-z", "--end-of-options", commit).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t')[0].Split(' '))
            .Where(fields => fields[1] == "blob")
            .Select(fields => fields[2])];

    /// <summary>
    /// Asks the remote whether it would accept HEAD as the branch and the tag, together, without sending anything.
    /// </summary>
    /// <param name="remote">The remote.</param>
    /// <param name="branch">The branch.</param>
    /// <param name="tag">The tag.</param>
    /// <exception cref="ReleaseException">The remote would reject the push, or does not let this checkout push.</exception>
    public void PushDryRun(string remote, string branch, string tag) => PushDryRun(remote, branch, "HEAD", tag);

    // A rerun has its tag on the remote already, so it asks only about the branch.
    internal void PushDryRun(string remote, string branch, string source, string? tag)
    {
        string[] references = tag is null ? [$"{source}:refs/heads/{branch}"] : [$"{source}:refs/heads/{branch}", $"{source}:refs/tags/{tag}"];
        var command = Command(["push", "--dry-run", "--porcelain", "--atomic", "--end-of-options", remote, .. references]);
        var result = runner.Run(command, Root);
        if (!result.Succeeded)
        {
            throw new ReleaseException($"{remote} would reject pushing {branch}{(tag is null ? string.Empty : $" and {tag}")}. The release needs to push {(tag is null ? "it" : "both")}, which takes push access, such as the contents: write permission in GitHub Actions.\n{string.Join("\n", new[] { result.Error.Trim(), result.Output.Trim() }.Where(text => text.Length > 0))}");
        }
    }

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

    [GeneratedRegex("^-----BEGIN (?:PGP SIGNATURE|PGP MESSAGE|SSH SIGNATURE|SIGNED MESSAGE)-----$", RegexOptions.Multiline | RegexOptions.RightToLeft | RegexOptions.CultureInvariant)]
    private static partial Regex SignaturePattern();
}

/// <summary>
/// A release tag, its version, and the commit it points to.
/// </summary>
internal sealed record ReleaseTag(string Name, ReleaseVersion Version, string Commit);
