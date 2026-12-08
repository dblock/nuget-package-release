namespace Release.Tests;

public sealed class ReleaseTests : IDisposable
{
    private readonly ReleaseTestProject project = ReleaseTestProject.Create();
    private readonly List<string> notices = [];

    public ReleaseTests()
    {
        var framework = $"net{project.Runner.Check(["dotnet", "--version"], project.Path).Split('.')[0]}.0";
        project.Write("nuget.config", "<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        project.Write(".gitignore", "bin/\nobj/\n");
        project.Write("Directory.Build.props", $"<Project>\n  <PropertyGroup>\n    <Version>2.0.0</Version>\n    <TargetFramework>{framework}</TargetFramework>\n    <Authors>Example</Authors>\n    <Description>An example.</Description>\n  </PropertyGroup>\n</Project>\n");
        project.Write("Widget/Widget.cs", "namespace Example;\n\npublic static class Widget\n{\n    public static string Name => \"widget\";\n}\n");
        project.Write("CHANGELOG.md", "# Changelog\n\n## 2.0.0 (Next)\n\n- A widget.\n- Your contribution here.\n");
        project.Write("README.md", "# Widget\n\n```sh\ndotnet add package Example.Widget --version 1.0.0\n```\n");
        project.Write("npr.json", "{\n  \"validation\": [],\n  \"pack\": [\"dotnet\", \"pack\", \"Widget\", \"--configuration\", \"Release\"]\n}\n");
        project.Now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    }

    private void WriteWidget(bool symbols) => project.Write("Widget/Example.Widget.csproj", symbols
        ? "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <IncludeSymbols>true</IncludeSymbols>\n    <SymbolPackageFormat>snupkg</SymbolPackageFormat>\n  </PropertyGroup>\n</Project>\n"
        : "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");

    private (int Code, string Error) Release()
    {
        project.Commit();
        using var output = new StringWriter();
        using var error = new StringWriter { NewLine = "\n" };
        var args = new[] { "release", "--artifact-directory", project.Artifacts };
        var code = ReleaseRunner.Run(args, output, error, notices.Add, project.Host());
        return (code, error.ToString());
    }

    [Fact]
    public void PinsTheVersionInTheReleaseCommitAndNotifiesOnSuccess()
    {
        WriteWidget(symbols: true);

        var (code, error) = Release();

        Assert.True(code == 0, error);
        Assert.Contains("--version 2.0.0", project.RemoteFile("v2.0.0", "README.md"), StringComparison.Ordinal);
        Assert.Equal(["Released Example.Widget 2.0.0."], notices);
    }

    [Fact]
    public void RefusesToPublishALibraryWithoutSymbols()
    {
        WriteWidget(symbols: false);

        var (code, error) = Release();

        Assert.Equal(1, code);
        Assert.Contains("Nothing was published, because Example.Widget has no symbols package.", error, StringComparison.Ordinal);
        Assert.Empty(project.Feed.Packages);
        Assert.Equal(["The release failed: Nothing was published, because Example.Widget has no symbols package."], notices);
    }

    [Fact]
    public void NotifiesWhenTheCommandIsWrong()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = ReleaseRunner.Run(["nonsense"], output, error, notices.Add, project.Host());

        Assert.NotEqual(0, code);
        Assert.StartsWith("The release failed: ", Assert.Single(notices), StringComparison.Ordinal);
    }

    public void Dispose() => project.Dispose();
}
