using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// Removes user names, passwords, and tokens from the URLs in a text.
/// </summary>
internal static partial class UrlCredentials
{
    /// <summary>
    /// Removes the user information and the secret parameters of every URL, also of one that a package URL or a parameter contains in encoded form.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The same text when it has no credentials.</returns>
    public static string Remove(string text) =>
        Parameters().Replace(UserInformation().Replace(text, string.Empty), match =>
        {
            var kept = match.Groups["list"].Value.Split('&').Where(parameter => !Secret().IsMatch(Uri.UnescapeDataString(parameter.Split('=')[0]))).Select(Nested);
            var list = string.Join('&', kept);
            return list.Length == 0 ? string.Empty : match.Groups["start"].Value + list;
        });

    private static string Nested(string parameter)
    {
        var separator = parameter.IndexOf('=', StringComparison.Ordinal);
        if (separator < 0)
        {
            return parameter;
        }

        var value = Uri.UnescapeDataString(parameter[(separator + 1)..]);
        var clean = Remove(value);
        return clean == value ? parameter : $"{parameter[..separator]}={Uri.EscapeDataString(clean)}";
    }

    // A password can contain an unencoded @, so the host starts after the last @ before the path.
    [GeneratedRegex("""(?<=://)[^/?#\s"'<>]*@""")]
    private static partial Regex UserInformation();

    // The parameters of a query or a fragment, in any text.
    [GeneratedRegex("""(?<start>[?#])(?<list>[^#\s"'<>=]+=[^#\s"'<>]*)""")]
    private static partial Regex Parameters();

    [GeneratedRegex(@"^((.*[-_.])?(user|login|pwd|pass|pat|sig|key|auth)|.*(username|passwd|password|passphrase|token|secret|signature|credentials?|authorization|(api|access|account|private|subscription)key(id)?))$", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
}
