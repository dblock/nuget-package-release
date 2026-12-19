using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// A file and a .NET regular expression with exactly one capture group, which a release replaces with a version in every match. Each line is matched on its own, with a one-second timeout.
/// </summary>
/// <param name="File">The file, relative to the repository root, with forward slashes.</param>
/// <param name="Pattern">The regular expression.</param>
public sealed record VersionReference(string File, string Pattern)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Replaces the capture group of every match with a version, and fails when nothing matches. The file keeps its encoding and byte order mark.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="version">The version.</param>
    /// <param name="setting">The setting that holds the reference, for errors.</param>
    /// <returns>True when the file changed.</returns>
    /// <exception cref="ReleaseException">The file does not exist, the pattern is not valid, or it matches nothing or a match does not capture.</exception>
    internal bool Apply(string root, ReleaseVersion version, string setting)
    {
        var path = Resolve(root, setting);
        var (source, encoding) = Read(path);
        var updated = Replace(source, version.ToString(), setting);
        if (updated == source)
        {
            return false;
        }

        System.IO.File.WriteAllText(path, updated, encoding);
        return true;
    }

    /// <summary>
    /// Fails when the file does not exist or the pattern matches nothing, without changing the file.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="setting">The setting that holds the reference, for errors.</param>
    /// <exception cref="ReleaseException">The file does not exist, the pattern is not valid, or it matches nothing or a match does not capture.</exception>
    internal void Check(string root, string setting) => _ = Replace(Read(Resolve(root, setting)).Text, "0.0.0", setting);

    /// <summary>
    /// Parses and checks the pattern.
    /// </summary>
    /// <param name="setting">The setting, for the error.</param>
    /// <returns>The regular expression.</returns>
    /// <exception cref="ReleaseException">The pattern is not valid, or it does not have exactly one capture group.</exception>
    internal Regex Expression(string setting)
    {
        Regex regex;
        try
        {
            regex = new Regex(Pattern, RegexOptions.CultureInvariant, Timeout);
        }
        catch (ArgumentException exception)
        {
            throw new ReleaseException($"{setting} has an invalid pattern {Pattern}: {exception.Message}", exception);
        }

        return regex.GetGroupNumbers().Length == 2
            ? regex
            : throw new ReleaseException($"{setting} pattern {Pattern} must have exactly one capture group, which holds the version.");
    }

    /// <summary>
    /// Reads a reference from npr.json.
    /// </summary>
    /// <param name="value">The JSON object with "file" and "pattern".</param>
    /// <param name="setting">The setting and item, for errors.</param>
    /// <returns>The reference.</returns>
    /// <exception cref="ReleaseException">The object is not a valid reference.</exception>
    internal static VersionReference Parse(JsonElement value, string setting)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ReleaseException($"{setting} must be an object with \"file\" and \"pattern\".");
        }

        string? file = null, pattern = null;
        foreach (var property in value.EnumerateObject())
        {
            var text = property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } found
                ? found
                : throw new ReleaseException($"{setting} \"{property.Name}\" must be a non-empty string.");
            switch (property.Name)
            {
                case "file" when file is null:
                    file = text;
                    break;
                case "pattern" when pattern is null:
                    pattern = text;
                    break;
                default:
                    throw new ReleaseException($"{setting} has an unknown or repeated key \"{property.Name}\".");
            }
        }

        if (file is null || pattern is null)
        {
            throw new ReleaseException($"{setting} must have \"file\" and \"pattern\".");
        }

        var reference = new VersionReference(file, pattern);
        _ = reference.Expression(setting);
        return reference;
    }

    private string Resolve(string root, string setting)
    {
        var path = RepositoryPath.Resolve(root, File, setting);
        return System.IO.File.Exists(path) ? path : throw new ReleaseException($"The {setting} file {File} does not exist.");
    }

    // Reads the text with the encoding that its byte order mark names, or UTF-8 without one.
    private static (string Text, System.Text.Encoding Encoding) Read(string path)
    {
        using var reader = new StreamReader(path, new System.Text.UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        return (text, reader.CurrentEncoding);
    }

    // Each line is matched without its line break, and the line breaks are kept. The group is replaced where it is in the line, so it may sit in a lookaround.
    private string Replace(string source, string version, string setting)
    {
        var regex = Expression(setting);
        var count = 0;
        var lines = source.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var carriage = line.EndsWith('\r');
            var text = carriage ? line[..^1] : line;
            var builder = new System.Text.StringBuilder();
            var position = 0;
            try
            {
                foreach (Match match in regex.Matches(text))
                {
                    var group = match.Groups[1];
                    if (!group.Success)
                    {
                        throw new ReleaseException($"The {setting} pattern {Pattern} matched \"{match.Value}\" in {File} without capturing a version.");
                    }

                    // Matches whose groups overlap an earlier replacement are left alone.
                    if (group.Index < position)
                    {
                        continue;
                    }

                    builder.Append(text, position, group.Index - position).Append(version);
                    position = group.Index + group.Length;
                    count++;
                }
            }
            catch (RegexMatchTimeoutException exception)
            {
                throw new ReleaseException($"The {setting} pattern {Pattern} took too long on {File}.", exception);
            }

            builder.Append(text, position, text.Length - position);
            lines[index] = carriage ? $"{builder}\r" : builder.ToString();
        }

        return count > 0 ? string.Join('\n', lines) : throw new ReleaseException($"The {setting} pattern {Pattern} matches nothing in {File}.");
    }
}
