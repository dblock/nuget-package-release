using System.Buffers;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// Bytes that a registry stores by their digest: a configuration, a layer, a manifest, or an index.
/// </summary>
internal sealed record ContainerContent(string MediaType, string Digest, byte[] Bytes)
{
    public static ContainerContent Of(string mediaType, byte[] bytes) => new(mediaType, DigestOf(bytes), bytes);

    public static string DigestOf(ReadOnlySpan<byte> bytes) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";
}

/// <summary>
/// The image in one image file, as <c>docker save</c> writes it, or an OCI layout with a <c>manifest.json</c>.
/// </summary>
internal sealed partial record ContainerImage(ContainerContent Config, IReadOnlyList<ContainerContent> Layers, string Os, string Architecture, string? Variant)
{
    public const string ManifestType = "application/vnd.oci.image.manifest.v1+json";
    public const string IndexType = "application/vnd.oci.image.index.v1+json";

    private const string ConfigType = "application/vnd.oci.image.config.v1+json";
    private const string LayerType = "application/vnd.oci.image.layer.v1.tar+gzip";

    // The most bytes an image file may hold once uncompressed, so a small file can't fill memory.
    private const long Limit = 2L * 1024 * 1024 * 1024;

    public string Platform => Variant is null ? $"{Os}/{Architecture}" : $"{Os}/{Architecture}/{Variant}";

    /// <summary>
    /// The blobs that the registry must hold before it accepts the manifest.
    /// </summary>
    public IEnumerable<ContainerContent> Blobs => Layers.Prepend(Config);

    public ContainerContent Manifest() => ContainerContent.Of(ManifestType, Json(writer =>
    {
        writer.WriteNumber("schemaVersion", 2);
        writer.WriteString("mediaType", ManifestType);
        writer.WriteStartObject("config");
        Descriptor(writer, Config);
        writer.WriteEndObject();
        writer.WriteStartArray("layers");
        foreach (var layer in Layers)
        {
            writer.WriteStartObject();
            Descriptor(writer, layer);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }));

    /// <summary>
    /// The index of the images, one manifest per platform, in the order of the platforms.
    /// </summary>
    public static ContainerContent Index(IReadOnlyList<ContainerImage> images)
    {
        var ordered = images.OrderBy(image => image.Platform, StringComparer.Ordinal).ToList();
        if (ordered.Zip(ordered.Skip(1)).FirstOrDefault(pair => pair.First.Platform == pair.Second.Platform).First is { } duplicate)
        {
            throw new ReleaseException($"Two container images are for the platform {duplicate.Platform}.");
        }

        return ContainerContent.Of(IndexType, Json(writer =>
        {
            writer.WriteNumber("schemaVersion", 2);
            writer.WriteString("mediaType", IndexType);
            writer.WriteStartArray("manifests");
            foreach (var image in ordered)
            {
                writer.WriteStartObject();
                Descriptor(writer, image.Manifest());
                writer.WriteStartObject("platform");
                writer.WriteString("os", image.Os);
                writer.WriteString("architecture", image.Architecture);
                if (image.Variant is not null)
                {
                    writer.WriteString("variant", image.Variant);
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }));
    }

    /// <summary>
    /// Reads an image file. Every layer must have the digest that the configuration lists.
    /// </summary>
    public static ContainerImage Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public static ContainerImage Read(Stream stream, long limit = Limit)
    {
        try
        {
            var files = Entries(stream, limit);
            byte[] Get(string name) => files.TryGetValue(Trim(name), out var bytes) ? bytes : throw new ReleaseException($"The image file holds no {name}.");

            using var listed = JsonDocument.Parse(Get("manifest.json"));
            if (listed.RootElement.ValueKind != JsonValueKind.Array || listed.RootElement.GetArrayLength() != 1 || listed.RootElement[0].ValueKind != JsonValueKind.Object)
            {
                throw new ReleaseException("The manifest.json of the image file doesn't list exactly one image.");
            }

            var entry = listed.RootElement[0];
            var configName = Text(entry, "Config") ?? throw new ReleaseException("The manifest.json of the image file names no configuration file.");
            var configBytes = Get(configName);

            // A name that holds a digest, <hex>.json or blobs/sha256/<hex>, must match the file.
            if (NamedDigest().Match(Trim(configName)) is { Success: true } named && ContainerContent.DigestOf(configBytes) != $"sha256:{named.Groups["hex"].Value}")
            {
                throw new ReleaseException($"The configuration {configName} has another digest than its name.");
            }

            using var config = JsonDocument.Parse(configBytes);
            if (config.RootElement.ValueKind != JsonValueKind.Object || Text(config.RootElement, "os") is not { } os || Text(config.RootElement, "architecture") is not { } architecture)
            {
                throw new ReleaseException($"The configuration {configName} names no operating system or architecture.");
            }

            var names = Strings(entry, "Layers") ?? throw new ReleaseException("The manifest.json of the image file lists no layer file names.");
            var digests = (config.RootElement.TryGetProperty("rootfs", out var rootfs) && rootfs.ValueKind == JsonValueKind.Object ? Strings(rootfs, "diff_ids") : null) ?? [];
            if (names.Count != digests.Count)
            {
                throw new ReleaseException($"The configuration {configName} has {digests.Count} layer digests for {names.Count} layers.");
            }

            var layers = names.Zip(digests, (name, digest) => Layer(name, Get(name), digest, limit)).ToList();
            return new ContainerImage(ContainerContent.Of(ConfigType, configBytes), layers, os, architecture, Text(config.RootElement, "variant"));
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or EndOfStreamException or FormatException or InvalidOperationException or ArgumentException or OverflowException)
        {
            throw new ReleaseException($"The image file is not a docker save or OCI layout archive: {exception.Message.TrimEnd('.')}.", exception);
        }
    }

    // A compressed layer goes to the registry as it is. An uncompressed one is compressed the same way every time.
    private static ContainerContent Layer(string name, byte[] stored, string digest, long limit)
    {
        if (stored is [0x28, 0xb5, 0x2f, 0xfd, ..])
        {
            throw new ReleaseException($"The layer {name} is compressed with zstd, which npr doesn't support.");
        }

        var compressed = stored is [0x1f, 0x8b, ..];
        string actual;
        if (compressed)
        {
            using var gzip = new GZipStream(new MemoryStream(stored), CompressionMode.Decompress);
            actual = HashWithin(gzip, limit, name);
        }
        else
        {
            actual = ContainerContent.DigestOf(stored);
        }

        if (actual != digest)
        {
            throw new ReleaseException($"The layer {name} has another digest than the configuration lists.");
        }

        return ContainerContent.Of(LayerType, compressed ? stored : Compress(stored));
    }

    private static string HashWithin(Stream stream, long limit, string name)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long size = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                size += read;
                if (size > limit)
                {
                    throw new ReleaseException($"The layer {name} is over {limit} bytes once uncompressed.");
                }

                hash.AppendData(buffer, 0, read);
            }

            return $"sha256:{Convert.ToHexStringLower(hash.GetHashAndReset())}";
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static byte[] Compress(byte[] tar)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(tar);
        }

        // zlib writes the operating system into the header, so set the time to zero and the system to unknown.
        var bytes = output.ToArray();
        bytes.AsSpan(4, 4).Clear();
        bytes[9] = 255;
        return bytes;
    }

    // The regular files of the archive, which may itself be compressed with gzip.
    private static Dictionary<string, byte[]> Entries(Stream stream, long limit)
    {
        Span<byte> magic = stackalloc byte[2];
        var compressed = stream.ReadAtLeast(magic, 2, throwOnEndOfStream: false) == 2 && magic[0] == 0x1f && magic[1] == 0x8b;
        stream.Position = 0;
        using var reader = new TarReader(compressed ? new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true) : stream, leaveOpen: true);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            // Skipped entries count too, since reading past them takes time.
            if (entry.Length < 0 || entry.Length > limit - total || entry.Length > Array.MaxLength)
            {
                throw new ReleaseException($"The image file holds over {limit} bytes.");
            }

            total += entry.Length;
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                continue;
            }

            var bytes = new byte[entry.Length];
            entry.DataStream?.ReadExactly(bytes);
            if (!files.TryAdd(Trim(entry.Name), bytes))
            {
                throw new ReleaseException($"The image file holds {Trim(entry.Name)} twice.");
            }
        }

        return files;
    }

    private static string Trim(string name) => name.StartsWith("./", StringComparison.Ordinal) ? name[2..] : name;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<string>? Strings(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String)
            ? [.. value.EnumerateArray().Select(item => item.GetString()!)]
            : null;

    private static void Descriptor(Utf8JsonWriter writer, ContainerContent content)
    {
        writer.WriteString("mediaType", content.MediaType);
        writer.WriteString("digest", content.Digest);
        writer.WriteNumber("size", content.Bytes.Length);
    }

    // The relaxed encoder keeps the + of the media types, which the default one escapes.
    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    [GeneratedRegex(@"\A(?:blobs/sha256/(?<hex>[0-9a-f]{64})|(?<hex>[0-9a-f]{64})\.json)\z")]
    private static partial Regex NamedDigest();
}
