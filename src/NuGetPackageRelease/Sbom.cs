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

    /// <summary>
    /// Checks whether one of the attestations that gh verified holds the SBOM.
    /// </summary>
    /// <remarks>
    /// One is enough, because a release that failed and ran again can leave another SBOM signed for the same bytes.
    /// </remarks>
    /// <param name="path">The SBOM.</param>
    /// <param name="verified">The output of <c>gh attestation verify --format json</c>.</param>
    /// <param name="name">The name of the attested file or image, for messages.</param>
    /// <returns>Whether the SBOM is attested.</returns>
    /// <exception cref="ReleaseException">The output is not a JSON list, or some text is not valid Unicode.</exception>
    public static bool IsAttested(string path, string verified, string name)
    {
        using var sbom = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 1000 });
        try
        {
            // An attestation holds the SBOM a few levels deep.
            using var attestations = JsonDocument.Parse(verified, new JsonDocumentOptions { MaxDepth = 1010 });
            return attestations.RootElement.ValueKind == JsonValueKind.Array
                ? attestations.RootElement.EnumerateArray().Any(attestation => Predicate(attestation) is { } predicate && Same(predicate, sbom.RootElement))
                : throw new ReleaseException($"gh returned no list of the attestations of {name}.");
        }
        catch (JsonException exception)
        {
            throw new ReleaseException($"gh did not return the attestations of {name} as JSON. {exception.Message}", exception);
        }
        catch (InvalidOperationException exception)
        {
            throw new ReleaseException($"The SBOM {Path.GetFileName(path)} or the one signed for {name} has text that is not valid Unicode.", exception);
        }
    }

    private static JsonElement? Predicate(JsonElement attestation)
    {
        var current = attestation;
        foreach (var key in (string[])["verificationResult", "statement", "predicate"])
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(key, out var value))
            {
                return null;
            }

            current = value;
        }

        return current;
    }

    // Signing goes through JavaScript, which writes 10.0 as 10 and keeps the digits of a double. JsonElement.DeepEquals compares every digit.
    private static bool Same(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        switch (left.ValueKind)
        {
            case JsonValueKind.Number:
                return left.GetDouble() == right.GetDouble();
            case JsonValueKind.Array:
                return left.GetArrayLength() == right.GetArrayLength() && left.EnumerateArray().Zip(right.EnumerateArray()).All(pair => Same(pair.First, pair.Second));
            case JsonValueKind.Object:
                var (first, second) = (Properties(left), Properties(right));
                return first.Count == second.Count && first.All(property => second.TryGetValue(property.Key, out var value) && Same(property.Value, value));
            default:
                return JsonElement.DeepEquals(left, right);
        }
    }

    // As in JavaScript, the last of several properties with one name counts.
    private static Dictionary<string, JsonElement> Properties(JsonElement element)
    {
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            properties[property.Name] = property.Value;
        }

        return properties;
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    [GeneratedRegex(@"^SPDX-2\.[0-9]+\z")]
    private static partial Regex SpdxVersion();
}
