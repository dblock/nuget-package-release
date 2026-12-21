using System.Text;

namespace NuGetPackageRelease.Tests;

public sealed class ContainerImageTests
{
    private static readonly byte[] Layer = Encoding.UTF8.GetBytes("layer contents");

    private static ContainerImage Read(byte[] bytes, long limit = 1 << 20) => ContainerImage.Read(new MemoryStream(bytes), limit);

    private static string Fails(byte[] bytes, long limit = 1 << 20) => Assert.Throws<ReleaseException>(() => Read(bytes, limit)).Message;

    private static byte[] Config(string diffId) => Encoding.UTF8.GetBytes($$$"""{"os":"linux","architecture":"amd64","rootfs":{"diff_ids":["{{{diffId}}}"]}}""");

    private static byte[] Layout(byte[] stored, string? diffId = null, string? configName = null)
    {
        var config = Config(diffId ?? ImageArchive.Digest(Layer));
        configName ??= $"blobs/sha256/{ImageArchive.Digest(config)[7..]}";
        var manifest = Encoding.UTF8.GetBytes($$"""[{"Config":"{{configName}}","Layers":["./blobs/sha256/layer"]}]""");
        return ImageArchive.Tar(("./manifest.json", manifest), (configName, config), ("blobs/sha256/layer", stored));
    }

    [Fact]
    public void GivesTheSameManifestForAPlainAndACompressedArchive()
    {
        var plain = ImageArchive.Save();

        var manifest = Read(plain).Manifest();

        Assert.Equal(manifest.Digest, Read(ImageArchive.Gzip(plain)).Manifest().Digest);
        Assert.Contains("application/vnd.oci.image.manifest.v1+json", Encoding.UTF8.GetString(manifest.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void CompressesAPlainLayerWithoutATimeOrASystem()
    {
        var layer = Read(Layout(Layer)).Layers.Single();

        Assert.Equal([0x1f, 0x8b, 8, 0, 0, 0, 0, 0], layer.Bytes[..8]);
        Assert.Equal(255, layer.Bytes[9]);
        Assert.Equal(ImageArchive.Digest(layer.Bytes), layer.Digest);
    }

    [Fact]
    public void PushesACompressedLayerAsItIs()
    {
        var stored = ImageArchive.Gzip(Layer);

        Assert.Equal(stored, Read(Layout(stored)).Layers.Single().Bytes);
    }

    [Fact]
    public void RejectsALayerWithAnotherDigest()
    {
        Assert.Equal("The layer ./blobs/sha256/layer has another digest than the configuration lists.", Fails(Layout(Layer, ImageArchive.Digest([1]))));
        Assert.Equal("The layer ./blobs/sha256/layer has another digest than the configuration lists.", Fails(Layout(ImageArchive.Gzip([1]))));
    }

    [Fact]
    public void RejectsZstdLayers() => Assert.Equal("The layer ./blobs/sha256/layer is compressed with zstd, which npr doesn't support.", Fails(Layout([0x28, 0xb5, 0x2f, 0xfd, 0])));

    [Fact]
    public void RejectsAConfigurationThatDoesNotMatchItsName()
    {
        var name = $"{new string('a', 64)}.json";

        Assert.Equal($"The configuration {name} has another digest than its name.", Fails(Layout(Layer, configName: name)));
    }

    [Fact]
    public void RejectsOversizedAndRepeatedFiles()
    {
        Assert.Equal("The image file holds over 10 bytes.", Fails(ImageArchive.Save(), 10));
        Assert.Equal("The layer ./blobs/sha256/layer is over 1000 bytes once uncompressed.", Fails(Layout(ImageArchive.Gzip(new byte[5000])), 1000));
        Assert.Equal("The image file holds a twice.", Fails(ImageArchive.Tar(("a", [1]), ("./a", [2]))));
    }

    [Theory]
    [InlineData(null, "The image file holds no manifest.json.")]
    [InlineData("[]", "The manifest.json of the image file doesn't list exactly one image.")]
    [InlineData("[{}, {}]", "The manifest.json of the image file doesn't list exactly one image.")]
    [InlineData("[{}]", "The manifest.json of the image file names no configuration file.")]
    [InlineData("""[{"Config": "missing"}]""", "The image file holds no missing.")]
    [InlineData("""[{"Config": "bare"}]""", "The configuration bare names no operating system or architecture.")]
    [InlineData("""[{"Config": "platform"}]""", "The manifest.json of the image file lists no layer file names.")]
    [InlineData("""[{"Config": "platform", "Layers": ["bare"]}]""", "The configuration platform has 0 layer digests for 1 layers.")]
    public void RejectsOtherArchives(string? manifest, string message)
    {
        List<(string, byte[])> files = [("bare", "{}"u8.ToArray()), ("platform", """{"os":"linux","architecture":"arm"}"""u8.ToArray())];
        if (manifest is not null)
        {
            files.Add(("manifest.json", Encoding.UTF8.GetBytes(manifest)));
        }

        Assert.Equal(message, Fails(ImageArchive.Tar([.. files])));
    }

    [Fact]
    public void RejectsAStringThatIsNotUnicode()
    {
        var message = Fails(ImageArchive.Tar(("manifest.json", Encoding.UTF8.GetBytes("""[{"Config": "\ud800"}]"""))));

        Assert.StartsWith("The image file is not a docker save or OCI layout archive:", message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAFileThatIsNotAnArchive()
    {
        var message = Fails(Encoding.UTF8.GetBytes(new string('x', 2048)));

        Assert.StartsWith("The image file", message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndexesOneImagePerPlatformInAFixedOrder()
    {
        var images = new[] { Read(ImageArchive.Save("arm64")), Read(ImageArchive.Save("amd64")), Read(ImageArchive.Save("arm", variant: "v7")) };

        var index = ContainerImage.Index(images);

        Assert.Equal(index.Bytes, ContainerImage.Index([.. images.Reverse()]).Bytes);
        using var json = System.Text.Json.JsonDocument.Parse(index.Bytes);
        Assert.Equal(["amd64", "arm", "arm64"], json.RootElement.GetProperty("manifests").EnumerateArray().Select(entry => entry.GetProperty("platform").GetProperty("architecture").GetString()));
        Assert.Equal("Two container images are for the platform linux/amd64.", Assert.Throws<ReleaseException>(() => ContainerImage.Index([images[1], Read(ImageArchive.Save("amd64", "other"))])).Message);
    }
}
