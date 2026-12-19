using System.Text;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// A glob over repository-relative paths with forward slashes: <c>*</c> and <c>?</c> stay within a directory, <c>**</c> matches any number of directories, <c>[abc]</c> and <c>[!abc]</c> match one character, and <c>{a,b}</c> matches either text.
/// </summary>
internal sealed class Glob
{
    private const string Special = "*?[{";

    private readonly Regex regex;

    private Glob(string pattern, Regex regex, string directory)
    {
        Pattern = pattern;
        this.regex = regex;
        Directory = directory;
    }

    /// <summary>
    /// The pattern.
    /// </summary>
    public string Pattern { get; }

    /// <summary>
    /// The directories before the first glob character, such as <c>artifacts/bin</c> for <c>artifacts/bin/*.zip</c>, or empty.
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// Whether a name has glob characters, and so is matched as a glob rather than exactly.
    /// </summary>
    /// <param name="text">The name or pattern.</param>
    /// <returns>True when it has <c>*</c>, <c>?</c>, <c>[</c>, or <c>{</c>.</returns>
    public static bool HasWildcards(string text) => text.Any(Special.Contains);

    /// <summary>
    /// Parses a pattern.
    /// </summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="setting">The setting, used in errors.</param>
    /// <returns>The glob.</returns>
    /// <exception cref="ReleaseException">The pattern is not a valid glob.</exception>
    public static Glob Parse(string pattern, string setting)
    {
        var expression = new StringBuilder("^");
        var braces = false;
        for (var index = 0; index < pattern.Length; index++)
        {
            var c = pattern[index];
            switch (c)
            {
                case '*' when index + 1 < pattern.Length && pattern[index + 1] == '*':
                    var start = index == 0 || pattern[index - 1] == '/';
                    var end = index + 2 == pattern.Length || pattern[index + 2] == '/';
                    if (!start || !end)
                    {
                        throw new ReleaseException($"{setting} \"{pattern}\" may use ** only as a whole path segment.");
                    }

                    // **/ matches no directory or any number of them, and a final ** matches everything below.
                    expression.Append(index + 2 == pattern.Length ? ".*" : "(?:[^/]+/)*");
                    index += index + 2 == pattern.Length ? 1 : 2;
                    break;
                case '*':
                    expression.Append("[^/]*");
                    break;
                case '?':
                    expression.Append("[^/]");
                    break;
                case '[':
                    var close = index + 2 < pattern.Length ? pattern.IndexOf(']', index + 2) : -1;
                    if (close < 0)
                    {
                        throw new ReleaseException($"{setting} \"{pattern}\" has a [ without a matching ].");
                    }

                    var set = pattern[(index + 1)..close];
                    var negated = set.StartsWith('!');
                    expression.Append(negated ? "[^/" : "[");
                    foreach (var member in negated ? set[1..] : set)
                    {
                        // A - between two characters stays a range, as in a glob.
                        expression.Append(member is '\\' or '^' or '[' or ']' ? $"\\{member}" : member.ToString());
                    }

                    expression.Append(']');
                    index = close;
                    break;
                case '{' when !braces:
                    braces = true;
                    expression.Append("(?:");
                    break;
                case ',' when braces:
                    expression.Append('|');
                    break;
                case '}' when braces:
                    braces = false;
                    expression.Append(')');
                    break;
                case '{' or '}':
                    throw new ReleaseException($"{setting} \"{pattern}\" has unbalanced or nested braces.");
                default:
                    expression.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        if (braces)
        {
            throw new ReleaseException($"{setting} \"{pattern}\" has unbalanced or nested braces.");
        }

        expression.Append('$');
        var segments = pattern.Split('/');
        var literal = segments.Take(segments.Length - 1).TakeWhile(segment => !HasWildcards(segment));
        try
        {
            return new Glob(pattern, new Regex(expression.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline), string.Join('/', literal));
        }
        catch (ArgumentException exception)
        {
            throw new ReleaseException($"{setting} \"{pattern}\" is not a valid glob.", exception);
        }
    }

    /// <summary>
    /// Whether a relative path with forward slashes matches.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>True when it matches.</returns>
    public bool IsMatch(string path) => regex.IsMatch(path);
}
