namespace NuGetPackageRelease;

/// <summary>
/// How npr logs in to a container registry.
/// </summary>
public enum ContainerAuth
{
    /// <summary>
    /// Written <c>github-token</c>, the default: <c>GITHUB_ACTOR</c> with <c>GH_TOKEN</c> or <c>GITHUB_TOKEN</c>. It is only for <c>ghcr.io</c>.
    /// </summary>
    GitHubToken,

    /// <summary>
    /// Written <c>variables</c>: the environment variables that <c>username-variable</c> and <c>token-variable</c> name.
    /// </summary>
    Variables,
}

/// <summary>
/// One entry of the <c>containers</c> of <c>npr.json</c>: a registry repository that gets the images of a release.
/// </summary>
public sealed record ContainerSettings
{
    /// <summary>
    /// The registry host, such as <c>ghcr.io</c>.
    /// </summary>
    public required string Registry { get; init; }

    /// <summary>
    /// The repository in the registry, such as <c>owner/widget</c>.
    /// </summary>
    public required string Repository { get; init; }

    /// <summary>
    /// Globs over release asset names that select the image files, one per platform.
    /// </summary>
    public required IReadOnlyList<string> Images { get; init; }

    /// <summary>
    /// How npr logs in.
    /// </summary>
    public ContainerAuth Auth { get; init; } = ContainerAuth.GitHubToken;

    /// <summary>
    /// The environment variable with the user name, for <see cref="ContainerAuth.Variables"/>.
    /// </summary>
    public string? UsernameVariable { get; init; }

    /// <summary>
    /// The environment variable with the token or password, for <see cref="ContainerAuth.Variables"/>.
    /// </summary>
    public string? TokenVariable { get; init; }

    /// <summary>
    /// The registry and the repository, such as <c>ghcr.io/owner/widget</c>.
    /// </summary>
    public string Name => $"{Registry}/{Repository}";

    // The GitHub token must not reach a registry that GitHub doesn't run.
    internal void CheckLogin(string setting)
    {
        if (Auth == ContainerAuth.GitHubToken && !string.Equals(Registry, "ghcr.io", StringComparison.OrdinalIgnoreCase))
        {
            throw new ReleaseException($"{setting} can't use \"github-token\" with {Registry}, because it is only for ghcr.io. Set \"auth\": \"variables\".");
        }
    }
}
