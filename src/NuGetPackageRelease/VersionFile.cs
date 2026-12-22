using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace NuGetPackageRelease;

/// <summary>
/// The MSBuild file that holds the shared <c>&lt;Version&gt;</c> of every released package.
/// </summary>
public sealed partial class VersionFile
{
    private VersionFile(string path, string relativePath, string source, Match match)
    {
        Path = path;
        RelativePath = relativePath;
        Source = source;
        this.match = match;
        Version = ReleaseVersion.Parse(match.Groups["version"].Value.Trim());
    }

    private readonly Match match;

    /// <summary>
    /// The full path of the file.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// The path relative to the repository root, with forward slashes.
    /// </summary>
    public string RelativePath { get; }

    /// <summary>
    /// The file contents.
    /// </summary>
    public string Source { get; }

    /// <summary>
    /// The current version.
    /// </summary>
    public ReleaseVersion Version { get; }

    /// <summary>
    /// Finds the version file: the configured path, or the single <c>Directory.Build.props</c> or project file under the root that sets <c>&lt;Version&gt;</c>.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="configured">An explicit relative path, or null to discover one.</param>
    /// <returns>The version file.</returns>
    /// <exception cref="ReleaseException">No file or more than one file sets a version, or the version is not usable.</exception>
    public static VersionFile Find(string root, string? configured = null)
    {
        if (configured is not null)
        {
            var path = RepositoryPath.Resolve(root, configured, "version-file");
            if (!File.Exists(path))
            {
                throw new ReleaseException($"The version file \"{configured}\" does not exist.");
            }

            return Load(root, path) ?? throw new ReleaseException($"The version file \"{configured}\" does not set <Version>.");
        }

        var found = Candidates(root).Select(path => Load(root, path)).OfType<VersionFile>().ToList();
        return found.Count switch
        {
            0 => throw new ReleaseException("No Directory.Build.props or project file sets <Version>. Add <Version>0.1.0</Version>, or set version-file in npr.json."),
            1 => found[0],
            _ => throw new ReleaseException($"More than one file sets <Version>: {string.Join(", ", found.Select(file => file.RelativePath))}. Keep one shared version, or set version-file in npr.json."),
        };
    }

    /// <summary>
    /// Returns the file contents with a new version, keeping all other formatting.
    /// </summary>
    /// <param name="version">The new version.</param>
    /// <returns>The updated contents.</returns>
    public string WithVersion(ReleaseVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var group = match.Groups["version"];
        return string.Concat(Source.AsSpan(0, group.Index), version.ToString(), Source.AsSpan(group.Index + group.Length));
    }

    // Skips build output, Node.js packages, and hidden directories without walking into them.
    private static IEnumerable<string> Candidates(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden, IgnoreInaccessible = true };
        var files = new FileSystemEnumerable<string>(root, (ref entry) => entry.ToSpecifiedFullPath(), options)
        {
            ShouldIncludePredicate = (ref entry) => !entry.IsDirectory && IsCandidate(entry.FileName),
            ShouldRecursePredicate = (ref entry) => !IsSkipped(entry.FileName),
        };
        return files.Order(StringComparer.Ordinal);
    }

    private static bool IsCandidate(ReadOnlySpan<char> name) =>
        !name.StartsWith('.') && (name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase));

    private static bool IsSkipped(ReadOnlySpan<char> name) =>
        name.StartsWith('.') || name.SequenceEqual("bin") || name.SequenceEqual("obj") || name.SequenceEqual("node_modules");

    // The version that the text of a version file sets, or null when it has none that can be read.
    internal static ReleaseVersion? VersionIn(string source)
    {
        var matches = VersionElement().Matches(XmlComment().Replace(source, comment => new string(' ', comment.Length)));
        return matches.Count == 1 ? ReleaseVersion.TryParse(matches[0].Groups["version"].Value.Trim()) : null;
    }

    private static VersionFile? Load(string root, string path)
    {
        var relative = System.IO.Path.GetRelativePath(root, path).Replace(System.IO.Path.DirectorySeparatorChar, '/');
        var source = File.ReadAllText(path);
        XDocument document;
        try
        {
            document = XDocument.Parse(source);
        }
        catch (XmlException exception)
        {
            throw new ReleaseException($"{relative} is not valid XML: {exception.Message}", exception);
        }

        var elements = document.Descendants().Where(element => element.Name.LocalName == "Version" && element.Parent?.Name.LocalName == "PropertyGroup").ToList();
        if (elements.Count == 0)
        {
            return null;
        }

        if (elements.Count > 1 || elements[0].Attribute("Condition") is not null || elements[0].Parent!.Attribute("Condition") is not null)
        {
            throw new ReleaseException($"{relative} must set <Version> exactly once, without a condition.");
        }

        var matches = VersionElement().Matches(XmlComment().Replace(source, comment => new string(' ', comment.Length)));
        return matches.Count == 1
            ? new VersionFile(path, relative, source, matches[0])
            : throw new ReleaseException($"{relative} must set <Version> as a single plain <Version>X.Y.Z</Version> element.");
    }

    [GeneratedRegex(@"<Version>(?<version>[^<]*)</Version>", RegexOptions.CultureInvariant)]
    private static partial Regex VersionElement();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex XmlComment();
}
