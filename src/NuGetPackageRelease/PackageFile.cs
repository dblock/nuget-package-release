using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NuGetPackageRelease;

/// <summary>
/// A packed <c>.nupkg</c> or <c>.snupkg</c> file and the metadata npr needs from it.
/// </summary>
public sealed class PackageFile
{
    /// <summary>
    /// The entry that nuget.org adds when it signs a package.
    /// </summary>
    public const string SignatureEntry = ".signature.p7s";

    private PackageFile(string path, string id, string version, IReadOnlyList<string> packageTypes, string contentDigest)
    {
        Path = path;
        Id = id;
        Version = version;
        PackageTypes = packageTypes;
        ContentDigest = contentDigest;
    }

    /// <summary>
    /// The full path of the file.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// The file name.
    /// </summary>
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>
    /// The package ID from the nuspec.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// The package version from the nuspec.
    /// </summary>
    public string Version { get; }

    /// <summary>
    /// The package types from the nuspec, empty for an ordinary library.
    /// </summary>
    public IReadOnlyList<string> PackageTypes { get; }

    /// <summary>
    /// Whether this is a <c>.snupkg</c> symbol package.
    /// </summary>
    public bool IsSymbols => Path.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this package is a .NET tool.
    /// </summary>
    public bool IsTool => PackageTypes.Contains("DotnetTool", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this package is a library that a project can reference.
    /// </summary>
    public bool IsLibrary => PackageTypes.Count == 0 || PackageTypes.Contains("Dependency", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A SHA-256 digest of every entry's name and contents, ignoring the signature that nuget.org adds.
    /// </summary>
    public string ContentDigest { get; }

    /// <summary>
    /// Reads a package file.
    /// </summary>
    /// <param name="path">The <c>.nupkg</c> or <c>.snupkg</c> file.</param>
    /// <returns>The package.</returns>
    /// <exception cref="ReleaseException">The file is not a readable package.</exception>
    public static PackageFile Read(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        var name = System.IO.Path.GetFileName(full);
        try
        {
            using var archive = ZipFile.OpenRead(full);
            var nuspecs = archive.Entries.Where(entry => !entry.FullName.Contains('/', StringComparison.Ordinal) && entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).ToList();
            if (nuspecs.Count != 1)
            {
                throw new ReleaseException($"{name} must have exactly one .nuspec file at its root, but has {nuspecs.Count}.");
            }

            XDocument nuspec;
            using (var stream = nuspecs[0].Open())
            {
                nuspec = XDocument.Load(stream);
            }

            var metadata = nuspec.Root!.Elements().FirstOrDefault(element => element.Name.LocalName == "metadata");
            string? Value(string element) => metadata?.Elements().FirstOrDefault(child => child.Name.LocalName == element)?.Value.Trim();
            var id = Value("id");
            var version = Value("version");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version))
            {
                throw new ReleaseException($"The nuspec in {name} has no package ID or version.");
            }

            var types = metadata!.Elements().Where(element => element.Name.LocalName == "packageTypes")
                .SelectMany(element => element.Elements())
                .Select(element => element.Attribute("name")?.Value)
                .OfType<string>()
                .ToList();
            return new PackageFile(full, id, version, types, Digest(archive));
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException)
        {
            throw new ReleaseException($"{name} is not a valid package: {exception.Message}", exception);
        }
    }

    private static string Digest(ZipArchive archive)
    {
        var text = new StringBuilder();
        foreach (var entry in archive.Entries.Where(entry => entry.FullName != SignatureEntry).OrderBy(entry => entry.FullName, StringComparer.Ordinal))
        {
            using var stream = entry.Open();
            text.Append(entry.FullName).Append('\n').Append(Convert.ToHexStringLower(SHA256.HashData(stream))).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
