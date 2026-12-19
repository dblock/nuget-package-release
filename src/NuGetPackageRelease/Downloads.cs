using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace NuGetPackageRelease;

/// <summary>
/// One entry of the <c>download</c> setting: exactly one source, and the directory that receives its files.
/// </summary>
public sealed record DownloadEntry
{
    /// <summary>
    /// The name or glob of the artifacts of the current GitHub Actions run, each of which is a ZIP to extract.
    /// </summary>
    public string? Artifact { get; init; }

    /// <summary>
    /// The tag of a published release of this repository, with <see cref="Asset"/>.
    /// </summary>
    public string? Release { get; init; }

    /// <summary>
    /// The name or glob of the assets of <see cref="Release"/>.
    /// </summary>
    public string? Asset { get; init; }

    /// <summary>
    /// The HTTPS address of one file, with <see cref="Sha256"/>.
    /// </summary>
    public Uri? Url { get; init; }

    /// <summary>
    /// The SHA-256 that the file at <see cref="Url"/> must have, as lowercase hexadecimal digits.
    /// </summary>
    public string? Sha256 { get; init; }

    /// <summary>
    /// The file name of the file at <see cref="Url"/>, by default the last segment of its path.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The repository-relative directory, ignored by Git and empty or absent, that receives the files.
    /// </summary>
    public required string Into { get; init; }

    internal static DownloadEntry Parse(JsonElement value, string setting)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ReleaseException($"{setting} must be an object, such as {{\"artifact\": \"binary-*\", \"into\": \"artifacts/downloads\"}}.");
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (property.Name is not ("artifact" or "release" or "asset" or "url" or "sha256" or "name" or "into"))
            {
                throw new ReleaseException($"{setting} has an unknown setting \"{property.Name}\".");
            }

            if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString()!.Trim().Length == 0)
            {
                throw new ReleaseException($"{setting} \"{property.Name}\" must be a non-empty string.");
            }

            if (!values.TryAdd(property.Name, property.Value.GetString()!))
            {
                throw new ReleaseException($"{setting} sets \"{property.Name}\" more than once.");
            }
        }

        var into = values.GetValueOrDefault("into") ?? throw new ReleaseException($"{setting} needs \"into\", the directory that receives the files.");
        if (into.StartsWith('/') || into.Contains('\\', StringComparison.Ordinal) || Path.IsPathRooted(into) || into.Split('/').Any(segment => segment is "" or "." or ".." || segment.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ReleaseException($"{setting} \"into\" must be a relative directory inside the repository with forward slashes, outside .git and without . or .. segments, not \"{into}\".");
        }

        var sources = new[] { "artifact", "release", "url" }.Where(values.ContainsKey).ToList();
        if (sources.Count != 1)
        {
            throw new ReleaseException($"{setting} must have exactly one of \"artifact\", \"release\", or \"url\".");
        }

        var allowed = sources[0] switch
        {
            "artifact" => new[] { "artifact", "into" },
            "release" => ["release", "asset", "into"],
            _ => ["url", "sha256", "name", "into"],
        };
        var extra = values.Keys.FirstOrDefault(key => !allowed.Contains(key));
        if (extra is not null)
        {
            throw new ReleaseException($"{setting} with \"{sources[0]}\" takes only {string.Join(", ", allowed.Select(key => $"\"{key}\""))}, not \"{extra}\".");
        }

        switch (sources[0])
        {
            case "artifact":
                _ = Glob.Parse(values["artifact"], $"{setting} \"artifact\"");
                return new DownloadEntry { Artifact = values["artifact"], Into = into };
            case "release":
                var tag = values["release"];
                if (tag.Any(char.IsControl))
                {
                    throw new ReleaseException($"{setting} \"release\" must be a tag.");
                }

                var asset = values.GetValueOrDefault("asset") ?? throw new ReleaseException($"{setting} needs \"asset\", the name or glob of the release assets.");
                _ = Glob.Parse(asset, $"{setting} \"asset\"");
                return new DownloadEntry { Release = tag, Asset = asset, Into = into };
            default:
                if (!Uri.TryCreate(values["url"], UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length > 0 || url.Fragment.Length > 0 || url.Host.Length == 0)
                {
                    throw new ReleaseException($"{setting} \"url\" must be an HTTPS URL without credentials or a fragment.");
                }

                var sha256 = values.GetValueOrDefault("sha256");
                if (sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigit))
                {
                    throw new ReleaseException($"{setting} needs \"sha256\", the SHA-256 of the file as 64 hexadecimal digits.");
                }

                var name = values.GetValueOrDefault("name");
                if (name is not null && !FileDownloader.IsFileName(name))
                {
                    throw new ReleaseException($"{setting} \"name\" must be a file name, not \"{name}\".");
                }

                name ??= Uri.UnescapeDataString(url.AbsolutePath.Split('/')[^1]);
                if (!FileDownloader.IsFileName(name))
                {
                    throw new ReleaseException($"{setting} needs \"name\", because its URL does not end in a file name.");
                }

                return new DownloadEntry { Url = url, Sha256 = sha256.ToLowerInvariant(), Name = name, Into = into };
        }
    }
}

/// <summary>
/// Downloads the files of the <c>download</c> setting: artifacts of the current GitHub Actions run, assets of this repository's published releases, and files on the web with a known SHA-256.
/// </summary>
/// <param name="http">The HTTP client for files on the web.</param>
/// <param name="repository">Creates the GitHub client of this repository, called only when a release download needs it.</param>
/// <param name="run">Returns the GitHub client of the current workflow run's repository and the run ID, called only when an artifact download needs them.</param>
public sealed class FileDownloader(HttpClient http, Func<GitHubClient> repository, Func<(GitHubClient GitHub, long Run)> run)
{
    /// <summary>
    /// The largest download: an artifact, a release asset, or a file, and the most that one artifact may expand to.
    /// </summary>
    public const long Limit = 1L << 30;

    /// <summary>
    /// The prefix of npr's own recovery artifacts, which a download never matches.
    /// </summary>
    public const string ReservedArtifactPrefix = "npr-release-";

    private const int MaximumRedirects = 5;
    private const string UserAgent = "nuget-package-release";

    private GitHubClient? repositoryClient;

    /// <summary>
    /// The most that one artifact may expand to, which tests lower.
    /// </summary>
    internal long ExtractLimit { get; init; } = Limit;
    private (GitHubClient GitHub, long Run)? runClient;

    /// <summary>
    /// Checks every directory, then downloads every entry into its directory. Nothing is overwritten.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="entries">The entries.</param>
    /// <param name="temporary">A directory outside the repository for files while they download, which is deleted afterwards.</param>
    /// <param name="runner">Runs <c>git check-ignore</c>.</param>
    /// <param name="progress">Receives progress messages.</param>
    /// <exception cref="ReleaseException">A directory is not usable, a download failed or differs from its digest, or two downloads write the same file.</exception>
    public void Download(string root, IReadOnlyList<DownloadEntry> entries, string temporary, ProcessRunner runner, Action<string> progress)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(progress);

        // Every directory is checked before anything downloads, so a mistake costs no transfer.
        foreach (var into in entries.Select(entry => entry.Into).Distinct(StringComparer.Ordinal))
        {
            CheckDirectory(root, into, runner);
        }

        // A run that was stopped may have left files behind.
        if (Directory.Exists(temporary))
        {
            Directory.Delete(temporary, recursive: true);
        }

        Directory.CreateDirectory(temporary);
        try
        {
            var count = 0;
            foreach (var entry in entries)
            {
                var directory = Path.Combine(root, entry.Into);
                Directory.CreateDirectory(directory);
                if (entry.Artifact is { } artifact)
                {
                    DownloadArtifacts(artifact, entry.Into, directory, temporary, ref count, progress);
                }
                else if (entry.Release is { } tag)
                {
                    DownloadAssets(tag, entry.Asset!, entry.Into, directory, temporary, ref count, progress);
                }
                else
                {
                    if (entry.Url is null || entry.Sha256 is null || entry.Name is null || !IsFileName(entry.Name))
                    {
                        throw new ReleaseException("A url download needs a url, a sha256, and a file name.");
                    }

                    var path = Path.Combine(temporary, $"{++count}");
                    var (_, digest) = Save(http, new HttpRequestMessage(HttpMethod.Get, entry.Url), path, Limit);
                    if (!string.Equals(digest, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ReleaseException($"The download {entry.Name} has the SHA-256 {digest}, not the sha256 {entry.Sha256}.");
                    }

                    Move(path, directory, entry.Name!, entry.Into);
                    progress($"Downloaded {entry.Name} into {entry.Into}.");
                }
            }
        }
        finally
        {
            // Cleaning up never hides the error of a download.
            try
            {
                Directory.Delete(temporary, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                progress($"Could not delete {temporary}: {exception.Message}");
            }
        }
    }

    internal static bool IsFileName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0 && !name.Any(char.IsControl);

    // Follows redirects by hand, only to HTTPS and never with the first request's credentials, and saves the body to a new file.
    internal static (long Size, string Sha256) Save(HttpClient http, HttpRequestMessage first, string path, long limit)
    {
        var request = first;
        if (request.Headers.UserAgent.Count == 0)
        {
            request.Headers.UserAgent.ParseAdd(UserAgent);
        }

        for (var redirects = 0; ; redirects++)
        {
            var address = request.RequestUri!.GetLeftPart(UriPartial.Path);
            HttpResponseMessage response;
            try
            {
                response = http.Send(request, HttpCompletionOption.ResponseHeadersRead);
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
            {
                throw new ReleaseException($"GET {address} failed: {exception.Message}", exception);
            }
            finally
            {
                request.Dispose();
            }

            using (response)
            {
                var status = (int)response.StatusCode;
                if (status is >= 300 and < 400)
                {
                    if (redirects == MaximumRedirects)
                    {
                        throw new ReleaseException($"GET {address} redirected more than {MaximumRedirects} times.");
                    }

                    var location = response.Headers.Location is { } relative ? new Uri(request.RequestUri, relative) : throw new ReleaseException($"GET {address} redirected without a location.");
                    if (location.Scheme != Uri.UriSchemeHttps || location.UserInfo.Length > 0)
                    {
                        throw new ReleaseException($"GET {address} redirected to {location.Scheme}://{location.Authority}{location.AbsolutePath}, which is not an HTTPS URL without credentials.");
                    }

                    // The next request is new, so it never carries the token of the first one.
                    request = new HttpRequestMessage(HttpMethod.Get, location);
                    request.Headers.UserAgent.ParseAdd(UserAgent);
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    // A workflow token without actions: read cannot download artifacts.
                    var hint = response.StatusCode == HttpStatusCode.Forbidden && address.EndsWith("/zip", StringComparison.Ordinal) ? " Artifact downloads need the actions: read permission." : string.Empty;
                    throw new ReleaseException($"GET {address} failed with {status} {response.ReasonPhrase}".TrimEnd() + "." + hint);
                }

                if (response.Content.Headers.ContentLength > limit)
                {
                    throw new ReleaseException($"GET {address} is larger than {limit} bytes.");
                }

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var input = response.Content.ReadAsStream();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                var size = Copy(input, output, hash, limit, () => new ReleaseException($"GET {address} is larger than {limit} bytes."));
                return (size, Convert.ToHexStringLower(hash.GetHashAndReset()));
            }
        }
    }

    private static long Copy(Stream input, Stream output, IncrementalHash? hash, long limit, Func<ReleaseException> tooLarge)
    {
        var buffer = new byte[81920];
        long size = 0;
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            size += read;
            if (size > limit)
            {
                throw tooLarge();
            }

            hash?.AppendData(buffer, 0, read);
            output.Write(buffer, 0, read);
        }

        return size;
    }

    private static bool Matches(string pattern, string name) => Glob.HasWildcards(pattern) ? Glob.Parse(pattern, "download").IsMatch(name) : pattern == name;

    // A probe file inside the directory matches directory-only patterns, such as "artifacts/", before the directory exists.
    private static void CheckDirectory(string root, string into, ProcessRunner runner)
    {
        var current = root;
        var exists = true;
        foreach (var part in into.Split('/'))
        {
            current = Path.Combine(current, part);
            if (!Path.Exists(current))
            {
                exists = false;
                break;
            }

            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
            {
                throw new ReleaseException($"The download directory {into} must not pass through a file or a symbolic link.");
            }
        }

        string[] command = ["git", "check-ignore", "--quiet", "--", $"{into}/npr-download"];
        var result = runner.Run(command, root);
        if (result.ExitCode == 1)
        {
            throw new ReleaseException($"The download directory {into} must be ignored by Git, for example with artifacts/ in .gitignore.");
        }

        if (!result.Succeeded)
        {
            throw ProcessRunner.Failure(command, result);
        }

        if (exists && Directory.EnumerateFileSystemEntries(current).Any())
        {
            throw new ReleaseException($"The download directory {into} must be empty or absent. Remove it to retry a failed download.");
        }
    }

    private static void Move(string path, string directory, string name, string into)
    {
        var target = Path.Combine(directory, name);
        try
        {
            File.Move(path, target, overwrite: false);
        }
        catch (IOException) when (Path.Exists(target))
        {
            throw new ReleaseException($"Two downloads write {into}/{name}.");
        }
    }

    private void Extract(string zip, string artifact, string directory, string into)
    {
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(zip);
        }
        catch (InvalidDataException exception)
        {
            throw new ReleaseException($"The artifact {artifact} is not a valid ZIP.", exception);
        }

        using (archive)
        {
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                var folder = entry.FullName.EndsWith('/');
                var relative = folder ? entry.FullName[..^1] : entry.FullName;
                var segments = relative.Split('/');
                if (relative.Contains('\\', StringComparison.Ordinal) || relative.Contains(':', StringComparison.Ordinal) || segments.Any(segment => segment is "" or "." or ".." || segment.Any(char.IsControl)))
                {
                    throw new ReleaseException($"The artifact {artifact} has the unsafe path {entry.FullName}.");
                }

                // The high 16 bits of the external attributes hold the Unix file type, when the archive has one.
                var type = (entry.ExternalAttributes >> 16) & 0xF000;
                if (type != 0 && type != (folder ? 0x4000 : 0x8000))
                {
                    throw new ReleaseException($"The artifact {artifact} has {entry.FullName}, which is not a regular file or directory.");
                }

                var target = Path.Combine([directory, .. segments]);
                var display = $"{into}/{relative}";
                try
                {
                    if (folder)
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var input = entry.Open();
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                    total += Copy(input, output, null, ExtractLimit - total, () => new ReleaseException($"The artifact {artifact} expands to more than {ExtractLimit} bytes."));
                }
                catch (InvalidDataException exception)
                {
                    throw new ReleaseException($"The artifact {artifact} is not a valid ZIP.", exception);
                }
                catch (IOException exception) when (Collides(directory, target))
                {
                    throw new ReleaseException($"Two downloads write {display}.", exception);
                }
            }
        }
    }

    // The target exists, or a file already sits where one of its directories belongs.
    private static bool Collides(string directory, string target)
    {
        if (Path.Exists(target))
        {
            return true;
        }

        for (var parent = Path.GetDirectoryName(target); parent is not null && parent.Length > directory.Length; parent = Path.GetDirectoryName(parent))
        {
            if (File.Exists(parent))
            {
                return true;
            }
        }

        return false;
    }

    private GitHubClient Repository() => repositoryClient ??= repository();

    private (GitHubClient GitHub, long Run) Run() => runClient ??= run();

    private void DownloadArtifacts(string pattern, string into, string directory, string temporary, ref int count, Action<string> progress)
    {
        var (github, id) = Run();
        var selected = new List<GitHubArtifact>();
        foreach (var artifact in github.RunArtifacts(id))
        {
            if (artifact.RunId != id)
            {
                throw new ReleaseException($"GitHub listed the artifact {artifact.Name} of another workflow run.");
            }

            if (artifact.Name.StartsWith(ReservedArtifactPrefix, StringComparison.Ordinal) || !Matches(pattern, artifact.Name))
            {
                continue;
            }

            if (artifact.Expired)
            {
                throw new ReleaseException($"The artifact {artifact.Name} has expired.");
            }

            if (artifact.Size is <= 0 or > Limit)
            {
                throw new ReleaseException($"The artifact {artifact.Name} is empty or larger than {Limit} bytes.");
            }

            if (selected.Any(other => other.Name == artifact.Name))
            {
                throw new ReleaseException($"This workflow run has more than one artifact named {artifact.Name}. Upload artifacts with overwrite: true.");
            }

            selected.Add(artifact);
        }

        if (selected.Count == 0)
        {
            throw new ReleaseException($"No artifact of this workflow run matches \"{pattern}\".");
        }

        foreach (var artifact in selected)
        {
            var path = Path.Combine(temporary, $"{++count}.zip");
            var (size, digest) = github.DownloadArtifact(artifact.Id, path, Limit);
            if (size != artifact.Size || (artifact.Digest is { } expected && !string.Equals(expected, $"sha256:{digest}", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ReleaseException($"The artifact {artifact.Name} differs from the size or digest that GitHub lists.");
            }

            Extract(path, artifact.Name, directory, into);
            progress($"Downloaded the artifact {artifact.Name} into {into}.");
        }
    }

    private void DownloadAssets(string tag, string pattern, string into, string directory, string temporary, ref int count, Action<string> progress)
    {
        var github = Repository();
        var release = github.FindRelease(tag);
        if (release is null || release.Draft || release.TagName != tag)
        {
            throw new ReleaseException($"{github.Repository} has no published release {tag}.");
        }

        var assets = github.ReleaseAssets(release.Id).Where(asset => Matches(pattern, asset.Name)).ToList();
        if (assets.Count == 0)
        {
            throw new ReleaseException($"No asset of the release {tag} matches \"{pattern}\".");
        }

        foreach (var asset in assets)
        {
            if (!IsFileName(asset.Name))
            {
                throw new ReleaseException($"The release {tag} has an asset with the unsafe name {asset.Name}.");
            }

            if (asset.State != "uploaded" || asset.Size > Limit)
            {
                throw new ReleaseException($"The asset {asset.Name} of the release {tag} is incomplete or larger than {Limit} bytes.");
            }

            var path = Path.Combine(temporary, $"{++count}");
            var (size, digest) = github.DownloadAsset(asset.Id, path, Limit);
            if (size != asset.Size || (asset.Digest is { } expected && !string.Equals(expected, $"sha256:{digest}", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ReleaseException($"The asset {asset.Name} of the release {tag} differs from the size or digest that GitHub lists.");
            }

            Move(path, directory, asset.Name, into);
            progress($"Downloaded the asset {asset.Name} of the release {tag} into {into}.");
        }
    }
}
