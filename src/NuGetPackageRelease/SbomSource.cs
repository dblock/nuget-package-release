namespace NuGetPackageRelease;

/// <summary>
/// The format of an SBOM that npr generates.
/// </summary>
public enum SbomFormat
{
    /// <summary>
    /// CycloneDX JSON, written <c>cyclonedx</c>.
    /// </summary>
    CycloneDx,
}

/// <summary>
/// Where the software bill of materials (SBOM) of a release comes from: a file that the project builds, or npr, which generates one from the released packages and container images.
/// </summary>
public sealed record SbomSource
{
    private const string GeneratedName = "sbom.cdx.json";

    private SbomSource(string? path, SbomFormat? format)
    {
        Path = path;
        Format = format;
    }

    /// <summary>
    /// The repository-relative path of the SBOM that the project builds, in SPDX 2 or CycloneDX JSON, or null when npr generates it.
    /// </summary>
    public string? Path { get; }

    /// <summary>
    /// The format of the SBOM that npr generates, or null when the project builds it.
    /// </summary>
    public SbomFormat? Format { get; }

    /// <summary>
    /// The name of the release asset.
    /// </summary>
    internal string FileName => Path is null ? GeneratedName : System.IO.Path.GetFileName(Path);

    /// <summary>
    /// An SBOM that the project builds.
    /// </summary>
    /// <param name="path">The repository-relative path of the file.</param>
    /// <returns>The source.</returns>
    public static SbomSource FromPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new SbomSource(path, null);
    }

    /// <summary>
    /// An SBOM that npr generates. It describes the released packages, their dependencies, and the container images with their operating system packages. A release whose assets or images hold anything else needs <see cref="FromPath"/>.
    /// </summary>
    /// <param name="format">The format.</param>
    /// <returns>The source.</returns>
    public static SbomSource Generate(SbomFormat format) => new(null, format);
}
