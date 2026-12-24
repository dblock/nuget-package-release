using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// Hides the folders of the machine in the output of another program, before it becomes part of an error.
/// </summary>
internal static class LocalPaths
{
    /// <summary>
    /// Replaces every path below the folders, the home folder, and the temporary folder.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="folders">Each folder and what is written instead of it.</param>
    /// <returns>The text with paths such as <c>~/file</c>.</returns>
    public static string Hide(string text, params IEnumerable<(string Folder, string Name)> folders)
    {
        var known = folders.Append((Path.GetTempPath(), "<temp>")).Append((Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~"))
            .Where(entry => Path.IsPathFullyQualified(entry.Item1))
            .Select(entry => (Folder: Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry.Item1)), Name: entry.Item2))
            .Where(entry => entry.Folder != Path.GetPathRoot(entry.Folder));

        // On macOS, /tmp and /var are links into /private, and programs print either form.
        if (OperatingSystem.IsMacOS())
        {
            known = known.SelectMany(entry => entry.Folder.StartsWith("/private/", StringComparison.Ordinal)
                ? new[] { entry, (entry.Folder["/private".Length..], entry.Name) }
                : [entry, ("/private" + entry.Folder, entry.Name)]);
        }

        var options = OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None;

        // The longest first, because one folder can be inside another. A folder does not match inside a longer name.
        return known.OrderByDescending(entry => entry.Folder.Length).Aggregate(text, (current, entry) =>
            Regex.Replace(current, $@"(?<![\w.~-]){string.Join(@"[\\/]", entry.Folder.Split('/', '\\').Select(Regex.Escape))}(?![\w-])", entry.Name.Replace("$", "$$", StringComparison.Ordinal), options));
    }
}
