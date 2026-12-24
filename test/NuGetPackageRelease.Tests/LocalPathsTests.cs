namespace NuGetPackageRelease.Tests;

public sealed class LocalPathsTests
{
    private static readonly string Base = OperatingSystem.IsWindows() ? @"C:\work" : "/work";

    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Fact]
    public void HidesTheFoldersAndKeepsTheRest()
    {
        var root = Path.Combine(Base, "widget");
        var packages = Path.Combine(root, "packages");
        var text = $"{Path.Combine(root, "a.cs")}(1,2): error in '{root}', {Path.Combine(packages, "b")}, {Path.Combine(Path.GetTempPath(), "c")}, and {Path.Combine(Home, "d")}.";

        var hidden = LocalPaths.Hide(text, (root, "."), (packages + Path.DirectorySeparatorChar, "<packages>"));

        Assert.Equal("./a.cs(1,2): error in '.', <packages>/b, <temp>/c, and ~/d.", hidden.Replace('\\', '/'));
    }

    [Fact]
    public void KeepsLongerNamesAndUrls()
    {
        var text = $"{Base}shop/a {Base}-2/a https://example.com/work/a a/work";

        Assert.Equal(text, LocalPaths.Hide(text, (Base, ".")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("relative")]
    public void IgnoresAFolderThatIsNotOne(string folder) => Assert.Equal("relative / a", LocalPaths.Hide("relative / a", (folder, ".")));

    [Fact]
    public void HidesBothFormsOfAMacFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS has /private.");
        Assert.Equal("./a ./b", LocalPaths.Hide("/private/work/a /work/b", ("/work", ".")));
        Assert.Equal("./a ./b", LocalPaths.Hide("/private/work/a /work/b", ("/private/work", ".")));
    }
}
