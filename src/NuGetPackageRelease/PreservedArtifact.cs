using System.IO.Compression;
using System.Security.Cryptography;

namespace NuGetPackageRelease;

/// <summary>
/// The release artifact that the workflow uploaded after the prepare phase, which the publish phase downloads again through the GitHub REST API before it publishes.
/// It must belong to this run and attempt, match the size and digest that GitHub lists, and hold exactly the files of the prepared release with the same bytes.
/// </summary>
/// <param name="GitHub">The GitHub client of the workflow run's repository.</param>
/// <param name="Id">The artifact ID that the upload reported.</param>
/// <param name="Run">The workflow run ID.</param>
/// <param name="Attempt">The workflow run attempt.</param>
public sealed record PreservedArtifact(GitHubClient GitHub, long Id, long Run, int Attempt)
{
    /// <summary>
    /// The name of the release artifact of a run attempt.
    /// </summary>
    /// <param name="run">The workflow run ID.</param>
    /// <param name="attempt">The workflow run attempt.</param>
    /// <returns>The name, <c>npr-release-RUN-ATTEMPT</c>.</returns>
    public static string Name(long run, int attempt) => $"{FileDownloader.ReservedArtifactPrefix}{run}-{attempt}";

    /// <summary>
    /// Downloads the artifact and compares it with the retained files.
    /// </summary>
    /// <param name="artifacts">The artifact directory of the prepare phase.</param>
    /// <param name="paths">The paths that the artifact must hold, relative to the artifact directory.</param>
    /// <param name="temporary">A path outside the repository for the download, which is deleted afterwards.</param>
    /// <exception cref="ReleaseException">The artifact is not this run's, has expired, or differs from the retained files.</exception>
    public void Verify(string artifacts, IEnumerable<string> paths, string temporary) => Verify(artifacts, paths, temporary, Thread.Sleep);

    internal void Verify(string artifacts, IEnumerable<string> paths, string temporary, Action<TimeSpan> sleep)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var name = Name(Run, Attempt);
        var stored = GitHub.Artifact(Id, sleep);
        if (stored.Id != Id || stored.Name != name || stored.RunId != Run)
        {
            throw new ReleaseException($"The artifact {Id} is {stored.Name} of run {stored.RunId}, not {name} of this run.");
        }

        if (stored.Expired)
        {
            throw new ReleaseException($"The artifact {name} has expired.");
        }

        if (stored.Size is <= 0 or > FileDownloader.Limit)
        {
            throw new ReleaseException($"The artifact {name} is empty or larger than {FileDownloader.Limit} bytes.");
        }

        if (File.Exists(temporary))
        {
            File.Delete(temporary);
        }

        try
        {
            var (size, digest) = GitHub.DownloadArtifact(Id, temporary, FileDownloader.Limit, sleep);
            if (size != stored.Size || (stored.Digest is { } expected && !string.Equals(expected, $"sha256:{digest}", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ReleaseException($"The artifact {name} differs from the size or digest that GitHub lists.");
            }

            Compare(name, temporary, artifacts, [.. paths]);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    // Every entry must be a retained file with the same bytes, and every retained file must be there.
    private static void Compare(string name, string zip, string artifacts, HashSet<string> expected)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith('/') && entry.Length == 0)
                {
                    continue;
                }

                if (!expected.Contains(entry.FullName) || !seen.Add(entry.FullName))
                {
                    throw new ReleaseException($"The artifact {name} has {entry.FullName}, which the prepare phase did not keep.");
                }

                var path = Path.Combine(artifacts, entry.FullName);
                using var stream = entry.Open();
                if (entry.Length != new FileInfo(path).Length || Convert.ToHexStringLower(SHA256.HashData(stream)) != PreparedRelease.Sha256(path))
                {
                    throw new ReleaseException($"The artifact {name} has a different {entry.FullName} than the prepare phase kept.");
                }
            }
        }
        catch (InvalidDataException exception)
        {
            throw new ReleaseException($"The artifact {name} is not a valid ZIP.", exception);
        }

        if (expected.Except(seen).Order(StringComparer.Ordinal).FirstOrDefault() is { } missing)
        {
            throw new ReleaseException($"The artifact {name} has no {missing}.");
        }
    }
}
