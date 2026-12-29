using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// A file attached to a GitHub Release.
/// </summary>
/// <param name="Id">The asset ID.</param>
/// <param name="Name">The file name.</param>
/// <param name="Digest">The digest GitHub computed, such as <c>sha256:…</c>, when it has one.</param>
public sealed record GitHubAsset(long Id, string Name, string? Digest)
{
    /// <summary>
    /// The size in bytes.
    /// </summary>
    public long Size { get; init; }

    /// <summary>
    /// The upload state, <c>uploaded</c> once the file is complete.
    /// </summary>
    public string State { get; init; } = "uploaded";
}

/// <summary>
/// An artifact of a GitHub Actions workflow run.
/// </summary>
/// <param name="Id">The artifact ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Size">The size of its ZIP in bytes.</param>
/// <param name="Expired">Whether GitHub deleted its contents.</param>
/// <param name="Digest">The digest GitHub computed, such as <c>sha256:…</c>, when it has one.</param>
/// <param name="RunId">The workflow run that uploaded it.</param>
public sealed record GitHubArtifact(long Id, string Name, long Size, bool Expired, string? Digest, long RunId);

/// <summary>
/// A published GitHub Release.
/// </summary>
/// <param name="Id">The release ID.</param>
/// <param name="TagName">The tag.</param>
/// <param name="Name">The title.</param>
/// <param name="Body">The notes.</param>
/// <param name="Assets">The attached files.</param>
public sealed record GitHubRelease(long Id, string TagName, string Name, string Body, IReadOnlyList<GitHubAsset> Assets)
{
    /// <summary>
    /// Whether the release is a draft.
    /// </summary>
    public bool Draft { get; init; }

    /// <summary>
    /// Whether the release is a prerelease.
    /// </summary>
    public bool Prerelease { get; init; }
}

/// <summary>
/// What publishing a GitHub Release did to an existing or new release.
/// </summary>
/// <param name="Release">The release.</param>
/// <param name="Created">Whether npr created the release.</param>
/// <param name="Updated">Whether npr changed the title of an existing release.</param>
/// <param name="Uploaded">The files npr uploaded, including replacements.</param>
/// <param name="Reused">The files that were already attached with the same contents.</param>
public sealed record GitHubReleaseResult(GitHubRelease Release, bool Created, bool Updated, IReadOnlyList<string> Uploaded, IReadOnlyList<string> Reused);

/// <summary>
/// Creates and reconciles GitHub Releases with the REST API.
/// </summary>
public sealed partial class GitHubClient
{
    /// <summary>
    /// The GitHub REST API.
    /// </summary>
    public static Uri GitHubApi { get; } = new("https://api.github.com/");

    /// <summary>
    /// The GitHub release asset uploads API.
    /// </summary>
    public static Uri GitHubUploads { get; } = new("https://uploads.github.com/");

    /// <summary>
    /// The command that prints the token of a signed-in <c>gh</c>.
    /// </summary>
    public static IReadOnlyList<string> GhAuthToken { get; } = ["gh", "auth", "token", "--hostname", "github.com"];

    private const string UserAgent = "nuget-package-release";

    private readonly HttpClient http;
    private readonly string token;

    /// <summary>
    /// Creates a client for one repository.
    /// </summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="repository">The repository, as <c>owner/name</c>.</param>
    /// <param name="token">A token that can write the repository's contents.</param>
    /// <param name="api">The REST API, <see cref="GitHubApi"/> by default.</param>
    /// <param name="uploads">The uploads API, <see cref="GitHubUploads"/> by default.</param>
    /// <exception cref="ReleaseException">The repository is not <c>owner/name</c>.</exception>
    public GitHubClient(HttpClient http, string repository, string token, Uri? api = null, Uri? uploads = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(token);
        if (!RepositoryPattern().IsMatch(repository))
        {
            throw new ReleaseException($"The GitHub repository \"{repository}\" must look like owner/name.");
        }

        this.http = http;
        this.token = token;
        Repository = repository;
        Api = WithSlash(api ?? GitHubApi);
        Uploads = WithSlash(uploads ?? GitHubUploads);
    }

    /// <summary>
    /// The repository, as <c>owner/name</c>.
    /// </summary>
    public string Repository { get; }

    /// <summary>
    /// The REST API.
    /// </summary>
    public Uri Api { get; }

    /// <summary>
    /// The uploads API.
    /// </summary>
    public Uri Uploads { get; }

    /// <summary>
    /// Finds a GitHub token: <c>GH_TOKEN</c>, then <c>GITHUB_TOKEN</c>, then a signed-in <c>gh</c>.
    /// </summary>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="runner">Runs <c>gh</c>.</param>
    /// <param name="directory">Where to run <c>gh</c>.</param>
    /// <param name="command">The command that prints a token, <see cref="GhAuthToken"/> in a release.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ReleaseException">No token is available.</exception>
    public static string ResolveToken(Func<string, string?> environment, ProcessRunner runner, string directory, IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(runner);
        foreach (var name in new[] { "GH_TOKEN", "GITHUB_TOKEN" })
        {
            var value = environment(name);
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        try
        {
            var result = runner.Run(command, directory);
            var output = result.Output.Trim();
            if (result.Succeeded && output.Length > 0)
            {
                return output;
            }
        }
        catch (ReleaseException)
        {
            // gh is not installed.
        }

        throw new ReleaseException("GitHub authentication needs GH_TOKEN, GITHUB_TOKEN, or gh auth login.");
    }

    /// <summary>
    /// Reads <c>owner/name</c> from a GitHub remote URL.
    /// </summary>
    /// <param name="url">An HTTPS or SSH remote URL.</param>
    /// <returns>The repository, or <see langword="null"/> for a remote that is not on github.com.</returns>
    public static string? RepositoryFromUrl(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var match = RemotePattern().Match(url.Trim());
        return match.Success ? $"{match.Groups["owner"].Value}/{match.Groups["name"].Value}" : null;
    }

    /// <summary>
    /// Finds the published release for a tag.
    /// </summary>
    /// <param name="tag">The tag.</param>
    /// <returns>The release, or <see langword="null"/> when there is none.</returns>
    /// <exception cref="ReleaseException">GitHub failed.</exception>
    public GitHubRelease? FindRelease(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var url = new Uri(Api, $"repos/{Repository}/releases/tags/{Uri.EscapeDataString(tag)}");
        using var response = Send(HttpMethod.Get, url);
        return response.StatusCode == HttpStatusCode.NotFound ? null : ReadRelease(Check(response, HttpMethod.Get, url), url);
    }

    // GitHub creates a tag that it cannot find, on the default branch, so a release waits for a just pushed tag.
    private void AwaitTag(string tag, Action<TimeSpan> sleep)
    {
        var url = new Uri(Api, $"repos/{Repository}/git/ref/tags/{Uri.EscapeDataString(tag)}");
        for (var attempt = 1; ; attempt++)
        {
            using var response = Send(HttpMethod.Get, url);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                Check(response, HttpMethod.Get, url);
                return;
            }

            if (attempt == TagAttempts)
            {
                throw new ReleaseException($"GitHub does not show the tag {tag} of {Repository}, so no GitHub Release is created, which would tag the default branch. Run the release again.");
            }

            sleep(TimeSpan.FromSeconds(5));
        }
    }

    private const int TagAttempts = 6;

    /// <summary>
    /// Creates a published release for an existing tag.
    /// </summary>
    /// <param name="tag">The tag, which must already be on GitHub.</param>
    /// <param name="title">The title.</param>
    /// <param name="notes">The notes.</param>
    /// <param name="latest">Whether GitHub may mark the release as the latest. False keeps the current latest release, and a prerelease is never the latest.</param>
    /// <param name="prerelease">Whether GitHub marks the release as a prerelease.</param>
    /// <returns>The release.</returns>
    /// <exception cref="ReleaseException">GitHub refused the release.</exception>
    public GitHubRelease CreateRelease(string tag, string title, string notes, bool latest = true, bool prerelease = false)
    {
        var url = new Uri(Api, $"repos/{Repository}/releases");
        var payload = new Dictionary<string, object> { ["tag_name"] = tag, ["name"] = title, ["body"] = notes, ["draft"] = false, ["prerelease"] = prerelease };
        if (!latest || prerelease)
        {
            payload["make_latest"] = "false";
        }

        using var response = Send(HttpMethod.Post, url, Payload(payload));
        return ReadRelease(Check(response, HttpMethod.Post, url), url);
    }

    /// <summary>
    /// Asks GitHub to generate release notes from the pull requests merged before a commit. Nothing is created.
    /// </summary>
    /// <param name="tag">The tag of the release, which need not exist yet.</param>
    /// <param name="target">The commit the release is made from.</param>
    /// <param name="previousTag">The tag of the previous release, or null to let GitHub choose.</param>
    /// <returns>The generated notes.</returns>
    /// <exception cref="ReleaseException">GitHub failed.</exception>
    public string GenerateNotes(string tag, string target, string? previousTag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(target);
        var url = new Uri(Api, $"repos/{Repository}/releases/generate-notes");
        var payload = new Dictionary<string, object> { ["tag_name"] = tag, ["target_commitish"] = target };
        if (previousTag is not null)
        {
            payload["previous_tag_name"] = previousTag;
        }

        using var response = Send(HttpMethod.Post, url, Payload(payload));
        Check(response, HttpMethod.Post, url);
        try
        {
            using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return document.RootElement.GetProperty("body").GetString() ?? throw new InvalidOperationException();
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ReleaseException($"{url} did not return release notes.", exception);
        }
    }

    /// <summary>
    /// Changes the title and notes of a release.
    /// </summary>
    /// <param name="id">The release ID.</param>
    /// <param name="title">The title.</param>
    /// <param name="notes">The notes.</param>
    /// <returns>The release.</returns>
    /// <exception cref="ReleaseException">GitHub refused the change.</exception>
    public GitHubRelease UpdateRelease(long id, string title, string notes)
    {
        var url = new Uri(Api, $"repos/{Repository}/releases/{id}");
        using var response = Send(HttpMethod.Patch, url, Payload(new Dictionary<string, object> { ["name"] = title, ["body"] = notes }));
        return ReadRelease(Check(response, HttpMethod.Patch, url), url);
    }

    /// <summary>
    /// Attaches a file to a release.
    /// </summary>
    /// <param name="id">The release ID.</param>
    /// <param name="path">The file.</param>
    /// <exception cref="ReleaseException">GitHub refused the file.</exception>
    public void UploadAsset(long id, string path)
    {
        var url = new Uri(Uploads, $"repos/{Repository}/releases/{id}/assets?name={Uri.EscapeDataString(Path.GetFileName(path))}");
        var content = new StreamContent(File.OpenRead(path));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = Send(HttpMethod.Post, url, content);
        Check(response, HttpMethod.Post, url);
    }

    /// <summary>
    /// Deletes a release. Its tag stays. A release that is already gone counts as deleted.
    /// </summary>
    /// <param name="id">The release ID.</param>
    /// <exception cref="ReleaseException">GitHub refused the change.</exception>
    public void DeleteRelease(long id)
    {
        var url = new Uri(Api, $"repos/{Repository}/releases/{id}");
        using var response = Send(HttpMethod.Delete, url);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            Check(response, HttpMethod.Delete, url);
        }
    }

    /// <summary>
    /// Removes a file from a release.
    /// </summary>
    /// <param name="id">The asset ID.</param>
    /// <exception cref="ReleaseException">GitHub refused the change.</exception>
    public void DeleteAsset(long id)
    {
        var url = new Uri(Api, $"repos/{Repository}/releases/assets/{id}");
        using var response = Send(HttpMethod.Delete, url);
        Check(response, HttpMethod.Delete, url);
    }

    /// <summary>
    /// Creates the release for a tag, or brings an existing one up to date: the title and the attached files. An existing release keeps its notes, which a person may have edited.
    /// Files with other names stay, and attached files with the same contents are reused. Nothing is retried.
    /// </summary>
    /// <param name="tag">The tag, which must already be on GitHub.</param>
    /// <param name="title">The title.</param>
    /// <param name="notes">The notes of a new release.</param>
    /// <param name="files">The files to attach.</param>
    /// <param name="latest">Whether GitHub may mark a new release as the latest. An existing release keeps its state.</param>
    /// <returns>What changed.</returns>
    /// <exception cref="ReleaseException">GitHub failed or refused a change.</exception>
    public GitHubReleaseResult Publish(string tag, string title, string notes, IReadOnlyList<string> files, bool latest) => Publish(tag, title, notes, files, latest, null);

    /// <summary>
    /// Creates the release for a tag, or brings an existing one up to date: the title and the attached files. An existing release keeps its notes, which a person may have edited.
    /// Files with other names stay, and attached files with the same contents are reused. Nothing is retried.
    /// </summary>
    /// <param name="tag">The tag, which must already be on GitHub.</param>
    /// <param name="title">The title.</param>
    /// <param name="notes">The notes of a new release.</param>
    /// <param name="files">The files to attach.</param>
    /// <param name="latest">Whether GitHub may mark a new release as the latest. An existing release keeps its state.</param>
    /// <param name="assets">More files to attach, which are never replaced: an attached file with the same name must have the same contents.</param>
    /// <param name="prerelease">Whether a new release is a prerelease, which is never the latest. An existing release keeps its state.</param>
    /// <returns>What changed.</returns>
    /// <exception cref="ReleaseException">GitHub failed or refused a change, or an attached file differs from one of <paramref name="assets"/>.</exception>
    public GitHubReleaseResult Publish(string tag, string title, string notes, IReadOnlyList<string> files, bool latest = true, IReadOnlyList<string>? assets = null, bool prerelease = false) =>
        Publish(null, tag, title, notes, files, latest, assets, prerelease);

    // With a way to wait, for a tag that was just pushed, a new release is created only once GitHub shows the tag.
    internal GitHubReleaseResult Publish(Action<TimeSpan>? wait, string tag, string title, string notes, IReadOnlyList<string> files, bool latest, IReadOnlyList<string>? assets, bool prerelease)
    {
        ArgumentNullException.ThrowIfNull(files);
        assets ??= [];
        var release = FindRelease(tag);

        // Assets are checked before anything changes, so a conflict leaves the release as it was.
        var attached = release?.Assets ?? [];
        var conflict = assets.FirstOrDefault(file => attached.FirstOrDefault(asset => string.Equals(asset.Name, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) is { } existing && existing.Digest != Sha256(file));
        if (conflict is not null)
        {
            throw new ReleaseException($"The GitHub Release {tag} already has an asset {Path.GetFileName(conflict)} with other contents, and npr never replaces a release asset. Build the same file again, or delete the asset on GitHub if it is wrong, and run the release again.");
        }

        var created = release is null;
        if (release is null)
        {
            if (wait is not null)
            {
                AwaitTag(tag, wait);
            }

            release = CreateRelease(tag, title, notes, latest, prerelease);
        }

        var updated = !created && release.Name != title;
        if (updated)
        {
            release = UpdateRelease(release.Id, title, release.Body);
        }

        var uploaded = new List<string>();
        var reused = new List<string>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var existing = release.Assets.FirstOrDefault(asset => asset.Name == name);
            if (existing is not null && existing.Digest == Sha256(file))
            {
                reused.Add(name);
                continue;
            }

            if (existing is not null)
            {
                DeleteAsset(existing.Id);
            }

            UploadAsset(release.Id, file);
            uploaded.Add(name);
        }

        foreach (var file in assets)
        {
            var name = Path.GetFileName(file);
            if (release.Assets.Any(asset => string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                reused.Add(name);
                continue;
            }

            UploadAsset(release.Id, file);
            uploaded.Add(name);
        }

        return new GitHubReleaseResult(release, created, updated, uploaded, reused);
    }

    /// <summary>
    /// Lists the artifacts of a workflow run, 100 at a time.
    /// </summary>
    /// <param name="run">The workflow run ID.</param>
    /// <returns>The artifacts.</returns>
    /// <exception cref="ReleaseException">GitHub failed.</exception>
    public IReadOnlyList<GitHubArtifact> RunArtifacts(long run) =>
        Pages($"repos/{Repository}/actions/runs/{run}/artifacts", document => document.GetProperty("artifacts"), ReadArtifact);

    /// <summary>
    /// Gets one workflow artifact of the repository.
    /// </summary>
    /// <param name="id">The artifact ID.</param>
    /// <returns>The artifact.</returns>
    /// <exception cref="ReleaseException">GitHub failed, or has no such artifact.</exception>
    public GitHubArtifact Artifact(long id) => Artifact(id, Thread.Sleep);

    // GitHub may not find an artifact right after its upload finished, so only a 404 is tried again.
    internal GitHubArtifact Artifact(long id, Action<TimeSpan> sleep)
    {
        var url = new Uri(Api, $"repos/{Repository}/actions/artifacts/{id}");
        for (var attempt = 1; ; attempt++)
        {
            using var response = Send(HttpMethod.Get, url);
            if (response.StatusCode == HttpStatusCode.NotFound && attempt < ArtifactAttempts)
            {
                sleep(TimeSpan.FromSeconds(5));
                continue;
            }

            Check(response, HttpMethod.Get, url);
            try
            {
                using var document = JsonDocument.Parse(response.Content.ReadAsStream());
                return ReadArtifact(document.RootElement);
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new ReleaseException($"GET {url} returned an artifact that is not valid JSON.", exception);
            }
        }
    }

    private const int ArtifactAttempts = 6;

    private static GitHubArtifact ReadArtifact(JsonElement artifact) => new(
        artifact.GetProperty("id").GetInt64(),
        artifact.GetProperty("name").GetString()!,
        artifact.GetProperty("size_in_bytes").GetInt64(),
        artifact.GetProperty("expired").GetBoolean(),
        artifact.TryGetProperty("digest", out var digest) ? digest.GetString() : null,
        artifact.GetProperty("workflow_run").GetProperty("id").GetInt64());

    /// <summary>
    /// Lists the assets of a release, 100 at a time.
    /// </summary>
    /// <param name="id">The release ID.</param>
    /// <returns>The assets.</returns>
    /// <exception cref="ReleaseException">GitHub failed.</exception>
    public IReadOnlyList<GitHubAsset> ReleaseAssets(long id) => Pages($"repos/{Repository}/releases/{id}/assets", document => document, Asset);

    // GitHub redirects downloads to signed storage, which gets no token.
    // Without nuget.org, the GitHub Release is the only copy of a package, and every pack differs in bytes. So an attached
    // package with the same contents stays, and one with other contents is never replaced.
    internal IReadOnlyList<string> WithoutAttachedPackages(string tag, IReadOnlyList<string> files)
    {
        var release = FindRelease(tag);
        var remaining = new List<string>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var existing = release?.Assets.FirstOrDefault(asset => asset.Name == name);
            if (existing is null || existing.Digest == Sha256(file))
            {
                remaining.Add(file);
                continue;
            }

            var downloaded = Path.Combine(Path.GetTempPath(), $"npr-{Guid.NewGuid():N}.nupkg");
            try
            {
                DownloadAsset(existing.Id, downloaded, int.MaxValue);
                if (PackageFile.Read(downloaded).ContentDigest != PackageFile.Read(file).ContentDigest)
                {
                    throw new ReleaseException($"The GitHub Release {tag} already has a package {name} with other contents, and without nuget.org npr never replaces it. Delete the asset on GitHub if it is wrong, and run the release again.");
                }
            }
            finally
            {
                File.Delete(downloaded);
            }
        }

        return remaining;
    }

    internal (long Size, string Sha256) DownloadArtifact(long id, string path, long limit, Action<TimeSpan> sleep)
    {
        var url = new Uri(Api, $"repos/{Repository}/actions/artifacts/{id}/zip");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return FileDownloader.Save(http, Request(HttpMethod.Get, url, "application/vnd.github+json"), path, limit);
            }
            catch (ReleaseException exception) when (attempt < ArtifactAttempts && exception.InnerException is HttpRequestException { StatusCode: HttpStatusCode.NotFound })
            {
                sleep(TimeSpan.FromSeconds(5));
            }
        }
    }

    internal (long Size, string Sha256) DownloadAsset(long id, string path, long limit) =>
        FileDownloader.Save(http, Request(HttpMethod.Get, new Uri(Api, $"repos/{Repository}/releases/assets/{id}"), "application/octet-stream"), path, limit);

    private const int PageSize = 100;
    private const int MaximumPages = 100;

    private List<T> Pages<T>(string path, Func<JsonElement, JsonElement> items, Func<JsonElement, T> read)
    {
        var all = new List<T>();
        for (var page = 1; page <= MaximumPages; page++)
        {
            var url = new Uri(Api, $"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}per_page={PageSize}&page={page}");
            using var response = Send(HttpMethod.Get, url);
            Check(response, HttpMethod.Get, url);
            int count;
            try
            {
                using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                var list = items(document.RootElement).EnumerateArray().Select(read).ToList();
                count = list.Count;
                all.AddRange(list);
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new ReleaseException($"{url} did not return a list.", exception);
            }

            if (count < PageSize)
            {
                return all;
            }
        }

        throw new ReleaseException($"{new Uri(Api, path)} has more than {PageSize * MaximumPages} items.");
    }

    private static GitHubAsset Asset(JsonElement asset) =>
        new(asset.GetProperty("id").GetInt64(), asset.GetProperty("name").GetString()!, asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null)
        {
            Size = asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
            State = asset.TryGetProperty("state", out var state) ? state.GetString() ?? string.Empty : "uploaded",
        };

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return $"sha256:{Convert.ToHexStringLower(SHA256.HashData(stream))}";
    }

    private static StringContent Payload(Dictionary<string, object> values) => new(JsonSerializer.Serialize(values), Encoding.UTF8, "application/json");

    private HttpRequestMessage Request(HttpMethod method, Uri url, string accept, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.ParseAdd(accept);

        // Later versions do not return the merge_commit_sha of a pull request.
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private HttpResponseMessage Send(HttpMethod method, Uri url, HttpContent? content = null)
    {
        using var request = Request(method, url, "application/vnd.github+json", content);
        try
        {
            return http.Send(request);
        }
        catch (HttpRequestException exception)
        {
            throw new ReleaseException($"{method} {url} failed: {exception.Message}", exception);
        }
    }

    private static HttpResponseMessage Check(HttpResponseMessage response, HttpMethod method, Uri url)
    {
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult().Trim();
        throw new ReleaseException($"{method} {url} failed with {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd() + "." + (body.Length > 0 ? $"\n{body}" : string.Empty));
    }

    private static GitHubRelease Release(JsonElement root) =>
        new(root.GetProperty("id").GetInt64(), root.GetProperty("tag_name").GetString()!, root.GetProperty("name").GetString() ?? string.Empty, root.GetProperty("body").GetString() ?? string.Empty, [.. root.GetProperty("assets").EnumerateArray().Select(Asset)])
        {
            Draft = root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True,
            Prerelease = root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True,
        };

    private static GitHubRelease ReadRelease(HttpResponseMessage response, Uri url)
    {
        try
        {
            using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return Release(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new ReleaseException($"{url} did not return a release.", exception);
        }
    }

    private static Uri WithSlash(Uri uri) => uri.AbsoluteUri.EndsWith('/') ? uri : new Uri($"{uri.AbsoluteUri}/");

    [GeneratedRegex("^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$")]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex(@"^(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)(?<owner>[A-Za-z0-9-]+)/(?<name>[A-Za-z0-9._-]+?)(?:\.git)?/?$")]
    private static partial Regex RemotePattern();
}
