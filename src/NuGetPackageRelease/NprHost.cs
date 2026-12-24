namespace NuGetPackageRelease;

/// <summary>
/// What the command line reads from and talks to. Tests replace these to run a release without nuget.org or GitHub.
/// </summary>
public sealed record NprHost
{
    /// <summary>
    /// Reads an environment variable.
    /// </summary>
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>
    /// The directory that relative paths start from.
    /// </summary>
    public string WorkingDirectory { get; init; } = Directory.GetCurrentDirectory();

    /// <summary>
    /// Runs <c>git</c>, <c>dotnet</c>, <c>gh</c>, and the validation commands.
    /// </summary>
    public ProcessRunner Runner { get; init; } = new();

    /// <summary>
    /// The HTTP client for nuget.org, the token exchange, and GitHub. It defaults to one client shared by every host, which is never disposed.
    /// </summary>
    public HttpClient Http { get; init; } = SharedHttp;

    private static readonly HttpClient SharedHttp = new();

    // Downloads follow redirects themselves, so that a token never reaches signed storage and every hop stays on HTTPS.
    private static readonly HttpClient SharedDownloadHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    /// <summary>
    /// The HTTP client for downloads: <see cref="Http"/>, or for the shared default a client that does not follow redirects by itself.
    /// </summary>
    internal HttpClient DownloadHttp => ReferenceEquals(Http, SharedHttp) ? SharedDownloadHttp : Http;

    // Registry requests carry logins, so they use no proxy and never follow a redirect, and large layers take a while.
    private static readonly HttpClient SharedRegistryHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>
    /// The HTTP client for container registries: <see cref="Http"/>, or for the shared default a client that does not follow redirects.
    /// </summary>
    internal HttpClient RegistryHttp => ReferenceEquals(Http, SharedHttp) ? SharedRegistryHttp : Http;

    /// <summary>
    /// The nuget.org push source.
    /// </summary>
    public Uri NuGetSource { get; init; } = NuGetClient.NuGetOrgSource;

    /// <summary>
    /// The nuget.org flat container.
    /// </summary>
    public Uri NuGetFlatContainer { get; init; } = NuGetClient.NuGetOrgFlatContainer;

    /// <summary>
    /// The GitHub REST API.
    /// </summary>
    public Uri GitHubApi { get; init; } = GitHubClient.GitHubApi;

    /// <summary>
    /// The GitHub uploads API.
    /// </summary>
    public Uri GitHubUploads { get; init; } = GitHubClient.GitHubUploads;

    /// <summary>
    /// The command that prints the token of a signed-in <c>gh</c>.
    /// </summary>
    public IReadOnlyList<string> GhAuthToken { get; init; } = GitHubClient.GhAuthToken;

    /// <summary>
    /// The command that checks the build provenance attestation of a file, before the file, <c>--repo OWNER/REPO</c> and <c>--cert-identity-regex</c> with the workflows that may sign.
    /// </summary>
    public IReadOnlyList<string> GhAttestationVerify { get; init; } = ["gh", "attestation", "verify"];

    /// <summary>
    /// The sources the consumer check uses for dependencies outside the release.
    /// </summary>
    public IReadOnlyList<string> ConsumerSources { get; init; } = PackageConsumer.NuGetOrg;

    /// <summary>
    /// The clock, for the changelog date.
    /// </summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Waits between verification attempts.
    /// </summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

    /// <summary>
    /// The hooks, for a project runner with its own release code.
    /// </summary>
    public LifecycleHooks Hooks { get; init; } = new();
}
