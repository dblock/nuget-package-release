using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// How a release chooses its version.
/// </summary>
public enum ReleaseWorkflow
{
    /// <summary>
    /// Release the version in the version file.
    /// </summary>
    Numeric,

    /// <summary>
    /// Choose the version from the Conventional Commits since the last release tag.
    /// </summary>
    Semantic,
}

/// <summary>
/// The part of a version that a change increments.
/// </summary>
public enum ReleaseType
{
    /// <summary>
    /// The change does not release.
    /// </summary>
    None,

    /// <summary>
    /// A fix, a performance change, or a revert, with a <c>revert</c> type or the line that <c>git revert</c> writes.
    /// </summary>
    Patch,

    /// <summary>
    /// A feature.
    /// </summary>
    Minor,

    /// <summary>
    /// A breaking change.
    /// </summary>
    Major,
}

/// <summary>
/// A commit after the last release, with its full message.
/// </summary>
/// <param name="Id">The commit ID.</param>
/// <param name="Message">The full commit message.</param>
public sealed record CommitMessage(string Id, string Message);

/// <summary>
/// Chooses a release version from <see href="https://www.conventionalcommits.org/">Conventional Commits</see>.
/// </summary>
public static partial class ConventionalCommits
{
    /// <summary>
    /// Classifies one commit message. Types are lowercase and case-sensitive. A <c>BREAKING CHANGE:</c> or <c>BREAKING-CHANGE:</c> line anywhere after the header makes any commit major.
    /// </summary>
    /// <param name="message">The full commit message.</param>
    /// <returns>The release type of the commit.</returns>
    public static ReleaseType Classify(string message)
    {
        var lines = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var breaking = lines.Skip(1).Any(line => BreakingTrailer().IsMatch(line));
        var header = Header().Match(lines[0]);
        if (breaking || header.Groups["breaking"].Success)
        {
            return ReleaseType.Major;
        }

        var type = header.Success ? header.Groups["type"].Value switch
        {
            "feat" => ReleaseType.Minor,
            "fix" or "perf" or "revert" => ReleaseType.Patch,
            _ => ReleaseType.None,
        } : ReleaseType.None;

        // A revert is at least a fix, and a feature that also reverts a commit stays a feature.
        return Reverted().IsMatch(message) && type < ReleaseType.Patch ? ReleaseType.Patch : type;
    }

    /// <summary>
    /// Chooses the version after the previous release from the commits since it. A commit and its revert, as <c>git revert</c> writes it, cancel each other.
    /// </summary>
    /// <param name="previous">The previous release.</param>
    /// <param name="commits">The commits since the previous release.</param>
    /// <returns>The version, or null when no commit releases.</returns>
    /// <exception cref="ReleaseException">A revert names a commit ambiguously.</exception>
    public static ReleaseVersion? Next(ReleaseVersion previous, IReadOnlyList<CommitMessage> commits)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(commits);
        var cancelled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var commit in commits.Reverse())
        {
            if (cancelled.Contains(commit.Id) || Reverted().Match(commit.Message) is not { Success: true } reverted)
            {
                continue;
            }

            var target = reverted.Groups["id"].Value.ToLowerInvariant();
            var matches = commits.Where(other => other.Id != commit.Id && !cancelled.Contains(other.Id) && other.Id.StartsWith(target, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 1)
            {
                throw new ReleaseException($"Commit {commit.Id} reverts {target}, which matches more than one commit.");
            }

            // A revert of a commit in this release cancels both. A revert of an older commit releases a fix.
            if (matches.Count == 1)
            {
                cancelled.Add(commit.Id);
                cancelled.Add(matches[0].Id);
            }
        }

        var type = commits.Where(commit => !cancelled.Contains(commit.Id)).Select(commit => Classify(commit.Message)).DefaultIfEmpty(ReleaseType.None).Max();
        return type switch
        {
            ReleaseType.None => null,
            ReleaseType.Major => new ReleaseVersion(previous.Major + 1, 0, 0),
            ReleaseType.Minor => new ReleaseVersion(previous.Major, previous.Minor + 1, 0),
            _ => previous.NextPatch,
        };
    }

    [GeneratedRegex(@"^(?<type>[A-Za-z0-9_-]+)(?:\([^()\r\n]+\))?(?<breaking>!)?: +\S")]
    private static partial Regex Header();

    [GeneratedRegex(@"^BREAKING[ -]CHANGE:(\s|$)")]
    private static partial Regex BreakingTrailer();

    [GeneratedRegex(@"^This reverts commit (?<id>[0-9a-fA-F]{7,64})\b", RegexOptions.Multiline)]
    private static partial Regex Reverted();
}
