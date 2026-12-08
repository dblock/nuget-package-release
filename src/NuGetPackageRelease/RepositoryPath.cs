namespace NuGetPackageRelease;

/// <summary>
/// Resolves configured paths inside a repository root without following symbolic links.
/// </summary>
internal static class RepositoryPath
{
    /// <summary>
    /// Resolves a relative path inside the root.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="relative">A relative path using forward slashes or the platform separator.</param>
    /// <param name="setting">The setting name, used in errors.</param>
    /// <returns>The full path.</returns>
    /// <exception cref="ReleaseException">The path is absolute, leaves the root, or passes through a symbolic link.</exception>
    public static string Resolve(string root, string relative, string setting)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || (relative.Contains('\\', StringComparison.Ordinal) && Path.DirectorySeparatorChar != '\\'))
        {
            throw new ReleaseException($"{setting} must be a relative path inside the repository, not \"{relative}\".");
        }

        var fullRoot = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(fullRoot, relative));
        var rootWithSeparator = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new ReleaseException($"{setting} must stay inside the repository, not \"{relative}\".");
        }

        var current = fullRoot;
        foreach (var part in Path.GetRelativePath(fullRoot, full).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new ReleaseException($"{setting} must not pass through a symbolic link, but \"{relative}\" does.");
            }
        }

        return full;
    }
}
