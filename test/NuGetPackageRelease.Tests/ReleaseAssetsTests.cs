using System.Security.Cryptography;
using System.Text.Json;

namespace NuGetPackageRelease.Tests;

public sealed class ReleaseAssetsTests : IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly TemporaryDirectory repository = new();
    private readonly TemporaryDirectory artifacts = new();

    private string Retained => Path.Combine(artifacts.Path, "assets");

    [Theory]
    [InlineData("out/*.zip", "out/a.zip", true)]
    [InlineData("out/*.zip", "out/sub/a.zip", false)]
    [InlineData("out/**/*.zip", "out/a.zip", true)]
    [InlineData("out/**/*.zip", "out/x/y/a.zip", true)]
    [InlineData("out/**", "out/x/y/a.zip", true)]
    [InlineData("**/a.zip", "a.zip", true)]
    [InlineData("out/a?.zip", "out/ab.zip", true)]
    [InlineData("out/a?.zip", "out/a/.zip", false)]
    [InlineData("out/[ab].zip", "out/b.zip", true)]
    [InlineData("out/[a-c].zip", "out/c.zip", true)]
    [InlineData("out/[!ab].zip", "out/b.zip", false)]
    [InlineData("out/[!ab].zip", "out/c.zip", true)]
    [InlineData("out/[]].zip", "out/].zip", true)]
    [InlineData("out/[\\^].zip", "out/^.zip", true)]
    [InlineData("out/*.{zip,tar.gz}", "out/a.tar.gz", true)]
    [InlineData("out/*.{zip,tar.gz}", "out/a.tgz", false)]
    [InlineData("out/a+b.zip", "out/a+b.zip", true)]
    [InlineData("out/a,b.zip", "out/a,b.zip", true)]
    [InlineData("out/a.zip", "out/aXzip", false)]
    public void MatchesGlobs(string pattern, string path, bool matches) => Assert.Equal(matches, Glob.Parse(pattern, "assets").IsMatch(path));

    [Theory]
    [InlineData("out/*.zip", "out")]
    [InlineData("out/bin/a.zip", "out/bin")]
    [InlineData("out/*/a.zip", "out")]
    [InlineData("*.zip", "")]
    [InlineData("**/a.zip", "")]
    public void FindsTheLiteralDirectory(string pattern, string directory) => Assert.Equal(directory, Glob.Parse(pattern, "assets").Directory);

    [Theory]
    [InlineData("out/a**.zip", "assets \"out/a**.zip\" may use ** only as a whole path segment.")]
    [InlineData("out/**a/b", "assets \"out/**a/b\" may use ** only as a whole path segment.")]
    [InlineData("out/[ab.zip", "assets \"out/[ab.zip\" has a [ without a matching ].")]
    [InlineData("out/{a,b.zip", "assets \"out/{a,b.zip\" has unbalanced or nested braces.")]
    [InlineData("out/{a,{b}}.zip", "assets \"out/{a,{b}}.zip\" has unbalanced or nested braces.")]
    [InlineData("out/a}.zip", "assets \"out/a}.zip\" has unbalanced or nested braces.")]
    [InlineData("out/[", "assets \"out/[\" has a [ without a matching ].")]
    [InlineData("out/[z-a].zip", "assets \"out/[z-a].zip\" is not a valid glob.")]
    public void RejectsInvalidGlobs(string pattern, string message) => Assert.Equal(message, Assert.Throws<ReleaseException>(() => Glob.Parse(pattern, "assets")).Message);

    [Theory]
    [InlineData("a.zip", false)]
    [InlineData("a*.zip", true)]
    [InlineData("a?.zip", true)]
    [InlineData("a[1].zip", true)]
    [InlineData("a{1,2}.zip", true)]
    public void DetectsWildcards(string text, bool wildcards) => Assert.Equal(wildcards, Glob.HasWildcards(text));

    [Fact]
    public void SelectsAFileByItsExactNameWithGlobCharacters()
    {
        repository.Write("out/[id]/widget.zip", "literal");
        repository.Write("out/i/gadget.zip", "glob");

        Assert.Equal(["gadget.zip", "widget.zip"], Retain(["out/[id]/widget.zip", "out/[id]/gadget.zip"]).Files.Select(file => file.Name));
    }

    [Fact]
    public void CopiesMatchingFilesUnchangedWithAnInventory()
    {
        repository.Write("out/widget-linux.zip", "linux");
        repository.Write("out/nested/widget-windows.zip", "windows");
        repository.Write("out/notes.txt", "notes");
        repository.Write("docs/SHA256SUMS", "sums");

        var assets = Retain(["out/**/*.zip", "docs/SHA256SUMS"]);

        Assert.Equal(["SHA256SUMS", "widget-linux.zip", "widget-windows.zip"], assets.Files.Select(file => file.Name));
        Assert.Equal(Retained, assets.Directory);
        Assert.Equal(Path.Combine(Retained, "Example.Widget-1.2.3.assets.json"), assets.Inventory);
        Assert.Equal("linux", File.ReadAllText(Path.Combine(Retained, "widget-linux.zip")));
        Assert.Equal("windows", File.ReadAllText(Path.Combine(Retained, "widget-windows.zip")));
        Assert.Equal([.. assets.Files.Select(file => Path.Combine(Retained, file.Name)), assets.Inventory], assets.Paths);
        var linux = assets.Files.Single(file => file.Name == "widget-linux.zip");
        Assert.Equal(5, linux.Size);
        Assert.Equal(Sha256("linux"), linux.Sha256);
        var inventory = File.ReadAllText(assets.Inventory!);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(assets.Inventory!))), assets.InventorySha256);
        Assert.EndsWith("}\n", inventory, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", inventory, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(inventory);
        Assert.Equal("Example.Widget", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("1.2.3", json.RootElement.GetProperty("version").GetString());
        Assert.Equal(Commit, json.RootElement.GetProperty("commit").GetString());
        var first = json.RootElement.GetProperty("assets")[0];
        Assert.Equal("SHA256SUMS", first.GetProperty("name").GetString());
        Assert.Equal(4, first.GetProperty("size").GetInt64());
        Assert.Equal(Sha256("sums"), first.GetProperty("sha256").GetString());
    }

    [Fact]
    public void MatchesAFileOnlyOnce()
    {
        repository.Write("out/a.zip", "a");

        var assets = Retain(["out/*.zip", "out/a.zip"]);

        Assert.Equal("a.zip", Assert.Single(assets.Files).Name);
    }

    [Theory]
    [InlineData("out/*.zip")]
    [InlineData("missing/*.zip")]
    [InlineData("*.tar.gz")]
    public void RejectsAPatternWithoutMatches(string pattern)
    {
        repository.Write("out/a.txt", "a");
        Assert.Equal($"The assets pattern \"{pattern}\" matches no file.", Assert.Throws<ReleaseException>(() => Retain([pattern])).Message);
    }

    [Theory]
    [InlineData("**/hidden.zip")]
    [InlineData(".git/out/*.zip")]
    [InlineData("out/.git/*.zip")]
    public void NeverSelectsFilesInGit(string pattern)
    {
        repository.Write(".git/out/hidden.zip", "hidden");
        repository.Write("out/.git/hidden.zip", "hidden");
        Assert.Equal($"The assets pattern \"{pattern}\" matches no file.", Assert.Throws<ReleaseException>(() => Retain([pattern])).Message);
    }

    [Fact]
    public void RejectsAPatternThatMatchesADirectoryOnly()
    {
        repository.Write("out/a.zip/inner.txt", "a");
        Assert.Equal("The assets pattern \"out/a.zip\" matches no file.", Assert.Throws<ReleaseException>(() => Retain(["out/a.zip"])).Message);
    }

    [Fact]
    public void RejectsDuplicateNames()
    {
        repository.Write("out/linux/widget.zip", "linux");
        repository.Write("out/windows/widget.zip", "windows");
        Assert.Equal("The release assets out/linux/widget.zip and out/windows/widget.zip have the same name widget.zip.", Assert.Throws<ReleaseException>(() => Retain(["out/**/*.zip"])).Message);
    }

    [Fact]
    public void RejectsNamesThatDifferOnlyInCase()
    {
        repository.Write("out/a/Widget.zip", "a");
        repository.Write("out/b/widget.zip", "b");
        Assert.Contains("have the same name", Assert.Throws<ReleaseException>(() => Retain(["out/**/*.zip"])).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Example.Widget.1.2.3.nupkg")]
    [InlineData("example.widget.1.2.3.SNUPKG")]
    [InlineData("release.bundle")]
    [InlineData("Example.Widget-1.2.3.assets.json")]
    public void RejectsReservedNames(string name)
    {
        repository.Write($"out/{name}", "x");
        Assert.Equal($"The release asset out/{name} has the same name as a package, the inventory, or the recovery bundle of the release.", Assert.Throws<ReleaseException>(() => Retain(["out/*"])).Message);
    }

    [Theory]
    [InlineData("widget linux.zip")]
    [InlineData(".hidden")]
    [InlineData("widget.")]
    [InlineData("widget+linux.zip")]
    public void RejectsNamesThatGitHubWouldChange(string name)
    {
        if (OperatingSystem.IsWindows() && name.EndsWith('.'))
        {
            Assert.Skip("Windows removes a final period from file names.");
        }

        repository.Write($"out/{name}", "x");
        Assert.Equal($"The release asset out/{name} needs a name of letters, digits, '.', '_', and '-' that does not start or end with '.', because GitHub renames other release assets.", Assert.Throws<ReleaseException>(() => Retain(["out/*"])).Message);
    }

    [Fact]
    public void RejectsSymbolicLinks()
    {
        repository.Write("out/real.zip", "real");
        Link(() => File.CreateSymbolicLink(Path.Combine(repository.Path, "out", "link.zip"), Path.Combine(repository.Path, "out", "real.zip")));
        Assert.Equal("The release asset out/link.zip is a symbolic link. Assets must be regular files.", Assert.Throws<ReleaseException>(() => Retain(["out/*.zip"])).Message);
    }

    [Fact]
    public void DoesNotWalkIntoLinkedDirectories()
    {
        using var outside = new TemporaryDirectory();
        outside.Write("a.zip", "a");
        repository.Write("out/b.zip", "b");
        Link(() => Directory.CreateSymbolicLink(Path.Combine(repository.Path, "out", "linked"), outside.Path));

        Assert.Equal("b.zip", Assert.Single(Retain(["out/**/*.zip"]).Files).Name);
        Assert.Equal("assets must not pass through a symbolic link, but \"out/linked\" does.", Assert.Throws<ReleaseException>(() => Retain(["out/linked/*.zip"])).Message);
    }

    [Fact]
    public void DetectsChangedCopies()
    {
        repository.Write("out/a.zip", "a");
        repository.Write("out/b.zip", "b");
        var assets = Retain(["out/*.zip"]);
        assets.Verify();

        File.WriteAllText(Path.Combine(Retained, "a.zip"), "changed");
        Assert.Equal($"The retained release asset {Path.Combine(Retained, "a.zip")} changed after it was built.", Assert.Throws<ReleaseException>(assets.Verify).Message);

        File.WriteAllText(Path.Combine(Retained, "a.zip"), "a");
        File.Delete(Path.Combine(Retained, "b.zip"));
        Assert.Contains("b.zip changed after it was built.", Assert.Throws<ReleaseException>(assets.Verify).Message, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(Retained, "b.zip"), "b");
        File.AppendAllText(assets.Inventory!, " ");
        Assert.Contains(".assets.json changed after it was built.", Assert.Throws<ReleaseException>(assets.Verify).Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        repository.Dispose();
        artifacts.Dispose();
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    private static void Link(Action create)
    {
        try
        {
            create();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not allow creating symbolic links.");
        }
    }

    private ReleaseAssets Retain(IReadOnlyList<string> patterns) =>
        ReleaseAssets.Retain(repository.Path, patterns, null, Retained, "Example.Widget", ReleaseVersion.Parse("1.2.3"), Commit, ["Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg"]);
}
