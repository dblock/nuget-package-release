using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

internal enum PullRequestState
{
    Open,
    Merged,
    Closed,
}

internal sealed record PullRequest(string Url, PullRequestState State, string Base, string? MergeCommit);

/// <summary>
/// The pull requests that bring releases to one branch of a repository.
/// </summary>
internal sealed partial class ReleasePullRequests(GitHubClient github, Git git, string remote, string branch, Func<ReleaseTag, bool> isBuild)
{
    // The branch cannot take the release, so the way out needs neither the permission nor the repository setting.
    internal const string TagOnlyAdvice = "A release with \"branch-updates\" set to \"none\" pushes only its tag, and needs neither this setting nor pull-requests: write.";

    private const string AllowPullRequests = "Turn on \"Allow GitHub Actions to create and approve pull requests\" in Settings > Actions > General.";

    internal static string BranchOf(ReleaseVersion version) => $"release/v{version}";

    // The newest pull request of a release, also when a maintainer changed its base.
    public PullRequest? Of(ReleaseVersion version) => github.PullRequests(BranchOf(version)).FirstOrDefault();

    // The branch has the old version and changelog until the pull request of its last release is merged.
    public void RequireMerged(string tip)
    {
        if (LastOutside(tip) is not { } last)
        {
            return;
        }

        var name = BranchOf(last.Version);
        var all = github.PullRequests(name);
        if (all.Any(pull => pull.State == PullRequestState.Merged && (pull.Base == branch || IsIn(pull.MergeCommit, tip))))
        {
            return;
        }

        var found = all.Where(pull => pull.Base == branch).ToList();
        if (found.Count == 0 && all.Count > 0)
        {
            var other = all[0];
            throw new ReleaseException($"The pull request of the last release {last.Version} does not go to {branch}: {other.Url}. {(other.State == PullRequestState.Open ? $"Change its base to {branch} and merge it, or merge" : "Merge")} the tag {last.Name} into {branch}, before the next release.");
        }

        throw new ReleaseException(found.Count == 0
            ? $"The last release {last.Version} has no pull request from {name} into {branch}. Release again with the version {last.Version} to open it, and merge it before the next release."
            : found.FirstOrDefault(pull => pull.State == PullRequestState.Open) is { } open
                ? $"The pull request of the last release {last.Version} is still open: {open.Url}. Merge it before the next release."
                : $"The pull request of the last release {last.Version} was closed without merging: {found[0].Url}. Reopen and merge it, or merge the tag {last.Name} into {branch}, before the next release.");
    }

    // The branch can have a new name since the merge, or start from the branch that has the merge.
    private bool IsIn(string? commit, string tip) => commit is not null && git.Commit(commit) is not null && git.IsAncestor(commit, tip);

    // A channel build takes its version from the branch, which is about to change.
    public void RequireNoneOpen(string tip)
    {
        if (LastOutside(tip) is { } last && github.PullRequests(BranchOf(last.Version)).FirstOrDefault(pull => pull.Base == branch && pull.State == PullRequestState.Open) is { } open)
        {
            throw new ReleaseException($"The pull request of the last release {last.Version} is still open: {open.Url}. Merge it before the next channel prerelease.");
        }
    }

    // A branch that is left from something else would stop the release after its publication.
    public void RequireBranchFree(ReleaseVersion version)
    {
        if (git.RemoteBranch(remote, BranchOf(version)) is not null)
        {
            throw new ReleaseException($"The branch {BranchOf(version)} exists on {remote}, but {version} is not released. Delete the branch before the release.");
        }

        if (git.RemoteBranch(remote, "release") is not null)
        {
            throw new ReleaseException($"The branch release on {remote} leaves no room for the branch {BranchOf(version)} of the release pull request. Rename or delete it.");
        }
    }

    // The commit for the next version of an earlier run, when it has the same changes as the one that this run made.
    public string Reuse(ReleaseVersion version, string commit)
    {
        if (git.RemoteBranch(remote, BranchOf(version)) is not { } tip || tip == commit)
        {
            return commit;
        }

        git.Fetch(remote, BranchOf(version));
        return git.SameChange(tip, commit) ? tip : throw Unexpected(version);
    }

    public PullRequest Open(ReleaseVersion version, string commit, string body)
    {
        var name = BranchOf(version);
        if (git.RemoteBranch(remote, name) is not { } tip)
        {
            git.PushNewBranch(remote, name, commit);
        }
        else if (tip != commit)
        {
            throw Unexpected(version);
        }

        return github.CreatePullRequest($"Release {version}", body, name, branch);
    }

    // The checks of a preflight, which only reads. Each result is a check that passed, or a warning.
    internal IEnumerable<Func<string>> Preflight(ReleaseVersion version, bool released)
    {
        var name = BranchOf(version);
        yield return () =>
        {
            if (!released)
            {
                RequireBranchFree(version);
            }
            else if (git.RemoteBranch(remote, name) is not null)
            {
                return $"{remote} already has {name}, for the pull request of the release.";
            }

            git.PushDryRun(remote, name, "HEAD", null);
            return $"{remote} would accept pushing {name}, for the pull request of the release.";
        };
        yield return () => GitHubRules.CheckNewBranch(github, name) is { Count: > 0 } blockers
            ? throw new ReleaseException(string.Join("\n", blockers))
            : $"No ruleset of {github.Repository} blocks creating {name}.";
        yield return () => github.ActionsMayCreatePullRequests() switch
        {
            true => "GitHub Actions may create pull requests.",
            false => throw new ReleaseException($"GitHub Actions may not create pull requests in {github.Repository}. {AllowPullRequests} {TagOnlyAdvice}"),
            null => $"The token cannot read whether GitHub Actions may create pull requests, and the release needs it after publication. {AllowPullRequests} {TagOnlyAdvice}",
        };
    }

    // What to change when GitHub refuses to open the pull request.
    internal static string? Advice(string error) =>
        error.Contains("not permitted to create", StringComparison.OrdinalIgnoreCase) ? AllowPullRequests
        : error.Contains("Resource not accessible", StringComparison.OrdinalIgnoreCase) ? "Grant pull-requests: write to the release job."
        : null;

    // The commits that a release pull request brings to the branch, with a merge commit, a squash or a rebase.
    internal static bool IsReleaseCommit(string message) => Subject().Match(message.Split('\n')[0].Trim()) is { Success: true } match && ReleaseVersion.TryParse(match.Groups["version"].Value) is not null;

    // Generated notes list the pull request of an earlier release, which is no change of this one.
    internal static string WithoutReleases(string notes)
    {
        var lines = notes.Split('\n').ToList();
        var releases = lines.Select(line => Entry().Match(line.Trim())).Where(match => match.Success && ReleaseVersion.TryParse(match.Groups["version"].Value) is not null).Select(match => $" in {match.Groups["url"].Value}").ToList();
        if (releases.Count == 0)
        {
            return notes;
        }

        // The same pull request can also be the first contribution of its author.
        lines.RemoveAll(line => line.TrimStart().StartsWith("* ", StringComparison.Ordinal) && releases.Any(url => line.TrimEnd().EndsWith(url, StringComparison.Ordinal)));
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            var level = Level(lines[index]);
            if (level > 0)
            {
                var next = lines.FindIndex(index + 1, line => line.Trim().Length > 0);
                if (next < 0 || Level(lines[next]) is > 0 and var following && following <= level || lines[next].TrimStart().StartsWith("**Full Changelog**", StringComparison.Ordinal))
                {
                    lines.RemoveRange(index, (next < 0 ? lines.Count : next) - index);
                }
            }
        }

        return string.Join('\n', lines).Trim();
    }

    private static int Level(string line)
    {
        var level = line.TakeWhile(character => character == '#').Count();
        return level > 0 && level < line.Length && line[level] == ' ' ? level : 0;
    }

    private ReleaseException Unexpected(ReleaseVersion version) =>
        new($"The branch {BranchOf(version)} on {remote} has commits that this release did not make. Delete it, and release again with the version {version} to open its pull request.");

    // The last release of the branch, when it was made for a pull request and the branch does not have its commit.
    private ReleaseTag? LastOutside(string tip)
    {
        var pushed = git.RemoteTags(remote, "v*");
        foreach (var release in git.ReleaseTags(remote, _ => true).Where(release => pushed.GetValueOrDefault(release.Name) == release.Commit && !isBuild(release)))
        {
            if (git.IsAncestor(release.Commit, tip))
            {
                return null;
            }

            var (source, updates) = git.Origin(release.Commit);
            if (source != release.Commit && git.IsAncestor(source, tip))
            {
                return updates == BranchUpdates.PullRequest ? release : null;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^(?:Release (?<version>\S+?)\.?|Prepare for (?<version>\S+) development\.?)(?: \(#[0-9]+\))?$|^Merge pull request #[0-9]+ from \S+?/release/v(?<version>\S+)$")]
    private static partial Regex Subject();

    [GeneratedRegex(@"^\* Release (?<version>\S+) by @\S+ in (?<url>\S+)$")]
    private static partial Regex Entry();
}

/// <summary>
/// The pull requests of the GitHub repository.
/// </summary>
public sealed partial class GitHubClient
{
    // The pull requests from a branch of this repository, newest first. A fork can have a branch of the same name.
    internal IReadOnlyList<PullRequest> PullRequests(string branch) =>
        [.. Pages($"repos/{Repository}/pulls?state=all&head={Uri.EscapeDataString($"{Repository.Split('/')[0]}:{branch}")}&sort=created&direction=desc", document => document, pull =>
            {
                var head = pull.GetProperty("head");
                var repository = head.GetProperty("repo");
                return (Own: head.GetProperty("ref").GetString() == branch && repository.ValueKind == JsonValueKind.Object && string.Equals(repository.GetProperty("full_name").GetString(), Repository, StringComparison.OrdinalIgnoreCase), Pull: ReadPullRequest(pull));
            })
            .Where(found => found.Own).Select(found => found.Pull)];

    internal PullRequest CreatePullRequest(string title, string body, string head, string branch)
    {
        var url = new Uri(Api, $"repos/{Repository}/pulls");
        using var response = Send(HttpMethod.Post, url, Payload(new Dictionary<string, object> { ["title"] = title, ["body"] = body, ["head"] = head, ["base"] = branch }));
        try
        {
            Check(response, HttpMethod.Post, url);
        }
        catch (ReleaseException exception) when (ReleasePullRequests.Advice(exception.Message) is { } advice)
        {
            throw new ReleaseException($"{advice}\n{exception.Message}", exception);
        }

        try
        {
            using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return ReadPullRequest(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ReleaseException($"{url} did not return a pull request.", exception);
        }
    }

    // Whether the repository lets GitHub Actions open pull requests, or null when the token cannot read it.
    internal bool? ActionsMayCreatePullRequests()
    {
        var url = new Uri(Api, $"repos/{Repository}/actions/permissions/workflow");
        using var response = Send(HttpMethod.Get, url);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return document.RootElement.TryGetProperty("can_approve_pull_request_reviews", out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static PullRequest ReadPullRequest(JsonElement pull) => new(
        pull.GetProperty("html_url").GetString()!,
        pull.TryGetProperty("merged_at", out var merged) && merged.ValueKind == JsonValueKind.String ? PullRequestState.Merged
            : pull.GetProperty("state").GetString() == "open" ? PullRequestState.Open : PullRequestState.Closed,
        pull.GetProperty("base").GetProperty("ref").GetString()!,
        pull.TryGetProperty("merge_commit_sha", out var commit) ? commit.GetString() : null);
}
