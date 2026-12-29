using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Builds image files in the shape of <c>docker save</c>.
/// </summary>
internal static class ImageArchive
{
    public static string Digest(byte[] bytes) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";

    public static byte[] Gzip(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(bytes);
        }

        return output.ToArray();
    }

    public static byte[] Tar(params (string Name, byte[] Bytes)[] files)
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, bytes) in files)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(bytes) });
            }
        }

        return output.ToArray();
    }

    /// <summary>
    /// One image with a layer of its own and a layer that every image shares.
    /// </summary>
    public static byte[] Save(string architecture = "amd64", string content = "widget", string? variant = null)
    {
        var shared = Encoding.UTF8.GetBytes("shared layer");
        var own = Encoding.UTF8.GetBytes($"{content} for {architecture} {variant}");
        return Image([shared, own], architecture, variant);
    }

    /// <summary>
    /// One image with these layers.
    /// </summary>
    public static byte[] Image(IReadOnlyList<byte[]> layers, string architecture = "amd64", string? variant = null, string os = "linux")
    {
        var extra = variant is null ? string.Empty : $",\"variant\":\"{variant}\"";
        var config = Encoding.UTF8.GetBytes($"{{\"os\":\"{os}\",\"architecture\":\"{architecture}\"{extra},\"rootfs\":{{\"type\":\"layers\",\"diff_ids\":[{string.Join(',', layers.Select(layer => $"\"{Digest(layer)}\""))}]}}}}");
        var name = $"{Digest(config)[7..]}.json";
        var names = layers.Select((_, index) => $"{(char)('a' + index)}/layer.tar").ToList();
        var manifest = Encoding.UTF8.GetBytes($"[{{\"Config\":\"{name}\",\"Layers\":[{string.Join(',', names.Select(layer => $"\"{layer}\""))}]}}]");
        return Tar([("manifest.json", manifest), (name, config), .. names.Zip(layers)]);
    }

    /// <summary>
    /// A layer of text files.
    /// </summary>
    public static byte[] Layer(params (string Name, string Text)[] files) => Tar([.. files.Select(file => (file.Name, Encoding.UTF8.GetBytes(file.Text)))]);
}
