using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// Removes user names, passwords, and tokens from the URLs in a text.
/// </summary>
internal static partial class UrlCredentials
{
    // Each level is a URL in a parameter of the one before.
    private const int MaximumDepth = 8;

    // Each parameter is compared with those after it.
    private const int MaximumParameters = 1000;

    private const int Timeout = 5000;

    /// <summary>
    /// Removes the user information and the secret parameters of every URL, also of one that a package URL or a parameter contains in encoded form.
    /// When nothing says where a password ends, the rest of the URL is removed too.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The same text when it has no credentials.</returns>
    /// <exception cref="ReleaseException">The text takes too long to search.</exception>
    public static string Remove(string text) => InTime(() => Remove(text, 0));

    /// <summary>
    /// Whether a URL can have a password or token that <see cref="Remove(string)" /> does not remove, most often because nothing says where it ends, such as in <c>https://user:pa/ss@example.com</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="false" /> when what follows the colon is a port, and no later @ can end a password.</returns>
    /// <exception cref="ReleaseException">The text takes too long to search.</exception>
    public static bool IsAmbiguous(string text) => InTime(() => IsAmbiguous(text, 0) || HasRemains(Remove(text, 0)));

    private static T InTime<T>(Func<T> search)
    {
        try
        {
            return search();
        }
        catch (RegexMatchTimeoutException exception)
        {
            // The message of the exception has the text.
            throw new ReleaseException($"A text of {exception.Input.Length} characters takes too long to search for passwords in URLs.");
        }
    }

    private static string Remove(string text, int depth)
    {
        var clean = new StringBuilder();
        text = Ambiguous().Replace(text, string.Empty);
        var end = 0;
        foreach (Match match in Parameters().Matches(text))
        {
            clean.Append(RemoveOutside(text[end..match.Index], depth));
            var parameters = Split(match);
            var kept = parameters.Where((parameter, index) => parameters.Count <= MaximumParameters && !IsSecret(parameter) && !IsAmbiguousParameter(parameters, index, depth)).Select(parameter => Nested(parameter, depth));
            var list = string.Join('&', kept);
            clean.Append(list.Length == 0 ? string.Empty : match.Groups["start"].Value + list);
            end = match.Index + match.Length;
        }

        return clean.Append(RemoveOutside(text[end..], depth)).ToString();
    }

    private static bool IsAmbiguous(string text, int depth) =>
        depth > MaximumDepth
        || Ambiguous().IsMatch(text)
        || SecondEnd().IsMatch(text)
        || Parameters().Matches(text).Select(Split).Any(parameters => parameters.Count > MaximumParameters || parameters.Where((parameter, index) => IsSecret(parameter) ? IsRestOfPassword(parameters, index) : IsAmbiguousParameter(parameters, index, depth)).Any())
        || EncodedUrl().Matches(Parameters().Replace(text, " ")).Any(match => IsAmbiguous(Uri.UnescapeDataString(match.Value), depth + 1));

    // In a plain URL, only the characters themselves end the user information. Their encoded forms are part of it.
    private static string RemoveOutside(string text, int depth) =>
        EncodedUrl().Replace(UserInformation().Replace(text, string.Empty), match =>
        {
            // What follows an unencoded separator is not part of the encoded URL.
            var length = match.Value.AsSpan(match.Groups["start"].Length).IndexOfAny('/', '?', '#');
            var encoded = length < 0 ? match.Value : match.Value[..(match.Groups["start"].Length + length)];
            var url = Uri.UnescapeDataString(encoded);
            var clean = depth < MaximumDepth ? Remove(url, depth + 1) : string.Empty;
            return clean == url ? match.Value : Uri.EscapeDataString(clean) + match.Value[encoded.Length..];
        });

    // A part without a name belongs to the value before it, which can be a URL with an unencoded & in its password.
    private static List<string> Split(Match match)
    {
        var parameters = new List<string>();
        foreach (var part in match.Groups["list"].Value.Split('&'))
        {
            if (parameters.Count > 0 && !part.Contains('=', StringComparison.Ordinal))
            {
                parameters[^1] += $"&{part}";
            }
            else
            {
                parameters.Add(part);
            }
        }

        return parameters;
    }

    private static bool IsSecret(string parameter) => Secret().IsMatch(Uri.UnescapeDataString(parameter.Split('=', '&')[0]));

    // A secret parameter is removed, but if its name is part of the password of a URL before it, the first part would stay.
    private static bool IsRestOfPassword(List<string> parameters, int index) =>
        Uri.UnescapeDataString(parameters[index]).Contains('@', StringComparison.Ordinal)
        && parameters.Take(index).Any(parameter => Uri.UnescapeDataString(parameter).Contains("//", StringComparison.Ordinal));

    // Looks for credentials in clean text, in every reading of it. Anything that can be the end of a password after a colon counts.
    private static bool HasRemains(string text)
    {
        if (PasswordWithSpace().IsMatch(text))
        {
            return true;
        }

        // Each level of encoding is one more reading.
        var all = text;
        for (var level = 0; level <= MaximumDepth; level++)
        {
            text = text.Replace('\\', '/');
            all = all.Replace('\\', '/');
            if (HasPassword(text) || HasPassword(WebUtility.HtmlDecode(text)) || Word().Matches(all).Any(word => HasSecretParameter(word.Value)))
            {
                return true;
            }

            var next = Decode(PlainUrl().Replace(text, string.Empty));
            var nextAll = Decode(all);
            if (next == text && nextAll == all)
            {
                return false;
            }

            (text, all) = (next, nextAll);
        }

        return true;
    }

    // Encoded spaces and quotes do not end a URL.
    private static string Decode(string text) => Uri.UnescapeDataString(EncodedSpaceOrQuote().Replace(WebUtility.HtmlDecode(text), "_"));

    private static bool HasPassword(string text) => Word().Matches(text).Any(word => IsUrlWithPassword(word.Value));

    private static bool IsUrlWithPassword(string word) =>
        UrlStart().Match(word) is { Success: true } url
        && PasswordStart().Match(word, url.Index + url.Length) is { Success: true } colon
        && PasswordEnd().IsMatch(word, colon.Index);

    private static bool HasSecretParameter(string word) =>
        UrlStart().Match(word) is { Success: true } url
        && Parameter().Matches(word, url.Index).Any(parameter => parameter.Groups["name"].Value.Split('[', ']').Any(name => Secret().IsMatch(name)));

    private static string Value(string parameter) => parameter[(parameter.IndexOf('=', StringComparison.Ordinal) + 1)..];

    private static bool IsAmbiguousParameter(List<string> parameters, int index, int depth)
    {
        // A value should be encoded once more than the URL that it contains. If it is not, both readings must find the same user information.
        var value = Value(parameters[index]);
        var url = Uri.UnescapeDataString(value);
        var plain = UserInformation().Replace(value, string.Empty);
        return (plain != value && Uri.UnescapeDataString(plain) != UserInformation().Replace(url, string.Empty))
            || (Unfinished().IsMatch(url) && parameters.Skip(index + 1).Any(next => Uri.UnescapeDataString(next).Contains('@', StringComparison.Ordinal)))
            || WithoutScheme().IsMatch($"{parameters[index][..^value.Length]}{url}")
            || IsAmbiguous(url, depth + 1);
    }

    private static string Nested(string parameter, int depth)
    {
        var value = Value(parameter);
        var url = Uri.UnescapeDataString(value);
        var clean = Remove(url, depth + 1);
        if (clean == url)
        {
            return parameter;
        }

        // A value that was not encoded stays so.
        var plain = UserInformation().Replace(value, string.Empty);
        return parameter[..^value.Length] + (Uri.UnescapeDataString(plain) == clean ? plain : Uri.EscapeDataString(clean));
    }

    // A password can contain an unencoded @, so the host starts after the last @ before the path. The digest of an image is not a host.
    // Some encoders keep single quotes.
    [GeneratedRegex("""(?<=://|^//)(?:[^/?#\s"'<>]|'(?![\s,;.)\]}<>"]|$))*@(?!sha(?:256|512):)""", RegexOptions.None, Timeout)]
    private static partial Regex UserInformation();

    // What follows the colon is not a port, and an @ comes after a character that ends a host. git@host:path is the address of a Git repository.
    [GeneratedRegex("""(?<=://|^//)(?!git@[^/?#\s"'<>@:]+:)[^/?#\s"'<>\[]*:(?!\d{0,5}(?:[/?#&\s"'<>]|[,;.)]+(?:\s|$)|$))[^/?#\s"'<>@]*[/?#"'<>]\S*@[^\s"'<>]*""", RegexOptions.None, Timeout)]
    private static partial Regex Ambiguous();

    // An @ that is not that of an npm scope, a digest, a version, a commit, or a Git reference.
    private const string End = """(?<!/|\.git)@(?!sha(?:256|512):|v?\d+(?:\.\d+(?:\.\d+(?:[-+][\w.+-]*)?)?)?(?:[/?#\s"'<>]|$)|[0-9a-f]{7,64}(?:[/?#\s"'<>]|$)|[/\s]|$)""";

    // After a user and password, another @ that can end them.
    [GeneratedRegex("""(?<=://|^//)[^/?#\s"'<>@:]*:[^/?#\s"'<>]*@(?!sha(?:256|512):)[^/?#\s"'<>@]*[/?#"'<>]\S*""" + End, RegexOptions.None, Timeout)]
    private static partial Regex SecondEnd();

    [GeneratedRegex(End, RegexOptions.None, Timeout)]
    private static partial Regex PasswordEnd();

    // The value of a parameter ends in what can be the first part of a password, because the next parameter starts there.
    [GeneratedRegex("""(?:://|^//)[^/?#\s"'<>\[]*:(?!\d{0,5}$)[^/?#\s"'<>@]*$""", RegexOptions.None, Timeout)]
    private static partial Regex Unfinished();

    // A parameter for a URL that has a user and password, but no scheme.
    [GeneratedRegex("""^[^=]*url=(?!mailto:)[^/?#\s"'<>@:]+:[^/?#\s"'<>@]+@(?!sha(?:256|512):)""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex WithoutScheme();

    // Text without spaces and quotes.
    [GeneratedRegex("""[^\s"]+""", RegexOptions.None, Timeout)]
    private static partial Regex Word();

    // Browsers accept any number of slashes.
    [GeneratedRegex(":/|//", RegexOptions.None, Timeout)]
    private static partial Regex UrlStart();

    // The colon before a password, and not that of a scheme. After the slashes of a URL, it is never that of a scheme.
    [GeneratedRegex("(?<!mailto):(?!//)|(?<=//[^/]*(?<!mailto)):", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex PasswordStart();

    [GeneratedRegex("[?&;#](?<name>[^=&;?#]+)=[^&;#]", RegexOptions.None, Timeout)]
    private static partial Regex Parameter();

    // A password with a space.
    [GeneratedRegex("""//[^/?#\s@"]*:(?!\d{0,5}[\s,;:.)])[^/?#\s@"]+\s[^/"\r\n@]*(?<!\s)@""", RegexOptions.None, Timeout)]
    private static partial Regex PasswordWithSpace();

    // An unencoded URL up to its query, without another in it. An encoded @ in its path is not the end of a password.
    [GeneratedRegex("""//[^/?#\s:"]*(?::\d{0,5})?(?=[/?#\s"]|$)(?![^\s?#"]*%(?:25)*2F%(?:25)*2F)[^\s?#"]*""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex PlainUrl();

    [GeneratedRegex("%(?:25)*(?:20|09|0A|0D|22)", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex EncodedSpaceOrQuote();

    // A URL with encoded separators, from its colon. Some encoders keep single quotes.
    [GeneratedRegex("""(?!://)(?<start>(?::|%3A)(?:/|%2F){2})[^\s"<>]*""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex EncodedUrl();

    // The parameters of a query or a fragment, in any text. A single quote is part of them, unless it ends them.
    [GeneratedRegex("""(?<start>[?#])(?<list>[^#\s"'<>=]+=(?:[^#\s"'<>]|'(?![\s,;.)\]}<>"]|$))*)""", RegexOptions.None, Timeout)]
    private static partial Regex Parameters();

    [GeneratedRegex(@"^((.*[-_.])?(user|login|pwd|pass|pat|sig|key|auth)|.*(username|passwd|password|passphrase|token|secret|signature|credentials?|authorization|(api|access|account|private|subscription)key(id)?))$", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex Secret();
}
