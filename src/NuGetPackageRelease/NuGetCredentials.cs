namespace NuGetPackageRelease;

/// <summary>
/// Finds the nuget.org API key for a push.
/// </summary>
public static class NuGetCredentials
{
    /// <summary>
    /// Returns <c>NUGET_API_KEY</c> when it is set. Otherwise exchanges the GitHub Actions OpenID Connect token for a short-lived key, with <c>NUGET_USER</c> as the nuget.org user that owns the trusted publishing policy.
    /// </summary>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="http">The HTTP client for the GitHub token request.</param>
    /// <param name="nuget">The nuget.org client for the token exchange.</param>
    /// <param name="mask">Hides a key that nuget.org issued, such as in the GitHub Actions log, when given.</param>
    /// <returns>The API key.</returns>
    /// <exception cref="ReleaseException">Neither variable is set, or the exchange failed.</exception>
    public static string ApiKey(Func<string, string?> environment, HttpClient http, NuGetClient nuget, Action<string>? mask = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(nuget);
        if (environment("NUGET_API_KEY") is { Length: > 0 } key)
        {
            return key;
        }

        if (environment("NUGET_USER") is not { Length: > 0 } user)
        {
            throw new ReleaseException("Publishing needs NUGET_USER for trusted publishing, or NUGET_API_KEY.");
        }

        var token = NuGetClient.RequestGitHubToken(http, environment("ACTIONS_ID_TOKEN_REQUEST_URL"), environment("ACTIONS_ID_TOKEN_REQUEST_TOKEN"));
        var exchanged = nuget.ExchangeToken(user, token);

        // The caller hides the key from its logs before anything can print it.
        mask?.Invoke(exchanged);
        return exchanged;
    }

    /// <summary>
    /// Checks the credentials of <see cref="ApiKey"/> without publishing. Trusted publishing exchanges the token, as publishing does, and drops the short-lived key. An API key can only be checked by publishing.
    /// </summary>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="http">The HTTP client for the GitHub token request.</param>
    /// <param name="nuget">The nuget.org client for the token exchange.</param>
    /// <param name="mask">Hides a key that nuget.org issued, such as in the GitHub Actions log, when given.</param>
    /// <returns>What the check found.</returns>
    /// <exception cref="ReleaseException">Neither variable is set, or the exchange failed.</exception>
    public static string Check(Func<string, string?> environment, HttpClient http, NuGetClient nuget, Action<string>? mask = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment("NUGET_API_KEY") is { Length: > 0 })
        {
            return "NUGET_API_KEY is set. nuget.org checks an API key only when a release publishes with it.";
        }

        ApiKey(environment, http, nuget, mask);
        return $"nuget.org exchanged the GitHub OpenID Connect token for an API key of {environment("NUGET_USER")}.";
    }
}
