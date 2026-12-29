using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// A file, or the files of a glob, and a .NET regular expression with exactly one capture group, which a release replaces with a version in every match. Each line is matched on its own, with a one-second timeout.
/// </summary>
/// <param name="File">The file, relative to the repository root, with forward slashes, or a glob such as <c>samples/**/*.csproj</c>, which matches only files that Git tracks and that are not deleted.</param>
/// <param name="Pattern">The regular expression.</param>
public sealed record Reference(string File, string Pattern)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Replaces the capture group of every match with a version, and fails when nothing matches. A glob skips the files without a match. Every file is checked before the first one is written, and keeps its encoding and byte order mark.
    /// </summary>
    /// <param name="git">The repository.</param>
    /// <param name="version">The version.</param>
    /// <param name="setting">The setting that holds the reference, for errors.</param>
    /// <param name="progress">Receives the files that a glob sets and skips.</param>
    /// <param name="workflows">What happens with a file that is a workflow.</param>
    /// <returns>True when a file changed.</returns>
    /// <exception cref="ReleaseException">There is no file, the glob or the pattern is not valid, the pattern matches nothing or a match does not capture, or a file is a workflow.</exception>
    internal bool Apply(Git git, ReleaseVersion version, string setting, Action<string>? progress = null, WorkflowFiles workflows = WorkflowFiles.Refuse)
    {
        var changed = Edits(git, version, setting, progress, workflows).Where(edit => edit.Updated != edit.Source).ToList();
        foreach (var edit in changed)
        {
            System.IO.File.WriteAllText(edit.Path, edit.Updated, edit.Encoding);
        }

        return changed.Count > 0;
    }

    /// <summary>
    /// Fails when <see cref="Apply"/> would, without changing a file.
    /// </summary>
    /// <param name="git">The repository.</param>
    /// <param name="version">The version.</param>
    /// <param name="setting">The setting that holds the reference, for errors.</param>
    /// <param name="progress">Receives the files that a glob would set and skip.</param>
    /// <param name="workflows">What happens with a file that is a workflow.</param>
    /// <returns>The files that <see cref="Apply"/> would change.</returns>
    /// <exception cref="ReleaseException">There is no file, the glob or the pattern is not valid, the pattern matches nothing or a match does not capture, or a file is a workflow.</exception>
    internal IReadOnlyList<string> Check(Git git, ReleaseVersion version, string setting, Action<string>? progress = null, WorkflowFiles workflows = WorkflowFiles.Refuse) =>
        [.. Edits(git, version, setting, progress, workflows).Where(edit => edit.Updated != edit.Source).Select(edit => edit.File)];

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
    internal static Reference Parse(JsonElement value, string setting)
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

        var reference = new Reference(file, pattern);
        _ = reference.Expression(setting);
        return reference;
    }

    private List<Edit> Edits(Git git, ReleaseVersion version, string setting, Action<string>? progress, WorkflowFiles workflows)
    {
        // An existing file with exactly that name, such as [id].md, is not a glob.
        if (Glob.HasWildcards(File) && !Path.Exists(Path.Combine(git.Root, File)))
        {
            return Matching(git, version.ToString(), setting, progress, workflows);
        }

        var path = Resolve(git.Root, File, setting);
        var (source, encoding) = Read(path);
        var updated = Replace(File, source, version.ToString(), setting) ?? throw new ReleaseException($"The {setting} pattern {Pattern} matches nothing in {File}.");
        return Refused(workflows, updated != source) && IsWorkflow(git.Root, path)
            ? throw new ReleaseException($"The {setting} file {File} is a workflow, which the token of a workflow cannot push. Remove the reference.")
            : [new Edit(File, path, source, updated, encoding)];
    }

    private List<Edit> Matching(Git git, string version, string setting, Action<string>? progress, WorkflowFiles workflows)
    {
        if (File.Contains('\\', StringComparison.Ordinal) || File.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw new ReleaseException($"The {setting} glob {File} must be a relative path inside the repository with forward slashes, without . or .. segments.");
        }

        var glob = Glob.Parse(File, setting);
        var edits = new List<Edit>();
        var skipped = new List<string>();
        var binary = new List<string>();
        foreach (var file in git.TrackedFiles().Where(glob.IsMatch))
        {
            // Git lists a submodule as one path, which is a directory. A link to a directory is one too, and is refused below.
            var directory = new DirectoryInfo(Path.Combine(git.Root, file));
            if (directory.Exists && directory.LinkTarget is null)
            {
                continue;
            }

            // The pattern matches only UTF-8 text, and a broad glob can match images and other files.
            var path = Resolve(git.Root, file, setting);
            if (!System.Text.Unicode.Utf8.IsValid(System.IO.File.ReadAllBytes(path)))
            {
                binary.Add(file);
                continue;
            }

            var (source, encoding) = Read(path);
            if (Replace(file, source, version, setting) is { } updated)
            {
                edits.Add(new Edit(file, path, source, updated, encoding));
            }
            else
            {
                skipped.Add(file);
            }
        }

        if (edits.Count == 0)
        {
            throw new ReleaseException(skipped.Count + binary.Count == 0
                ? $"The {setting} glob {File} matches no file that Git tracks."
                : $"The {setting} pattern {Pattern} matches nothing in any file of the glob {File}.");
        }

        if (edits.Find(edit => Refused(workflows, edit.Updated != edit.Source) && IsWorkflow(git.Root, edit.Path)) is { } workflow)
        {
            throw new ReleaseException($"The {setting} glob {File} sets a version in {workflow.File}, which the token of a workflow cannot push. Use a glob that does not match it.");
        }

        progress?.Invoke($"The {setting} glob {File} sets {version} in {string.Join(", ", edits.Select(edit => edit.File))}.");
        if (skipped.Count > 0)
        {
            progress?.Invoke($"The {setting} glob {File} skips files that the pattern does not match: {string.Join(", ", skipped)}.");
        }

        if (binary.Count > 0)
        {
            progress?.Invoke($"The {setting} glob {File} skips files that are not UTF-8 text: {string.Join(", ", binary)}.");
        }

        return edits;
    }

    // GitHub refuses a push that changes a workflow with the token of a workflow. A workflow that already has the version is refused too, because the next version would change it after the publication. Case is ignored, since .GitHub is the same directory on macOS and Windows.
    // A release that pushes only its tag commits no next version, so it accepts one that already has the version.
    private static bool Refused(WorkflowFiles workflows, bool changes) => workflows == WorkflowFiles.Refuse || (workflows == WorkflowFiles.RefuseChanges && changes);

    private static bool IsWorkflow(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/').StartsWith(".github/workflows/", StringComparison.OrdinalIgnoreCase);

    private static string Resolve(string root, string file, string setting)
    {
        var path = RepositoryPath.Resolve(root, file, setting);
        return System.IO.File.Exists(path) ? path : throw new ReleaseException($"The {setting} file {file} does not exist.");
    }

    // Reads the text with the encoding that its byte order mark names, or UTF-8 without one.
    private static (string Text, System.Text.Encoding Encoding) Read(string path)
    {
        using var reader = new StreamReader(path, new System.Text.UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        return (text, reader.CurrentEncoding);
    }

    // Returns null when nothing matches. Each line is matched without its line break, and the line breaks are kept. The group is replaced where it is in the line, so it may sit in a lookaround.
    private string? Replace(string file, string source, string version, string setting)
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
                        throw new ReleaseException($"The {setting} pattern {Pattern} matched \"{match.Value}\" in {file} without capturing a version.");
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
                throw new ReleaseException($"The {setting} pattern {Pattern} took too long on {file}.", exception);
            }

            builder.Append(text, position, text.Length - position);
            lines[index] = carriage ? $"{builder}\r" : builder.ToString();
        }

        return count > 0 ? string.Join('\n', lines) : null;
    }

    private sealed record Edit(string File, string Path, string Source, string Updated, System.Text.Encoding Encoding);
}

/// <summary>
/// What a reference does with a workflow file. A push that changes one needs a permission that the job token cannot have.
/// </summary>
internal enum WorkflowFiles
{
    // The next version changes every referenced file, even when the released version does not.
    Refuse,

    // For a release that commits no next version.
    RefuseChanges,

    // For a check of a reference that the release does not apply.
    Allow,
}
