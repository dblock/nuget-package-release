namespace NuGetPackageRelease;

/// <summary>
/// Generates an SBOM of the released packages with the CycloneDX tool, which it installs in a temporary directory.
/// </summary>
/// <param name="runner">Runs <c>dotnet</c>.</param>
internal sealed class SbomGenerator(ProcessRunner runner)
{
    /// <summary>
    /// The NuGet package of the tool.
    /// </summary>
    public const string Tool = "CycloneDX";

    /// <summary>
    /// The only version of the tool that npr runs, so the same version of npr writes the same SBOM.
    /// </summary>
    public const string ToolVersion = "6.3.2";

    // The tool reads the restore of the packages and needs none of these.
    private static readonly string[] Credentials =
    [
        "NUGET_API_KEY", "GH_TOKEN", "GITHUB_TOKEN", "ACTIONS_ID_TOKEN_REQUEST_TOKEN", "ACTIONS_ID_TOKEN_REQUEST_URL", "ACTIONS_RUNTIME_TOKEN",
        "CYCLONEDX_NUGET_USERNAME", "CYCLONEDX_NUGET_PASSWORD", "CYCLONEDX_GITHUB_USERNAME", "CYCLONEDX_GITHUB_TOKEN", "CYCLONEDX_GITHUB_BEARER_TOKEN",
    ];

    /// <summary>
    /// Describes the packages and their dependencies at the versions that NuGet restored for the pack. The checkout does not change.
    /// </summary>
    /// <param name="root">The repository root, where the packages were packed.</param>
    /// <param name="packages">The packages, of which the first is the main component.</param>
    /// <param name="excluded">A directory in which no project is searched for, which holds the artifacts of the release.</param>
    /// <param name="published">Whether nuget.org gets the packages, so that they have package URLs.</param>
    /// <returns>One document for each package, which <see cref="CycloneDxDocument.Merge"/> makes into an SBOM.</returns>
    /// <exception cref="ReleaseException">A package has no single restore in the checkout or ships an unknown .NET runtime, or the tool could not be installed or failed, or a file could not be read.</exception>
    public IReadOnlyList<CycloneDxDocument> Describe(string root, IReadOnlyList<PackageFile> packages, string excluded, bool published)
    {
        List<(string Folder, string Name)> folders = [(root, "."), (excluded, "<artifacts>")];
        try
        {
            // Before the installation, which takes longer.
            var restores = NuGetRestore.Find(root, excluded);
            var found = packages.Select(package => (Package: package, Contents: PackageContents.Read(package), Restore: restores.Of(package.Id))).ToList();
            folders.AddRange(found.SelectMany(package => package.Restore.Folders).Select(folder => (folder, "<packages>")));
            return Describe(root, found, published);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ReleaseException($"Could not generate the SBOM, so nothing is published. {LocalPaths.Hide(exception.Message, folders)}", exception);
        }
    }

    private List<CycloneDxDocument> Describe(string root, IReadOnlyList<(PackageFile Package, PackageContents Contents, NuGetRestore Restore)> found, bool published)
    {
        var directory = Directory.CreateTempSubdirectory("npr-sbom-").FullName;
        try
        {
            var tool = Install(root, Path.Combine(directory, "tool"));
            List<CycloneDxDocument> documents = [];
            foreach (var (package, contents, restore) in found)
            {
                var document = Describe(root, tool, package, contents, restore, Path.Combine(directory, $"package{documents.Count}"));
                if (!published)
                {
                    document.RemovePackageUrl();
                }

                documents.Add(document);
            }

            return documents;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The checkout is the working directory, so its nuget.config names the package sources.
    private string Install(string root, string directory)
    {
        var environment = new Dictionary<string, string?> { ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_NOLOGO"] = "1" };
        var result = runner.Run(["dotnet", "tool", "install", Tool, "--version", $"[{ToolVersion}]", "--tool-path", directory], root, environment);
        if (!result.Succeeded)
        {
            throw new ReleaseException($"Could not install {Tool} {ToolVersion}, which generates the SBOM, so nothing is published. The release needs nuget.org, or another NuGet source of the repository that has this version.{Output(result, root, [])}");
        }

        var name = Tool.ToLowerInvariant();
        var file = Path.Combine(directory, ".store", name, ToolVersion, name, ToolVersion, "tools", "net10.0", "any", $"{Tool}.dll");
        return File.Exists(file) ? file : throw new ReleaseException($"The package {Tool} {ToolVersion}, which generates the SBOM, has no {Tool}.dll for .NET 10, so nothing is published. Check the NuGet source that it comes from.");
    }

    // The tool gets an empty project with a copy of the restore. It writes next to the project, and it would describe nothing for a project that looks like a test project.
    private CycloneDxDocument Describe(string root, string tool, PackageFile package, PackageContents contents, NuGetRestore restore, string directory)
    {
        const string Project = "package";
        const string OutputFile = "output.json";
        var intermediate = Path.Combine(directory, "obj", Project);
        Directory.CreateDirectory(intermediate);
        File.WriteAllText(Path.Combine(directory, $"{Project}.csproj"), "<Project />\n");
        File.WriteAllBytes(Path.Combine(intermediate, NuGetRestore.FileName), restore.Used(contents.Dependencies));

        // The tool reads the licenses and hashes of the packages from one folder. It would search nuget.org for the others, and it contacts nuget.org even when there are none. An empty folder as its source keeps it from that.
        var source = Directory.CreateDirectory(Path.Combine(directory, "source")).FullName;
        var environment = Credentials.ToDictionary(name => name, _ => (string?)null);
        environment["DOTNET_ROLL_FORWARD"] = "Major";
        environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        environment["DOTNET_NOLOGO"] = "1";
        environment["NUGET_PACKAGES"] = restore.Folder(Path.Combine(directory, "packages"));
        var application = package.PackageTypes.Any(type => type.StartsWith("DotnetTool", StringComparison.OrdinalIgnoreCase));

        var result = runner.Run(
            [
                "dotnet", tool, Path.Combine(directory, $"{Project}.csproj"),
                "--base-intermediate-output-path", directory, "--disable-package-restore", "--url", source,
                "--include-project-references",
                "--set-name", package.Id, "--set-version", package.Version, "--set-type", application ? "Application" : "Library", "--set-nuget-purl",
                "--output", directory, "--filename", OutputFile, "--output-format", "Json",
            ],
            root,
            environment);
        var output = Path.Combine(directory, OutputFile);
        if (!result.Succeeded || !File.Exists(output))
        {
            throw new ReleaseException($"{Tool} {ToolVersion} could not describe {package.Id} for the SBOM, so nothing is published.{Output(result, root, restore.Folders)}");
        }

        var document = CycloneDxDocument.Read(File.ReadAllBytes(output), package.Id, package.Version, restore.Projects);
        document.AddRuntimes(contents.Runtimes);
        return document;
    }

    // NuGet names its sources in errors, and a source can have a password.
    private static string Output(ProcessResult result, string root, IReadOnlyList<string> packages)
    {
        var text = string.Join("\n", new[] { result.Error.Trim(), result.Output.Trim() }.Where(text => text.Length > 0)).Replace("\r\n", "\n", StringComparison.Ordinal);
        return text.Length == 0 ? string.Empty : $"\n{LocalPaths.Hide(string.Join('\n', text.Split('\n').Select(HidePassword)), packages.Select(folder => (folder, "<packages>")).Append((root, ".")))}";
    }

    // A line with a password that nothing can find the end of is not shown.
    private static string HidePassword(string line) => UrlCredentials.IsAmbiguous(line) ? "(npr does not show this line, because a URL in it can have a password.)" : UrlCredentials.Remove(line);
}
