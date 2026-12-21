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
        var extra = variant is null ? string.Empty : $",\"variant\":\"{variant}\"";
        var config = Encoding.UTF8.GetBytes($"{{\"os\":\"linux\",\"architecture\":\"{architecture}\"{extra},\"rootfs\":{{\"type\":\"layers\",\"diff_ids\":[\"{Digest(shared)}\",\"{Digest(own)}\"]}}}}");
        var name = $"{Digest(config)[7..]}.json";
        var manifest = Encoding.UTF8.GetBytes($"[{{\"Config\":\"{name}\",\"Layers\":[\"a/layer.tar\",\"b/layer.tar\"]}}]");
        return Tar(("manifest.json", manifest), (name, config), ("a/layer.tar", shared), ("b/layer.tar", own));
    }
}
