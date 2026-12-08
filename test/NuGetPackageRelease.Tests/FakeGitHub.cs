using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Simulates the GitHub Releases API in process for one repository.
/// </summary>
public sealed class FakeGitHub : HttpMessageHandler
{
    public const string Repository = "example/widget";

    private long ids;

    public static Uri Api { get; } = new("https://api.example.com/");

    public static Uri Uploads { get; } = new("https://uploads.example.com/");

    public Dictionary<string, Release> Releases { get; } = [];

    /// <summary>
    /// Answers a request with a status instead of handling it, when it returns one.
    /// </summary>
    public Func<HttpRequestMessage, HttpStatusCode?> Fail { get; set; } = request => null;

    public List<string> Requests { get; } = [];

    public GitHubClient Client(HttpClient http) => new(http, Repository, "github-token", Api, Uploads);

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath["/repos/example/widget/".Length..];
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
            case ("POST", ["releases"]):
                var created = JsonNode.Parse(Body(request))!;
                var release = new Release(++ids, created["tag_name"]!.GetValue<string>(), created["name"]!.GetValue<string>(), created["body"]!.GetValue<string>());
                Releases[release.Tag] = release;
                return Json(release, HttpStatusCode.Created);
            case ("PATCH", ["releases", var id]):
                var patch = JsonNode.Parse(Body(request))!;
                var existing = Releases.Values.Single(value => value.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == id);
                existing.Name = patch["name"]!.GetValue<string>();
                existing.Body = patch["body"]!.GetValue<string>();
                return Json(existing);
            case ("POST", ["releases", var id, "assets"]):
                var target = Releases.Values.Single(value => value.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == id);
                var name = Uri.UnescapeDataString(request.RequestUri.Query["?name=".Length..]);
                var bytes = request.Content!.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
                target.Assets[name] = (++ids, bytes);
                return new HttpResponseMessage(HttpStatusCode.Created);
            case ("DELETE", ["releases", "assets", var id]):
                foreach (var value in Releases.Values)
                {
                    foreach (var asset in value.Assets.Where(asset => asset.Value.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == id).ToList())
                    {
                        value.Assets.Remove(asset.Key);
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));

    private static string Body(HttpRequestMessage request) => request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    private static HttpResponseMessage Json(Release release, HttpStatusCode status = HttpStatusCode.OK)
    {
        var assets = release.Assets.Select(asset => new Dictionary<string, object> { ["id"] = asset.Value.Id, ["name"] = asset.Key, ["digest"] = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(asset.Value.Bytes))}" });
        var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = release.Id, ["tag_name"] = release.Tag, ["name"] = release.Name, ["body"] = release.Body, ["assets"] = assets });
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    public sealed class Release(long id, string tag, string name, string body)
    {
        public long Id { get; } = id;

        public string Tag { get; } = tag;

        public string Name { get; set; } = name;

        public string Body { get; set; } = body;

        public Dictionary<string, (long Id, byte[] Bytes)> Assets { get; } = [];
    }
}
