using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Testing;

/// <summary>
/// Simulates the GitHub Releases API in process for one repository.
/// </summary>
/// <param name="repository">The repository, as <c>owner/name</c>.</param>
public sealed class SimulatedGitHub(string repository = SimulatedGitHub.DefaultRepository) : HttpMessageHandler
{
    /// <summary>
    /// The repository when none is given.
    /// </summary>
    public const string DefaultRepository = "example/widget";

    private long ids;

    /// <summary>
    /// The REST API of the simulation.
    /// </summary>
    public static Uri Api { get; } = new("https://api.example.com/");

    /// <summary>
    /// The uploads API of the simulation.
    /// </summary>
    public static Uri Uploads { get; } = new("https://uploads.example.com/");

    /// <summary>
    /// The repository, as <c>owner/name</c>.
    /// </summary>
    public string Repository { get; } = repository;

    /// <summary>
    /// The releases by tag.
    /// </summary>
    public Dictionary<string, Release> Releases { get; } = [];

    /// <summary>
    /// Answers a request with a status instead of handling it, when it returns one.
    /// </summary>
    public Func<HttpRequestMessage, HttpStatusCode?> Fail { get; set; } = request => null;

    /// <summary>
    /// The method and the path below the repository of each request, such as <c>POST releases</c>.
    /// </summary>
    public List<string> Requests { get; } = [];

    /// <summary>
    /// The pull requests that generated release notes list, as GitHub writes them. Empty means none was merged.
    /// </summary>
    public string PullRequestNotes { get; set; } = $"## What's Changed\n* Add a widget by @example in https://github.com/{repository}/pull/1\n";

    /// <summary>
    /// The body of each request for generated release notes, with <c>tag_name</c>, <c>target_commitish</c>, and <c>previous_tag_name</c> when it was given.
    /// </summary>
    public List<JsonObject> GeneratedNotesRequests { get; } = [];

    /// <summary>
    /// A client for the simulated repository.
    /// </summary>
    /// <param name="http">An HTTP client that sends requests to this simulation.</param>
    /// <returns>The client.</returns>
    public GitHubClient Client(HttpClient http) => new(http, Repository, "github-token", Api, Uploads);

    /// <inheritdoc/>
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var prefix = $"/repos/{Repository}/";
        var absolute = request.RequestUri!.AbsolutePath;
        if (!absolute.StartsWith(prefix, StringComparison.Ordinal))
        {
            Requests.Add($"{request.Method} {absolute}");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var path = absolute[prefix.Length..];
        Requests.Add($"{request.Method} {path}");
        if (Fail(request) is { } status)
        {
            return new HttpResponseMessage(status);
        }

        var segments = path.Split('/');
        switch (request.Method.Method, segments)
        {
            case ("GET", ["releases", "tags", var tag]):
                return Releases.TryGetValue(tag, out var found) ? Json(found) : new HttpResponseMessage(HttpStatusCode.NotFound);
            case ("POST", ["releases", "generate-notes"]):
                return GenerateNotes(JsonNode.Parse(Body(request))!.AsObject());
            case ("POST", ["releases"]):
                var created = JsonNode.Parse(Body(request))!;
                var release = new Release(++ids, created["tag_name"]!.GetValue<string>(), created["name"]!.GetValue<string>(), created["body"]!.GetValue<string>(), created["make_latest"]?.GetValue<string>() != "false");
                Releases[release.Tag] = release;
                return Json(release, HttpStatusCode.Created);
            case ("PATCH", ["releases", var id]):
                var patch = JsonNode.Parse(Body(request))!;
                var existing = Find(id);
                existing.Name = patch["name"]!.GetValue<string>();
                existing.Body = patch["body"]!.GetValue<string>();
                return Json(existing);
            case ("POST", ["releases", var id, "assets"]):
                var target = Find(id);
                var name = Uri.UnescapeDataString(request.RequestUri.Query["?name=".Length..]);
                var bytes = request.Content!.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
                target.Assets[name] = new Asset(++ids, bytes);
                return new HttpResponseMessage(HttpStatusCode.Created);
            case ("DELETE", ["releases", "assets", var id]):
                foreach (var value in Releases.Values)
                {
                    foreach (var asset in value.Assets.Where(asset => Id(asset.Value.Id) == id).ToList())
                    {
                        value.Assets.Remove(asset.Key);
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));

    // Like GitHub, the notes end with a comparison link, even when no pull request was merged.
    private HttpResponseMessage GenerateNotes(JsonObject request)
    {
        GeneratedNotesRequests.Add(request);
        var tag = request["tag_name"]!.GetValue<string>();
        var previous = request["previous_tag_name"]?.GetValue<string>();
        var comparison = previous is null ? $"commits/{tag}" : $"compare/{previous}...{tag}";
        var notes = (PullRequestNotes.Length > 0 ? $"{PullRequestNotes}\n\n" : string.Empty) + $"**Full Changelog**: https://github.com/{Repository}/{comparison}";
        var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["name"] = tag, ["body"] = notes });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private Release Find(string id) => Releases.Values.Single(value => Id(value.Id) == id);

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static string Body(HttpRequestMessage request) => request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    private static HttpResponseMessage Json(Release release, HttpStatusCode status = HttpStatusCode.OK)
    {
        var assets = release.Assets.Select(asset => new Dictionary<string, object> { ["id"] = asset.Value.Id, ["name"] = asset.Key, ["digest"] = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(asset.Value.Bytes))}" });
        var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = release.Id, ["tag_name"] = release.Tag, ["name"] = release.Name, ["body"] = release.Body, ["assets"] = assets });
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    /// <summary>
    /// A release asset.
    /// </summary>
    /// <param name="Id">The asset ID.</param>
    /// <param name="Bytes">The uploaded contents.</param>
    public sealed record Asset(long Id, byte[] Bytes);

    /// <summary>
    /// A GitHub Release.
    /// </summary>
    /// <param name="id">The release ID.</param>
    /// <param name="tag">The tag.</param>
    /// <param name="name">The title.</param>
    /// <param name="body">The notes.</param>
    /// <param name="latest">Whether the release was created without <c>make_latest</c> set to <c>false</c>.</param>
    public sealed class Release(long id, string tag, string name, string body, bool latest = true)
    {
        /// <summary>
        /// The release ID.
        /// </summary>
        public long Id { get; } = id;

        /// <summary>
        /// The tag.
        /// </summary>
        public string Tag { get; } = tag;

        /// <summary>
        /// The title.
        /// </summary>
        public string Name { get; set; } = name;

        /// <summary>
        /// The notes.
        /// </summary>
        public string Body { get; set; } = body;

        /// <summary>
        /// Whether GitHub may mark the release as the latest. False for a release created with <c>make_latest</c> set to <c>false</c>.
        /// </summary>
        public bool Latest { get; } = latest;

        /// <summary>
        /// The assets by name.
        /// </summary>
        public Dictionary<string, Asset> Assets { get; } = [];
    }
}
