namespace NuGetPackageRelease;

/// <summary>
/// What release notes are generated for.
/// </summary>
/// <param name="Version">The release version.</param>
/// <param name="Tag">The release tag, which does not exist yet.</param>
/// <param name="Commit">The commit the release starts from, before npr changes any file.</param>
/// <param name="PreviousTag">The highest stable release tag reachable from <paramref name="Commit"/>, or null when there is none.</param>
public sealed record ReleaseNotesRequest(ReleaseVersion Version, string Tag, string Commit, string? PreviousTag);

/// <summary>
/// Generates the release notes instead of a changelog. npr calls it once, when it prepares a release, and keeps the notes in the release tag, so publication and reruns reuse them without calling it again.
/// </summary>
public interface IReleaseNotesProvider
{
    /// <summary>
    /// Generates the release notes.
    /// </summary>
    /// <param name="request">The release.</param>
    /// <returns>The notes.</returns>
    /// <exception cref="ReleaseException">The notes could not be generated.</exception>
    string Generate(ReleaseNotesRequest request);
}

/// <summary>
/// The release notes that GitHub generates from the pull requests merged since the previous release.
/// </summary>
/// <param name="github">The GitHub client of the repository.</param>
/// <param name="requirePullRequests">Whether notes that list no merged pull request stop the release. A channel prerelease, built from every push, accepts them.</param>
public sealed class GitHubReleaseNotes(GitHubClient github, bool requirePullRequests = true) : IReleaseNotesProvider
{
    private const string FullChangelog = "**Full Changelog**";

    /// <inheritdoc/>
    public string Generate(ReleaseNotesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = ReleasePullRequests.WithoutReleases(github.GenerateNotes(request.Tag, request.Commit, request.PreviousTag));

        // GitHub always adds a comparison link, even when no pull request was merged.
        var content = string.Join('\n', notes.Split('\n').Where(line => !line.TrimStart().StartsWith(FullChangelog, StringComparison.Ordinal)));
        return !requirePullRequests || Changelog.HasNotes(content)
            ? notes
            : throw new ReleaseException($"GitHub generated empty release notes for {request.Tag}. Merge a pull request before releasing.");
    }
}
