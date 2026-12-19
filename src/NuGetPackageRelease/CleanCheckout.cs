namespace NuGetPackageRelease;

/// <summary>
/// Explains changes that validation left in the checkout, which a release commit would otherwise include, and names the <c>.gitignore</c> lines to add.
/// </summary>
internal static class CleanCheckout
{
    // Directories that .NET builds, tests, and tools write, which a repository ignores at any depth.
    private static readonly string[] OutputDirectories = ["bin", "obj", "TestResults", "artifacts", "BenchmarkDotNet.Artifacts", "node_modules", ".vs", ".idea"];

    /// <summary>
    /// Fails when validation changed the checkout.
    /// </summary>
    /// <param name="status">The status codes and paths after validation.</param>
    /// <exception cref="ReleaseException">Validation changed or added files.</exception>
    public static void Require(IReadOnlyList<(string Code, string Path)> status)
    {
        if (status.Count == 0)
        {
            return;
        }

        var untracked = status.Where(entry => entry.Code == "??").Select(entry => entry.Path).ToList();
        var changed = status.Where(entry => entry.Code != "??").ToList();
        var message = "Validation left changes in the checkout, which the release would commit.";
        if (untracked.Count > 0)
        {
            message += $" When validation generates the new files, add these lines to .gitignore:\n{string.Join("\n", IgnoreLines(untracked).Select(line => $"  {line}"))}";
        }

        if (changed.Count > 0)
        {
            message += $"{(untracked.Count > 0 ? "\nIt also" : " It")} changed tracked files. Make validation leave them unchanged:\n{string.Join("\n", changed.Select(entry => $"  {entry.Code} {entry.Path}"))}";
        }

        throw new ReleaseException(message);
    }

    /// <summary>
    /// One line per known output directory at any depth, such as <c>TestResults/</c>, and an anchored, escaped line for any other path.
    /// </summary>
    /// <param name="paths">The untracked paths, with a trailing slash for a directory.</param>
    /// <returns>The lines, in a stable order.</returns>
    internal static IReadOnlyList<string> IgnoreLines(IEnumerable<string> paths) =>
        [.. paths.Select(path => Directories(path).FirstOrDefault(segment => OutputDirectories.Contains(segment, StringComparer.Ordinal)) is { } directory ? $"{directory}/" : $"/{Escape(path)}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    // The directories of a path, which include its last segment only when it is a directory.
    private static IEnumerable<string> Directories(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return path.EndsWith('/') ? segments : segments[..^1];
    }

    // Escapes the characters that .gitignore reads as patterns, and a trailing space, which it would drop.
    private static string Escape(string path)
    {
        var escaped = string.Concat(path.Select(character => character is '*' or '?' or '[' or '\\' ? $"\\{character}" : character.ToString()));
        return escaped.EndsWith(' ') ? $"{escaped[..^1]}\\ " : escaped;
    }
}
