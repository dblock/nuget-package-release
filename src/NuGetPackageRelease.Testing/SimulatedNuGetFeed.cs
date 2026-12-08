using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace NuGetPackageRelease.Testing;

/// <summary>
/// Simulates nuget.org in process: pushes, the flat container, and the trusted publishing token exchange.
/// Served packages carry a signature entry, as nuget.org adds one to every package it accepts.
/// </summary>
public sealed class SimulatedNuGetFeed : HttpMessageHandler
{
    private readonly Dictionary<(string Id, string Version), int> hidden = [];

    /// <summary>
    /// The push source of the simulated feed.
    /// </summary>
    public static Uri Source { get; } = new("https://feed.example.com/");

    /// <summary>
    /// The flat container of the simulated feed.
    /// </summary>
    public static Uri FlatContainer { get; } = new("https://feed.example.com/flat/");

    /// <summary>
    /// The published packages by lowercase ID and version.
    /// </summary>
    public Dictionary<(string Id, string Version), byte[]> Packages { get; } = [];

    /// <summary>
    /// The published symbol packages by lowercase ID and version.
    /// </summary>
    public Dictionary<(string Id, string Version), byte[]> Symbols { get; } = [];

    /// <summary>
    /// How many version lookups of a pushed package miss it before the flat container lists it, as nuget.org takes a while to index a package.
    /// </summary>
    public int HiddenLookups { get; set; }

    /// <summary>
    /// Answers a push of the named file with a status instead of storing the package, when it returns one.
    /// </summary>
    public Func<string, HttpStatusCode?> PushStatus { get; set; } = fileName => null;

    /// <summary>
    /// Whether the flat container serves package downloads, as it may lag behind its version lists.
    /// </summary>
    public bool ServesDownloads { get; set; } = true;

    /// <summary>
    /// The method and path of each request.
    /// </summary>
    public List<string> Requests { get; } = [];

    /// <summary>
    /// The API key of each push.
    /// </summary>
    public List<string> ApiKeys { get; } = [];

    /// <summary>
    /// A client for the simulated feed.
    /// </summary>
    /// <param name="http">An HTTP client that sends requests to this feed.</param>
    /// <returns>The client.</returns>
    public static NuGetClient Client(HttpClient http) => new(http, Source, FlatContainer);

    /// <summary>
    /// Publishes a package directly, as if an earlier release had pushed it. It is hidden for <see cref="HiddenLookups"/> lookups.
    /// </summary>
    /// <param name="path">The path of a .nupkg or .snupkg file.</param>
    public void Publish(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var key = Identity(bytes);
        (path.EndsWith(".snupkg", StringComparison.Ordinal) ? Symbols : Packages)[key] = bytes;
        hidden[key] = HiddenLookups;
    }

    /// <inheritdoc/>
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = request.RequestUri!.AbsolutePath;
        Requests.Add($"{request.Method} {path}");
        if (request.Method == HttpMethod.Post && path == "/api/v2/token")
        {
            return Json("""{"apiKey":"short-lived"}""");
        }

        if (request.Method == HttpMethod.Put && path is "/api/v2/package" or "/api/v2/symbolpackage")
        {
            if (!request.Headers.TryGetValues("X-NuGet-Client-Version", out var clientVersion) || !Version.TryParse(clientVersion.Single(), out var client) || client < new Version(4, 1, 0))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { ReasonPhrase = "A client version '4.1.0' or higher is required to be able to push packages." };
            }

            ApiKeys.Add(request.Headers.GetValues("X-NuGet-ApiKey").Single());
            var part = ((MultipartFormDataContent)request.Content!).Single();
            var fileName = part.Headers.ContentDisposition!.FileName!.Trim('"');
            if (PushStatus(fileName) is { } status)
            {
                return new HttpResponseMessage(status);
            }

            var bytes = part.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
            var target = path.EndsWith("symbolpackage", StringComparison.Ordinal) ? Symbols : Packages;
            var key = Identity(bytes);
            if (target.ContainsKey(key))
            {
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            }

            target[key] = bytes;
            hidden[key] = HiddenLookups;
            return new HttpResponseMessage(HttpStatusCode.Created);
        }

        var segments = path.StartsWith(FlatContainer.AbsolutePath, StringComparison.Ordinal) ? path[FlatContainer.AbsolutePath.Length..].Split('/') : [];
        if (segments is [var id, "index.json"])
        {
            var versions = Packages.Keys.Where(key => key.Id == id && Visible(key)).Select(key => $"\"{key.Version}\"").ToList();
            return versions.Count == 0 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json($"{{\"versions\":[{string.Join(",", versions)}]}}");
        }

        return ServesDownloads && segments is [var packageId, var version, _] && Packages.TryGetValue((packageId, version), out var package)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Signed(package)) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));

    private bool Visible((string Id, string Version) key)
    {
        if (hidden.GetValueOrDefault(key) <= 0)
        {
            return true;
        }

        hidden[key]--;
        return false;
    }

    private static (string Id, string Version) Identity(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var stream = archive.Entries.Single(entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
        var metadata = XDocument.Load(stream).Root!.Elements().Single(element => element.Name.LocalName == "metadata");
        string Value(string name) => metadata.Elements().Single(element => element.Name.LocalName == name).Value.ToLowerInvariant();
        return (Value("id"), Value("version"));
    }

    private static byte[] Signed(byte[] package)
    {
        using var stream = new MemoryStream();
        stream.Write(package);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var signature = archive.CreateEntry(PackageFile.SignatureEntry).Open();
            signature.Write(Encoding.UTF8.GetBytes("signature"));
        }

        return stream.ToArray();
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
