namespace NuGetPackageRelease;

/// <summary>
/// The packages one pack produced.
/// </summary>
/// <param name="Packages">The <c>.nupkg</c> files, ordered by ID.</param>
/// <param name="Symbols">The <c>.snupkg</c> files, ordered by ID.</param>
public sealed record PackedPackages(IReadOnlyList<PackageFile> Packages, IReadOnlyList<PackageFile> Symbols)
{
    /// <summary>
    /// Every file, packages first.
    /// </summary>
    public IEnumerable<PackageFile> All => Packages.Concat(Symbols);
}

/// <summary>
/// Packs every package once and checks what the pack produced.
/// </summary>
/// <param name="runner">Runs the pack command.</param>
public sealed class Packer(ProcessRunner runner)
{
    /// <summary>
    /// Runs the pack command with <c>--output</c> and reads the packages it wrote.
    /// </summary>
    /// <param name="root">The repository root, where the command runs.</param>
    /// <param name="command">The pack command, such as <c>dotnet pack --configuration Release</c>.</param>
    /// <param name="version">The version every package must have.</param>
    /// <param name="output">A new or empty directory for the packages.</param>
    /// <returns>The packages.</returns>
    /// <exception cref="ReleaseException">Packing failed, or produced no packages or the wrong ones.</exception>
    public PackedPackages Pack(string root, IReadOnlyList<string> command, ReleaseVersion version, string output)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(version);
        var directory = Path.GetFullPath(output);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new ReleaseException($"The package directory {directory} must be empty before packing.");
        }

        Directory.CreateDirectory(directory);
        List<string> full = [.. command, "--output", directory];
        var result = runner.Run(full, root);
        if (!result.Succeeded)
        {
            throw ProcessRunner.Failure(full, result);
        }

        return Read(directory, version);
    }

    /// <summary>
    /// Reads and checks the packages in a directory.
    /// </summary>
    /// <param name="directory">The directory that holds the packages.</param>
    /// <param name="version">The version every package must have.</param>
    /// <returns>The packages.</returns>
    /// <exception cref="ReleaseException">There are no packages, or they are not one consistent release.</exception>
    public static PackedPackages Read(string directory, ReleaseVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var files = Directory.EnumerateFiles(directory)
            .Where(file => file.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(PackageFile.Read)
            .ToList();
        var packages = files.Where(file => !file.IsSymbols).OrderBy(file => file.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var symbols = files.Where(file => file.IsSymbols).OrderBy(file => file.Id, StringComparer.OrdinalIgnoreCase).ToList();
        if (packages.Count == 0)
        {
            throw new ReleaseException($"Packing produced no .nupkg files in {directory}. Check the pack command, and that the projects are packable.");
        }

        var mismatched = files.FirstOrDefault(file => file.Version != version.ToString());
        if (mismatched is not null)
        {
            throw new ReleaseException($"{mismatched.FileName} has version {mismatched.Version}, not the release version {version}.");
        }

        var duplicate = new[] { packages, symbols }.SelectMany(list => list.GroupBy(file => file.Id, StringComparer.OrdinalIgnoreCase)).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ReleaseException($"More than one package has the ID {duplicate.Key}: {string.Join(", ", duplicate.Select(file => file.FileName))}.");
        }

        var orphan = symbols.FirstOrDefault(symbol => !packages.Any(package => string.Equals(package.Id, symbol.Id, StringComparison.OrdinalIgnoreCase)));
        if (orphan is not null)
        {
            throw new ReleaseException($"{orphan.FileName} is a symbol package without a matching .nupkg.");
        }

        return new PackedPackages(packages, symbols);
    }
}
