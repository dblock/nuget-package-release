namespace NuGetPackageRelease.Tests;

public class VersionFileTests
{
    private const string Props = """
        <Project>
          <!-- <Version>9.9.9</Version> -->
          <PropertyGroup>
            <Version>1.2.3</Version>
            <Authors>Example</Authors>
          </PropertyGroup>
        </Project>

        """;

    [Fact]
    public void FindsDirectoryBuildProps()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("Directory.Build.props", Props);
        directory.Write("src/Widget/Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PackageId>Widget</PackageId></PropertyGroup></Project>");
        var file = VersionFile.Find(directory.Path);
        Assert.Equal("Directory.Build.props", file.RelativePath);
        Assert.Equal(ReleaseVersion.Parse("1.2.3"), file.Version);
        Assert.Equal(Props.Replace("<Version>1.2.3</Version>", "<Version>1.2.4</Version>", StringComparison.Ordinal), file.WithVersion(file.Version.NextPatch));
    }

    [Fact]
    public void FindsASingleProject()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("src/Widget/Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup>\r\n    <Version> 0.1.0 </Version>\r\n  </PropertyGroup>\r\n</Project>\r\n");
        directory.Write("src/Widget/bin/Release/Widget.csproj", Props);
        directory.Write(".git/Widget.csproj", Props);
        var file = VersionFile.Find(directory.Path);
        Assert.Equal("src/Widget/Widget.csproj", file.RelativePath);
        Assert.Equal(Path.Combine(directory.Path, "src", "Widget", "Widget.csproj"), file.Path);
        Assert.Equal("<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup>\r\n    <Version>0.2.0</Version>\r\n  </PropertyGroup>\r\n</Project>\r\n", file.WithVersion(ReleaseVersion.Parse("0.2.0")));
    }

    [Fact]
    public void SkipsBuildOutputPackagesAndHiddenFiles()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("Directory.Build.props", Props);
        foreach (var skipped in new[] { "bin/Widget.csproj", "src/obj/Debug/Widget.csproj", "node_modules/widget/Widget.fsproj", "src/.vs/Widget.vbproj", ".Widget.csproj", "src/.Directory.Build.props" })
        {
            directory.Write(skipped, "Not XML.");
        }

        directory.Write("src/binary/Widget.csproj", "<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>");
        directory.Write("src/Bin/directory.build.PROPS", "<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>");
        var exception = Assert.Throws<ReleaseException>(() => VersionFile.Find(directory.Path));
        Assert.Equal("More than one file sets <Version>: Directory.Build.props, src/Bin/directory.build.PROPS, src/binary/Widget.csproj. Keep one shared version, or set version-file in npr.json.", exception.Message);
    }

    [Fact]
    public void UsesAConfiguredFile()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("Directory.Build.props", Props);
        directory.Write("build/Version.props", Props.Replace("1.2.3", "2.0.0", StringComparison.Ordinal));
        Assert.Equal(ReleaseVersion.Parse("2.0.0"), VersionFile.Find(directory.Path, "build/Version.props").Version);
    }

    [Fact]
    public void RejectsNoVersion()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("Widget.csproj", "<Project><PropertyGroup /></Project>");
        var exception = Assert.Throws<ReleaseException>(() => VersionFile.Find(directory.Path));
        Assert.Equal("No Directory.Build.props or project file sets <Version>. Add <Version>0.1.0</Version>, or set version-file in npr.json.", exception.Message);
    }

    [Fact]
    public void RejectsManyVersions()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("src/A/A.csproj", Props);
        directory.Write("src/B/B.fsproj", Props);
        var exception = Assert.Throws<ReleaseException>(() => VersionFile.Find(directory.Path));
        Assert.Equal("More than one file sets <Version>: src/A/A.csproj, src/B/B.fsproj. Keep one shared version, or set version-file in npr.json.", exception.Message);
    }

    [Theory]
    [InlineData("missing.props", "The version file \"missing.props\" does not exist.")]
    [InlineData("empty.props", "The version file \"empty.props\" does not set <Version>.")]
    [InlineData("../outside.props", "version-file must stay inside the repository, not \"../outside.props\".")]
    public void RejectsABadConfiguredFile(string configured, string message)
    {
        using var directory = new TemporaryDirectory();
        directory.Write("empty.props", "<Project />");
        var exception = Assert.Throws<ReleaseException>(() => VersionFile.Find(directory.Path, configured));
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("<Project><PropertyGroup><Version>1.0.0</Version><Version>1.0.1</Version></PropertyGroup></Project>", "Directory.Build.props must set <Version> exactly once, without a condition.")]
    [InlineData("<Project><PropertyGroup Condition=\"'$(CI)' == 'true'\"><Version>1.0.0</Version></PropertyGroup></Project>", "Directory.Build.props must set <Version> exactly once, without a condition.")]
    [InlineData("<Project><PropertyGroup><Version Condition=\"true\">1.0.0</Version></PropertyGroup></Project>", "Directory.Build.props must set <Version> exactly once, without a condition.")]
    [InlineData("<Project><PropertyGroup><Version >1.0.0</Version></PropertyGroup></Project>", "Directory.Build.props must set <Version> as a single plain <Version>X.Y.Z</Version> element.")]
    [InlineData("<Project><PropertyGroup><Version>$(Base).1</Version></PropertyGroup></Project>", "\"$(Base).1\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1.")]
    [InlineData("<Project><PropertyGroup><Version>1.0.0-beta+1</Version></PropertyGroup></Project>", "\"1.0.0-beta+1\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1.")]
    public void RejectsUnusableVersions(string props, string message)
    {
        using var directory = new TemporaryDirectory();
        directory.Write("Directory.Build.props", props);
        var exception = Assert.Throws<ReleaseException>(() => VersionFile.Find(directory.Path));
        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public void RejectsInvalidXml()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("Directory.Build.props", "<Project>");
        var exception = Assert.Throws<ReleaseException>(() => VersionFile.Find(directory.Path));
        Assert.StartsWith("Directory.Build.props is not valid XML: ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IgnoresOtherVersionElements()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("Directory.Build.props", Props);
        directory.Write("Widget.csproj", "<Project><ItemGroup><PackageReference Include=\"A\"><Version>1.0.0</Version></PackageReference></ItemGroup></Project>");
        Assert.Equal("Directory.Build.props", VersionFile.Find(directory.Path).RelativePath);
    }
}
