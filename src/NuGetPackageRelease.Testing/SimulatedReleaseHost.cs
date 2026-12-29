using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Testing;

/// <summary>
/// Simulates the GitHub Releases, workflow artifacts, rulesets, and branch APIs in process for one repository, and the signed storage that downloads redirect to.
/// </summary>
/// <param name="repository">The repository, as <c>owner/name</c>.</param>
public sealed class SimulatedReleaseHost(string repository = SimulatedReleaseHost.DefaultRepository) : HttpMessageHandler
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
    /// The signed storage that artifact and release asset downloads redirect to. It refuses requests with a token.
    /// </summary>
    public static Uri Storage { get; } = new("https://storage.example.com/");

    /// <summary>
    /// The workflow run of <see cref="AddArtifact"/> when none is given.
    /// </summary>
    public const long DefaultRun = 1000;

    /// <summary>
    /// The repository, as <c>owner/name</c>.
    /// </summary>
    public string Repository { get; } = repository;

    /// <summary>
    /// The workflow artifacts.
    /// </summary>
    public List<Artifact> Artifacts { get; } = [];

    /// <summary>
    /// The path of each request to <see cref="Storage"/>, followed by <c>with a token</c> when it had an authorization header.
    /// </summary>
    public List<string> StorageRequests { get; } = [];

    /// <summary>
    /// The releases by tag.
    /// </summary>
    public Dictionary<string, Release> Releases { get; } = [];

    /// <summary>
    /// The rulesets of the repository and its organization.
    /// </summary>
    public List<Ruleset> Rulesets { get; } = [];

    /// <summary>
    /// The default branch, which <c>~DEFAULT_BRANCH</c> in a ruleset matches.
    /// </summary>
    public string DefaultBranch { get; set; } = "master";

    /// <summary>
    /// The branches that have classic branch protection.
    /// </summary>
    public HashSet<string> ProtectedBranches { get; } = [];

    /// <summary>
    /// The pull requests, oldest first.
    /// </summary>
    public List<PullRequest> PullRequests { get; } = [];

    /// <summary>
    /// Whether GitHub Actions may create pull requests, or null when the token cannot read the setting. Only false refuses a pull request.
    /// </summary>
    public bool? ActionsMayCreatePullRequests { get; set; } = true;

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

    /// <summary>
    /// Adds an artifact to a workflow run.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="zip">The contents, a ZIP.</param>
    /// <param name="run">The workflow run.</param>
    /// <returns>The artifact, whose properties can be changed to simulate failures.</returns>
    public Artifact AddArtifact(string name, byte[] zip, long run = DefaultRun)
    {
        var artifact = new Artifact(++ids, name, zip, run);
        Artifacts.Add(artifact);
        return artifact;
    }

    /// <summary>
    /// Adds a published or draft release.
    /// </summary>
    /// <param name="tag">The tag.</param>
    /// <param name="draft">Whether the release is a draft.</param>
    /// <returns>The release.</returns>
    public Release AddRelease(string tag, bool draft = false)
    {
        var release = new Release(++ids, tag, tag, string.Empty) { Draft = draft };
        Releases[tag] = release;
        return release;
    }

    /// <summary>
    /// Adds an active ruleset that the token cannot bypass.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="target"><c>branch</c> or <c>tag</c>.</param>
    /// <param name="include">The ref patterns it applies to, such as <c>refs/heads/master</c>, <c>refs/tags/v*</c>, or <c>~ALL</c>.</param>
    /// <param name="rules">The rule types, such as <c>pull_request</c> or <c>creation</c>.</param>
    /// <returns>The ruleset, whose properties can be changed.</returns>
    public Ruleset AddRuleset(string name, string target, IReadOnlyList<string> include, params string[] rules)
    {
        var ruleset = new Ruleset(++ids, name, target, include, rules);
        Rulesets.Add(ruleset);
        return ruleset;
    }

    /// <summary>
    /// Opens a pull request.
    /// </summary>
    /// <param name="head">The branch with the changes.</param>
    /// <param name="branch">The branch it goes to.</param>
    /// <param name="title">The title.</param>
    /// <param name="body">The description.</param>
    /// <param name="headRepository">The repository of the branch with the changes, or null for this repository.</param>
    /// <returns>The pull request, whose state can be changed.</returns>
    public PullRequest AddPullRequest(string head, string branch, string title = "A change", string body = "", string? headRepository = null)
    {
        var pull = new PullRequest(PullRequests.Count + 1, Repository, headRepository ?? Repository, head, branch, title, body);
        PullRequests.Add(pull);
        return pull;
    }

    /// <summary>
    /// Attaches a file to a release.
    /// </summary>
    /// <param name="release">The release.</param>
    /// <param name="name">The file name.</param>
    /// <param name="bytes">The contents.</param>
    /// <returns>The asset.</returns>
    public Asset AddAsset(Release release, string name, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(release);
        var asset = new Asset(++ids, bytes);
        release.Assets[name] = asset;
        return asset;
    }

    /// <inheritdoc/>
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri!.Host == Storage.Host)
        {
            return FromStorage(request);
        }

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
            case ("GET", ["rules", "branches", ..]):
                // Like GitHub, the branch rules come from the active branch rulesets that match the branch.
                var reference = $"refs/heads/{Uri.UnescapeDataString(string.Join('/', segments[2..]))}";
                return Page(request, Rulesets.Where(ruleset => ruleset.Target == "branch" && ruleset.Enforcement == "active" && ruleset.Matches(reference, DefaultBranch))
                    .SelectMany(ruleset => ruleset.Rules.Select(rule => (object)new Dictionary<string, object>(ruleset.Rule(rule)) { ["ruleset_id"] = ruleset.Id })), items => items);
            case ("GET", ["pulls"]):
                var filter = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
                return Page(request, PullRequests.Where(pull => (filter["state"] ?? "open") is var state && (state == "all" || state == "open" == (pull.State == "open")) && filter["head"] is var head && (head is null || head == $"{pull.HeadRepository.Split('/')[0]}:{pull.Head}")).Reverse().Select(pull => (object)pull.Json(request.Headers.TryGetValues("X-GitHub-Api-Version", out var versions) && versions.Single() == "2022-11-28")), items => items);
            case ("POST", ["pulls"]):
                if (ActionsMayCreatePullRequests == false)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{\"message\": \"GitHub Actions is not permitted to create or approve pull requests.\"}", Encoding.UTF8, "application/json") };
                }

                var proposed = JsonNode.Parse(Body(request))!;
                var opened = AddPullRequest(proposed["head"]!.GetValue<string>(), proposed["base"]!.GetValue<string>(), proposed["title"]!.GetValue<string>(), proposed["body"]!.GetValue<string>());
                return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent(JsonSerializer.Serialize(opened.Json(hasMergeCommit: false)), Encoding.UTF8, "application/json") };
            case ("GET", ["actions", "permissions", "workflow"]):
                return ActionsMayCreatePullRequests is { } allowed ? JsonBody(new Dictionary<string, object> { ["can_approve_pull_request_reviews"] = allowed }) : new HttpResponseMessage(HttpStatusCode.Forbidden);
            case ("GET", ["rulesets"]):
                var targets = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["targets"]?.Split(',') ?? ["branch", "tag"];
                return Page(request, Rulesets.Where(ruleset => targets.Contains(ruleset.Target)).Select(ruleset => (object)new Dictionary<string, object> { ["id"] = ruleset.Id, ["name"] = ruleset.Name }), items => items);
            case ("GET", ["rulesets", var id]):
                return Rulesets.FirstOrDefault(ruleset => Id(ruleset.Id) == id) is { } ruleset ? JsonBody(ruleset.Json()) : new HttpResponseMessage(HttpStatusCode.NotFound);
            case ("GET", ["branches", ..]):
                var branch = Uri.UnescapeDataString(string.Join('/', segments[1..]));
                return JsonBody(new Dictionary<string, object> { ["name"] = branch, ["protected"] = ProtectedBranches.Contains(branch) });
            case ("GET", ["git", "ref", "tags", var pushed]):
                // It does not see pushes, so every tag is there. Fail makes one missing.
                return JsonBody(new Dictionary<string, object> { ["ref"] = $"refs/tags/{Uri.UnescapeDataString(pushed)}" });
            case ("GET", ["releases", "tags", var tag]):
                // Like GitHub, the tag lookup finds only published releases.
                return Releases.TryGetValue(Uri.UnescapeDataString(tag), out var found) && !found.Draft ? Json(found) : new HttpResponseMessage(HttpStatusCode.NotFound);
            case ("GET", ["actions", "runs", var run, "artifacts"]):
                return Page(request, Artifacts.Where(artifact => Id(artifact.ListedRun) == run).Select(artifact => (object)ArtifactJson(artifact)), items => new Dictionary<string, object> { ["total_count"] = items.Count, ["artifacts"] = items });
            case ("GET", ["actions", "artifacts", var id]):
                return Artifacts.FirstOrDefault(artifact => Id(artifact.Id) == id) is { } stored ? JsonBody(ArtifactJson(stored)) : new HttpResponseMessage(HttpStatusCode.NotFound);
            case ("GET", ["actions", "artifacts", var id, "zip"]):
                return Artifacts.Any(artifact => Id(artifact.Id) == id) ? Redirect($"artifacts/{id}") : new HttpResponseMessage(HttpStatusCode.NotFound);
            case ("DELETE", ["releases", var id]):
                if (Releases.Values.FirstOrDefault(value => Id(value.Id) == id) is not { } deleted)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                Releases.Remove(deleted.Tag);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ("GET", ["releases", var id, "assets"]):
                return Page(request, Find(id).Assets.Select(asset => (object)AssetJson(asset.Key, asset.Value)), items => items);
            case ("GET", ["releases", "assets", var id]):
                return request.Headers.Accept.ToString() == "application/octet-stream" && Releases.Values.Any(value => value.Assets.Values.Any(asset => Id(asset.Id) == id))
                    ? Redirect($"assets/{id}")
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            case ("POST", ["releases", "generate-notes"]):
                return GenerateNotes(JsonNode.Parse(Body(request))!.AsObject());
            case ("POST", ["releases"]):
                var created = JsonNode.Parse(Body(request))!;
                var release = new Release(++ids, created["tag_name"]!.GetValue<string>(), created["name"]!.GetValue<string>(), created["body"]!.GetValue<string>(), created["make_latest"]?.GetValue<string>() != "false") { Prerelease = created["prerelease"]?.GetValue<bool>() == true };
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

    private static HttpResponseMessage JsonBody(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Redirect(string path)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(Storage, $"{path}?signature=example");
        return response;
    }

    // Lists one page of items as GitHub does, with per_page and page in the query.
    private static HttpResponseMessage Page(HttpRequestMessage request, IEnumerable<object> items, Func<List<object>, object> wrap)
    {
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var size = int.Parse(query["per_page"] ?? "30", CultureInfo.InvariantCulture);
        var page = int.Parse(query["page"] ?? "1", CultureInfo.InvariantCulture);
        var body = JsonSerializer.Serialize(wrap([.. items.Skip((page - 1) * size).Take(size)]));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private HttpResponseMessage FromStorage(HttpRequestMessage request)
    {
        var token = request.Headers.Authorization is null ? string.Empty : " with a token";
        StorageRequests.Add($"{request.RequestUri!.AbsolutePath}{token}");
        if (token.Length > 0)
        {
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        var bytes = request.RequestUri.AbsolutePath.Split('/') switch
        {
            ["", "artifacts", var id] => Artifacts.FirstOrDefault(artifact => Id(artifact.Id) == id)?.Bytes,
            ["", "assets", var id] => Releases.Values.SelectMany(value => value.Assets.Values).FirstOrDefault(asset => Id(asset.Id) == id)?.Bytes,
            _ => null,
        };
        return bytes is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }

    private static Dictionary<string, object?> ArtifactJson(Artifact artifact) => new()
    {
        ["id"] = artifact.Id,
        ["name"] = artifact.Name,
        ["size_in_bytes"] = artifact.Size,
        ["expired"] = artifact.Expired,
        ["digest"] = artifact.Digest,
        ["workflow_run"] = new Dictionary<string, object> { ["id"] = artifact.Run },
    };

    private static Dictionary<string, object?> AssetJson(string name, Asset asset) => new()
    {
        ["id"] = asset.Id,
        ["name"] = name,
        ["size"] = asset.Bytes.Length,
        ["state"] = asset.State,
        ["digest"] = asset.Digest ?? $"sha256:{Convert.ToHexStringLower(SHA256.HashData(asset.Bytes))}",
    };

    private Release Find(string id) => Releases.Values.Single(value => Id(value.Id) == id);

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static string Body(HttpRequestMessage request) => request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    private static HttpResponseMessage Json(Release release, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(ReleaseJson(release)), Encoding.UTF8, "application/json") };

    private static Dictionary<string, object> ReleaseJson(Release release) => new()
    {
        ["id"] = release.Id,
        ["tag_name"] = release.Tag,
        ["name"] = release.Name,
        ["body"] = release.Body,
        ["draft"] = release.Draft,
        ["prerelease"] = release.Prerelease,
        ["assets"] = release.Assets.Select(asset => AssetJson(asset.Key, asset.Value)).ToList(),
    };

    /// <summary>
    /// A release asset.
    /// </summary>
    /// <param name="Id">The asset ID.</param>
    /// <param name="Bytes">The uploaded contents.</param>
    public sealed record Asset(long Id, byte[] Bytes)
    {
        /// <summary>
        /// The upload state that GitHub reports.
        /// </summary>
        public string State { get; set; } = "uploaded";

        /// <summary>
        /// The digest that GitHub reports, or null for the SHA-256 of <see cref="Bytes"/>.
        /// </summary>
        public string? Digest { get; set; }
    }

    /// <summary>
    /// A workflow artifact.
    /// </summary>
    /// <param name="id">The artifact ID.</param>
    /// <param name="name">The name.</param>
    /// <param name="bytes">The ZIP.</param>
    /// <param name="run">The workflow run that uploaded it.</param>
    public sealed class Artifact(long id, string name, byte[] bytes, long run)
    {
        /// <summary>
        /// The artifact ID.
        /// </summary>
        public long Id { get; } = id;

        /// <summary>
        /// The name.
        /// </summary>
        public string Name { get; } = name;

        /// <summary>
        /// The ZIP that a download returns.
        /// </summary>
        public byte[] Bytes { get; } = bytes;

        /// <summary>
        /// The workflow run that the listing reports.
        /// </summary>
        public long Run { get; set; } = run;

        /// <summary>
        /// The workflow run whose listing includes the artifact.
        /// </summary>
        public long ListedRun { get; set; } = run;

        /// <summary>
        /// The size that the listing reports.
        /// </summary>
        public long Size { get; set; } = bytes.Length;

        /// <summary>
        /// Whether the listing reports the artifact as expired.
        /// </summary>
        public bool Expired { get; set; }

        /// <summary>
        /// The digest that the listing reports, or null for none.
        /// </summary>
        public string? Digest { get; set; } = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";
    }

    /// <summary>
    /// A ruleset.
    /// </summary>
    /// <param name="id">The ruleset ID.</param>
    /// <param name="name">The name.</param>
    /// <param name="target"><c>branch</c> or <c>tag</c>.</param>
    /// <param name="include">The ref patterns it applies to.</param>
    /// <param name="rules">The rule types.</param>
    public sealed class Ruleset(long id, string name, string target, IReadOnlyList<string> include, IReadOnlyList<string> rules)
    {
        /// <summary>
        /// The ruleset ID.
        /// </summary>
        public long Id { get; } = id;

        /// <summary>
        /// The name.
        /// </summary>
        public string Name { get; } = name;

        /// <summary>
        /// <c>branch</c> or <c>tag</c>.
        /// </summary>
        public string Target { get; } = target;

        /// <summary>
        /// The ref patterns it applies to.
        /// </summary>
        public IReadOnlyList<string> Include { get; } = include;

        /// <summary>
        /// The ref patterns it does not apply to.
        /// </summary>
        public IReadOnlyList<string> Exclude { get; set; } = [];

        /// <summary>
        /// The rule types.
        /// </summary>
        public IReadOnlyList<string> Rules { get; } = rules;

        /// <summary>
        /// <c>active</c>, <c>evaluate</c>, or <c>disabled</c>.
        /// </summary>
        public string Enforcement { get; set; } = "active";

        /// <summary>
        /// The parameters of a rule type, such as <c>do_not_enforce_on_create</c> of <c>required_status_checks</c>.
        /// </summary>
        public Dictionary<string, object> Parameters { get; } = [];

        /// <summary>
        /// Whether the token can bypass the ruleset: <c>always</c>, <c>pull_requests_only</c>, <c>never</c>, or <c>exempt</c>.
        /// </summary>
        public string CurrentUserCanBypass { get; set; } = "never";

        internal bool Matches(string reference, string defaultBranch)
        {
            bool Match(string pattern) => pattern == "~ALL" || (pattern == "~DEFAULT_BRANCH" && reference == $"refs/heads/{defaultBranch}") || Glob(pattern, reference);
            return Include.Any(Match) && !Exclude.Any(Match);
        }

        internal Dictionary<string, object> Json() => new()
        {
            ["id"] = Id,
            ["name"] = Name,
            ["target"] = Target,
            ["enforcement"] = Enforcement,
            ["current_user_can_bypass"] = CurrentUserCanBypass,
            ["conditions"] = new Dictionary<string, object> { ["ref_name"] = new Dictionary<string, object> { ["include"] = Include, ["exclude"] = Exclude } },
            ["rules"] = Rules.Select(Rule),
        };

        internal Dictionary<string, object> Rule(string type) =>
            Parameters.TryGetValue(type, out var parameters) ? new() { ["type"] = type, ["parameters"] = parameters } : new() { ["type"] = type };

        // Like fnmatch in GitHub rulesets, * stays within a path segment and ** crosses segments.
        private static bool Glob(string pattern, string reference) =>
            System.Text.RegularExpressions.Regex.IsMatch(reference, "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal).Replace(@"\?", "[^/]", StringComparison.Ordinal) + "$");
    }

    /// <summary>
    /// A pull request.
    /// </summary>
    /// <param name="number">The number.</param>
    /// <param name="repository">The repository, as <c>owner/name</c>.</param>
    /// <param name="headRepository">The repository of the branch with the changes.</param>
    /// <param name="head">The branch with the changes.</param>
    /// <param name="branch">The branch it goes to.</param>
    /// <param name="title">The title.</param>
    /// <param name="body">The description.</param>
    public sealed class PullRequest(int number, string repository, string headRepository, string head, string branch, string title, string body)
    {
        /// <summary>
        /// The number.
        /// </summary>
        public int Number { get; } = number;

        /// <summary>
        /// The web address.
        /// </summary>
        public string Url { get; } = $"https://github.com/{repository}/pull/{number}";

        /// <summary>
        /// The repository of the branch with the changes.
        /// </summary>
        public string HeadRepository { get; } = headRepository;

        /// <summary>
        /// The branch with the changes.
        /// </summary>
        public string Head { get; } = head;

        /// <summary>
        /// The branch it goes to.
        /// </summary>
        public string Base { get; set; } = branch;

        /// <summary>
        /// The title.
        /// </summary>
        public string Title { get; } = title;

        /// <summary>
        /// The description.
        /// </summary>
        public string Body { get; } = body;

        /// <summary>
        /// <c>open</c>, <c>merged</c>, or <c>closed</c>.
        /// </summary>
        public string State { get; set; } = "open";

        /// <summary>
        /// The last commit that the merge added to the branch. As on GitHub, only version 2022-11-28 of the API returns it.
        /// </summary>
        public string? MergeCommit { get; set; }

        internal Dictionary<string, object?> Json(bool hasMergeCommit) => new()
        {
            ["number"] = Number,
            ["html_url"] = Url,
            ["state"] = State == "open" ? "open" : "closed",
            ["merged_at"] = State == "merged" ? "2026-12-08T00:00:00Z" : null,
            ["merge_commit_sha"] = hasMergeCommit ? MergeCommit : null,
            ["title"] = Title,
            ["body"] = Body,
            ["head"] = new Dictionary<string, object> { ["ref"] = Head, ["repo"] = new Dictionary<string, object> { ["full_name"] = HeadRepository } },
            ["base"] = new Dictionary<string, object> { ["ref"] = Base },
        };
    }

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
        /// Whether the release is a draft, which the tag lookup does not find.
        /// </summary>
        public bool Draft { get; set; }

        /// <summary>
        /// Whether the release was created as a prerelease.
        /// </summary>
        public bool Prerelease { get; set; }

        /// <summary>
        /// The assets by name.
        /// </summary>
        public Dictionary<string, Asset> Assets { get; } = [];
    }
}
