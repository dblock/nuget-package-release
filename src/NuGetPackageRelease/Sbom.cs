using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The software bill of materials that the project builds, which a release checks, attaches, and attests.
/// </summary>
internal static partial class Sbom
{
    /// <summary>
    /// The most bytes that the attestation action of GitHub takes.
    /// </summary>
    public const int MaximumSize = 16 * 1024 * 1024;

    /// <summary>
    /// Finds the file of the setting in the repository.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="relative">The value of the setting.</param>
    /// <returns>The full path.</returns>
    /// <exception cref="ReleaseException">The path leaves the repository, or it is no regular file, or the file is too large.</exception>
    public static string Find(string root, string relative)
    {
        var path = RepositoryPath.Resolve(root, relative, "sbom");
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new ReleaseException($"The SBOM {relative} is not a file. \"package-command\" or another build command must write it.");
        }

        return info.Length <= MaximumSize ? path : throw new ReleaseException($"The SBOM {relative} is larger than 16 MiB, the most that GitHub attests.");
    }

    /// <summary>
    /// Checks the format of an SBOM as the attestation action does, and returns the predicate type of its attestation.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <returns>The predicate type, which names the version of SPDX.</returns>
    /// <exception cref="ReleaseException">The file is neither SPDX 2 JSON nor CycloneDX JSON.</exception>
    public static string PredicateType(string path)
    {
        try
        {
            // JSON with a byte order mark is refused here, because the action cannot read it.
            using var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 1000 });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (Text(root, "spdxVersion") is { } spdx && SpdxVersion().IsMatch(spdx) && Text(root, "SPDXID") is not null)
                {
                    return $"https://spdx.dev/Document/v{spdx["SPDX-".Length..]}";
                }

                if (Text(root, "bomFormat") == "CycloneDX" && Text(root, "serialNumber") is not null && Text(root, "specVersion") is not null)
                {
                    return "https://cyclonedx.org/bom";
                }
            }
        }
        catch (JsonException exception)
        {
            throw new ReleaseException($"The SBOM {Path.GetFileName(path)} is not valid JSON. {exception.Message}", exception);
        }

        throw new ReleaseException($"The SBOM {Path.GetFileName(path)} must be SPDX 2 JSON with an SPDXID, or CycloneDX JSON with a serialNumber and a specVersion.");
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    [GeneratedRegex(@"^SPDX-2\.[0-9]+\z")]
    private static partial Regex SpdxVersion();
}
