using System.Formats.Tar;
using System.Text;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// The operating system packages of images, and how an SBOM describes them.
/// </summary>
public sealed class ImageSystemTests
{
    private const string Alpine = "NAME=\"Alpine Linux\"\nID=alpine\nVERSION_ID=3.25.1\n";
    private const string Debian = "ID=debian\nVERSION_ID=\"13\"\n";
    private const string Musl = "C:Q1abc=\nP:musl\nV:1.2.6-r2\nA:x86_64\nL:MIT\no:musl\nF:lib\nR:ld-musl-x86_64.so.1\n\n";
    private const string Ssl = "P:libssl3\nV:3.5.4-r0\nA:x86_64\nL:Apache-2.0\no:openssl\n\n";

    [Fact]
    public void FindsNoSystemInAnImageFromScratch() => Assert.Null(Read([File("widget", "program")]));

    [Fact]
    public void ReadsTheSourceAndTheLicenseOfAlpinePackages()
    {
        var system = Read([Link("etc/os-release", "../usr/lib/os-release"), File("usr/lib/os-release", Alpine), File("lib/apk/db/installed", Musl + Ssl)])!;

        Assert.Equal(("alpine", "3.25.1"), (system.Id, system.Version));
        Assert.Equal(
            [new ImagePackage("apk", "musl", "1.2.6-r2", "x86_64", null, "MIT"), new ImagePackage("apk", "libssl3", "3.5.4-r0", "x86_64", "openssl", "Apache-2.0")],
            system.Packages);
    }

    [Fact]
    public void ReadsTheDatabaseOfWolfiBelowUsr()
    {
        var system = Read([File("etc/os-release", "ID=wolfi\n"), Link("lib", "usr/lib"), File("./usr/lib/apk/db/installed", Musl)])!;

        Assert.Equal(("wolfi", null), (system.Id, system.Version));
        Assert.Equal(["musl"], Names(system));
    }

    [Fact]
    public void PrefersTheReleaseFileInEtc()
    {
        var system = Read(
            [File("usr/lib/os-release", Alpine), Link("etc/os-release", "../usr/lib/os-release"), File("lib/apk/db/installed", Musl)],
            [File("etc/os-release", "ID=derived\nVERSION_ID=\"\"\n")])!;

        Assert.Equal(("derived", null), (system.Id, system.Version));
    }

    [Fact]
    public void LeavesOutRemovedDebianPackages()
    {
        const string Status = """
            Package: libc6
            Status: install ok installed
            Architecture: amd64
            Source: glibc (2.41-12)
            Version: 2.41-12+deb13u1
            Description: GNU C Library
             Version: not a field

            Package: gone
            Status: deinstall ok config-files
            Architecture: amd64
            Version: 1

            Package: held
            Status: hold ok installed
            Architecture: all
            Source: other
            Version: 1:2.0
            """;

        var system = Read([File("usr/lib/os-release", Debian), File("var/lib/dpkg/status", Status)])!;

        Assert.Equal("13", system.Version);
        Assert.Equal(
            [new ImagePackage("deb", "libc6", "2.41-12+deb13u1", "amd64", "glibc@2.41-12", null), new ImagePackage("deb", "held", "1:2.0", "all", "other", null)],
            system.Packages);
    }

    [Fact]
    public void ReadsAFileForEachDistrolessPackage()
    {
        var system = Read(
            [
                File("usr/lib/os-release", Debian),
                File("var/lib/dpkg/status.d/base-files", "Package: base-files\nVersion: 13\nArchitecture: amd64\n"),
                File("var/lib/dpkg/status.d/base-files.md5sums", "0  etc/passwd\n"),
            ],
            [File("var/lib/dpkg/status.d/tzdata", "Package: tzdata\nVersion: 2026c-0\nArchitecture: all\n")])!;

        Assert.Equal(["base-files", "tzdata"], Names(system));
    }

    [Fact]
    public void ReplacesAndRemovesFilesOfEarlierLayers()
    {
        TarEntry[] Base() => [File("usr/lib/os-release", Alpine), File("lib/apk/db/installed", Musl)];

        Assert.Equal(["musl", "libssl3"], Names(Read(Base(), [Directory("lib/apk/db/"), File("lib/apk/db/installed", Musl + Ssl)])!));

        // An opaque directory hides earlier layers, and keeps the files of its own layer before and after it.
        Assert.Equal(["libssl3"], Names(Read(Base(), [File("lib/apk/db/installed", Ssl), File("lib/apk/.wh..wh..opq", string.Empty)])!));

        // A link that replaces a directory hides the files in it.
        Assert.Equal(["libssl3"], Names(Read(Base(), [Link("lib", "usr/lib"), File("usr/lib/apk/db/installed", Ssl)])!));

        foreach (var removed in new[] { "lib/apk/db/.wh.installed", ".wh.lib", "lib/.wh..wh..opq" })
        {
            Refuses("it is based on alpine and has no apk or dpkg packages", Base(), [File(removed, string.Empty)]);
        }

        // Everything of the base can go.
        Assert.Null(Read(Base(), [File(".wh..wh..opq", string.Empty)]));
    }

    [Theory]
    [InlineData("var/lib/rpm/Packages")]
    [InlineData("usr/lib/sysimage/rpm/rpmdb.sqlite")]
    [InlineData("var/lib/pacman/local/zlib-1.3-1/desc")]
    public void RefusesDatabasesThatItCannotRead(string database)
    {
        var reason = $"npr cannot read {database}";
        TarEntry[] Mixed() => [File("usr/lib/os-release", Alpine), File("lib/apk/db/installed", Musl), File(database, "packages")];

        // CentOS 6 has no os-release file.
        Refuses(reason, [File(database, "packages")]);
        Refuses(reason, Mixed());
        Refuses(reason, [Link(database, "/data/packages")]);
        Assert.Null(Read([File(database, string.Empty)]));

        // A later layer can remove or empty it.
        var separator = database.LastIndexOf('/');
        foreach (var later in new[] { $"{database[..separator]}/.wh.{database[(separator + 1)..]}", database })
        {
            Assert.Equal(["musl"], Names(Read(Mixed(), [File(later, string.Empty)])!));
        }
    }

    [Fact]
    public void RefusesSystemsThatItCannotRead()
    {
        Refuses("it is based on fedora and has no apk or dpkg packages", [File("etc/os-release", "ID=\"fedora\"\n")]);
        Refuses("it has no readable os-release file", [File("lib/apk/db/installed", Musl)]);
        Refuses("it has no readable os-release file", [Link("etc/os-release", "/opt/os-release")]);
        Refuses("its os-release file has no ID", [File("etc/os-release", "NAME=x\n")]);
        Refuses("lib/apk/db/installed is a link", [File("etc/os-release", Alpine), Link("lib/apk/db/installed", "/data/installed")]);
        Refuses("var/lib/dpkg/status.d is a link", [File("etc/os-release", Debian), File("var/lib/dpkg/status", "Package: a\nVersion: 1\nArchitecture: all\n"), Link("var/lib/dpkg/status.d", "/data")]);
        Refuses("a package in lib/apk/db/installed has no V field", [File("etc/os-release", Alpine), File("lib/apk/db/installed", "P:musl\nA:x86_64\n")]);
        Refuses("it is a windows image", ImageArchive.Image([], os: "windows"));

        var error = Assert.Throws<ReleaseException>(() => Read(ImageArchive.Image([Encoding.UTF8.GetBytes(new string('x', 1024))])));
        Assert.StartsWith("A layer of the image is damaged. ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesDatabasesThatAreTooLarge()
    {
        const int Limit = 1 << 20;
        TarEntry[] Files(int first, int count) => [.. Enumerable.Range(first, count).Select(index => File($"var/lib/dpkg/status.d/{index}", new string('x', Limit)))];
        void RefusesAtLimit(string reason, params TarEntry[][] layers) => Refuses(reason, () => ImageSystem.Read(Open(Build(layers)), Limit));

        Refuses("etc/os-release is larger than 64 MiB", [File("etc/os-release", new string('x', (64 << 20) + 1))]);
        RefusesAtLimit("var/lib/dpkg/status is larger than 1 MiB", [File("var/lib/dpkg/status", new string('x', Limit + 1))]);
        RefusesAtLimit("its package databases are larger than 4 MiB", Files(0, 5));
        RefusesAtLimit("its package databases are larger than 4 MiB", Files(0, 4), Files(4, 1));

        // A database that a later layer replaces does not count.
        RefusesAtLimit("it has no readable os-release file", Files(0, 4), Files(0, 4));
    }

    [Fact]
    public void DescribesImagesWithTheirPackages()
    {
        using var directory = new TemporaryDirectory();
        byte[] Image(string architecture, string? variant = null) => ImageArchive.Image(
            [ImageArchive.Layer(("etc/os-release", Debian), ("var/lib/dpkg/status", $"Package: tzdata\nArchitecture: all\nVersion: 1:2026c-0+deb13u1\n\nPackage: libc6\nArchitecture: {architecture}\nSource: glibc (2.41-12)\nVersion: 2.41-12+b1\n"))],
            architecture,
            variant);
        var files = new Dictionary<string, byte[]>
        {
            ["debian-amd64.tar"] = Image("amd64"),
            ["debian-arm.tar"] = Image("arm", "v7"),
            ["scratch.tar"] = ImageArchive.Image([ImageArchive.Layer(("widget", "program"))]),
            ["wolfi.tar"] = ImageArchive.Image([ImageArchive.Layer(("etc/os-release", "ID=wolfi\n"), ("usr/lib/apk/db/installed", "P:PQC-musl\nV:1-r0\nA:x86_64\nL:MIT\n"))]),
            ["notes.txt"] = "not an image"u8.ToArray(),
        };
        var paths = files.Select(file =>
        {
            var path = Path.Combine(directory.Path, file.Key);
            System.IO.File.WriteAllBytes(path, file.Value);
            return path;
        });
        static ContainerTarget Target(string repository, string images) => new() { Registry = "registry.example.com", Repository = repository, Images = [images] };
        string Url(string name, string file, string architecture) =>
            $"pkg:oci/{name}@{ContainerImage.Read(new MemoryStream(files[file])).Manifest().Digest}?arch={architecture}&repository_url=registry.example.com%2Fexample%2F{name}";

        var images = ImageComponents.Of([Target("example/widget", "debian-*.tar"), Target("example/scratch", "scratch.tar"), Target("example/wolfi", "wolfi.tar"), Target("example/copy", "wolfi.tar")], paths, ReleaseVersion.Parse("1.2.3"));

        Assert.Equal(
            [
                Url("widget", "debian-amd64.tar", "amd64"), Url("widget", "debian-arm.tar", "arm"), Url("scratch", "scratch.tar", "amd64"),
                Url("wolfi", "wolfi.tar", "amd64"), Url("copy", "wolfi.tar", "amd64"),
            ],
            images.Select(image => (string)image.Image["bom-ref"]!));
        Assert.Equal(
            $$"""{"type":"container","bom-ref":"{{Url("widget", "debian-arm.tar", "arm")}}","name":"registry.example.com/example/widget","version":"1.2.3","description":"Container image for linux/arm/v7","purl":"{{Url("widget", "debian-arm.tar", "arm")}}"}""",
            Json(images[1].Image));
        const string Libc = "pkg:deb/debian/libc6@2.41-12%2Bb1?arch=arm&distro=debian-13&upstream=glibc%402.41-12";
        Assert.Equal(
            [
                """{"type":"operating-system","bom-ref":"os/debian-13","name":"debian","version":"13"}""",
                """{"type":"library","bom-ref":"pkg:deb/debian/tzdata@1:2026c-0%2Bdeb13u1?arch=all&distro=debian-13","name":"tzdata","version":"1:2026c-0+deb13u1","purl":"pkg:deb/debian/tzdata@1:2026c-0%2Bdeb13u1?arch=all&distro=debian-13"}""",
                $$"""{"type":"library","bom-ref":"{{Libc}}","name":"libc6","version":"2.41-12+b1","purl":"{{Libc}}"}""",
            ],
            images[1].Contents.Select(Json));
        Assert.Empty(images[2].Contents);
        Assert.Equal(
            [
                """{"type":"operating-system","bom-ref":"os/wolfi","name":"wolfi"}""",
                """{"type":"library","bom-ref":"pkg:apk/wolfi/pqc-musl@1-r0?arch=x86_64&distro=wolfi","name":"PQC-musl","version":"1-r0","purl":"pkg:apk/wolfi/pqc-musl@1-r0?arch=x86_64&distro=wolfi","licenses":[{"license":{"name":"MIT"}}]}""",
            ],
            images[3].Contents.Select(Json));
    }

    [Fact]
    public void NamesTheFileOfAnImageThatItCannotRead()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "widget.tar");
        System.IO.File.WriteAllBytes(path, ImageArchive.Image([ImageArchive.Layer(("etc/os-release", "ID=fedora\n"))]));

        var error = Assert.Throws<ReleaseException>(() => ImageComponents.Of([new ContainerTarget { Registry = "ghcr.io", Repository = "example/widget", Images = ["*"] }], [path], ReleaseVersion.Parse("1.2.3")));

        Assert.Equal("Describing widget.tar in the SBOM failed. Cannot list the operating system packages of the image, because it is based on fedora and has no apk or dpkg packages. Set \"sbom\" to the path of an SBOM that your project builds.", error.Message);
    }

    private static string Json(JsonObject component) => component.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static IEnumerable<string> Names(ImageSystem system) => system.Packages.Select(package => package.Name);

    private static ImageSystem? Read(params TarEntry[][] layers) => Read(Build(layers));

    private static ImageSystem? Read(byte[] image) => ImageSystem.Read(Open(image));

    private static byte[] Build(TarEntry[][] layers) => ImageArchive.Image([.. layers.Select(Layer)]);

    private static ContainerImage Open(byte[] image) => ContainerImage.Read(new MemoryStream(image));

    private static void Refuses(string reason, params TarEntry[][] layers) => Refuses(reason, Build(layers));

    private static void Refuses(string reason, byte[] image) => Refuses(reason, () => Read(image));

    private static void Refuses(string reason, Func<ImageSystem?> read)
    {
        var error = Assert.Throws<ReleaseException>(read);
        Assert.Equal($"Cannot list the operating system packages of the image, because {reason}. Set \"sbom\" to the path of an SBOM that your project builds.", error.Message);
    }

    private static byte[] Layer(TarEntry[] entries)
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, TarEntryFormat.Gnu, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                writer.WriteEntry(entry);
            }
        }

        return output.ToArray();
    }

    private static GnuTarEntry File(string path, string contents) => new(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(contents)) };

    private static GnuTarEntry Link(string path, string target) => new(TarEntryType.SymbolicLink, path) { LinkName = target };

    private static GnuTarEntry Directory(string path) => new(TarEntryType.Directory, path);
}
