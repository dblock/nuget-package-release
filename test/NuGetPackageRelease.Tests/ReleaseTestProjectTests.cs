namespace NuGetPackageRelease.Tests;

public sealed class ReleaseTestProjectTests : IDisposable
{
    private readonly TemporaryDirectory source = new();
    private readonly ReleaseTestProject project = ReleaseTestProject.Create();

    public ReleaseTestProjectTests()
    {
        source.Write("nuget.config", "<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        source.Write("Directory.Build.props", $"<Project>\n  <PropertyGroup>\n    <Version>2.0.0</Version>\n    <TargetFramework>{ReleaseFixture.Framework.Value}</TargetFramework>\n    <Authors>Example</Authors>\n    <Description>An example.</Description>\n  </PropertyGroup>\n</Project>\n");
        source.Write("Widget/Example.Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        source.Write("Widget/Widget.cs", "namespace Example;\n\npublic static class Widget\n{\n    public static string Name => \"widget\";\n}\n");
        source.Write("Widget/bin/Stale.dll", "stale");
        source.Write("Widget/obj/project.assets.json", "{}");
        source.Write(".git/SOURCE", "Source.\n");
        source.Write(".gitignore", "bin/\nobj/\n");
        source.Write("CHANGELOG.md", "# Changelog\n\n## 2.0.0 (Next)\n\n- A widget.\n- Your contribution here.\n");
        source.Write("npr.json", "{\n  \"validation\": [],\n  \"pack\": [\"dotnet\", \"pack\", \"Widget\", \"--configuration\", \"Release\"]\n}\n");
        project.Now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public void ReleasesTheCopiedProject()
    {
        project.CopyFiles(source.Path);
        project.Commit();
        var seen = new List<string>();
        var hooks = new LifecycleHooks()
            .Before(ReleaseStep.Prepare, context => seen.Add($"before {context.Step} {context.Version}"))
            .After(ReleaseStep.Next, context => seen.Add($"after {context.Step} {context.NextVersion}"));

        var run = project.Run(hooks, "release");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal(["before Prepare 2.0.0", "after Next 2.0.1"], seen);
        Assert.Equal("2.0.0", run.Result!["version"]!.GetValue<string>());
        Assert.Equal("verified", run.Result["verification"]!.GetValue<string>());
        Assert.Equal(project.Artifacts, run.Result["artifact-directory"]!.GetValue<string>());
        Assert.Contains(("example.widget", "2.0.0"), project.Feed.Packages.Keys);
        Assert.Equal(["api-key"], project.Feed.ApiKeys);
        Assert.Equal(["Example.Widget.2.0.0.nupkg"], project.GitHub.Releases["v2.0.0"].Assets.Keys);
        Assert.Contains("## 2.0.0 (2026/12/07)", project.RemoteFile("v2.0.0", "CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("## 2.0.1 (Next)", project.RemoteFile("master", "CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("## 2.0.1 (Next)", project.Read("CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Equal("github-actions[bot]", project.Git("log", "-1", "--format=%an", "origin/master").Trim());
        Assert.Empty(project.Services.TokenRequests);
    }

    [Fact]
    public void ReleasesWithGitHubReleaseNotes()
    {
        source.Write("npr.json", "{\n  \"validation\": [],\n  \"changelog-format\": \"github-release-notes\",\n  \"pack\": [\"dotnet\", \"pack\", \"Widget\", \"--configuration\", \"Release\"]\n}\n");
        project.CopyFiles(source.Path);
        project.Commit();
        project.GitHub.PullRequestNotes = "## What's Changed\n* A widget by @example in https://github.com/example/widget/pull/7\n";

        Assert.True(project.Run("prepare").ExitCode == 0);
        var run = project.Run("release");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("v2.0.0", Assert.Single(project.GitHub.GeneratedNotesRequests)["tag_name"]!.GetValue<string>());
        Assert.Equal("## What's Changed\n* A widget by @example in https://github.com/example/widget/pull/7\n\n\n**Full Changelog**: https://github.com/example/widget/commits/v2.0.0", project.GitHub.Releases["v2.0.0"].Body);
        Assert.Contains("## 2.0.0 (Next)", project.RemoteFile("master", "CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void CopiesSelectedFilesWithoutBuildOutput()
    {
        project.CopyFiles(source.Path, "Widget", "npr.json", "Widget/Widget.cs");

        Assert.Equal(["Widget/Example.Widget.csproj", "Widget/Widget.cs", "npr.json"], Files(project.Path));
        project.CopyFiles(source.Path);
        Assert.DoesNotContain("Widget/bin/Stale.dll", Files(project.Path));
        Assert.False(File.Exists(Path.Combine(project.Path, ".git", "SOURCE")));
    }

    [Theory]
    [InlineData("missing.md", "missing.md does not exist in")]
    [InlineData("../outside.md", "../outside.md must be a relative path inside")]
    public void RefusesFilesOutsideTheSource(string path, string message)
    {
        var error = Assert.Throws<ArgumentException>(() => project.CopyFiles(source.Path, path));

        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesPathsOutsideTheCheckout()
    {
        Assert.Throws<ArgumentException>(() => project.Write(Path.Combine("..", "outside.md"), "Outside.\n"));
        Assert.Throws<ArgumentException>(() => project.Write(Path.GetFullPath(source.Path), "Outside.\n"));
        Assert.Throws<ArgumentException>(() => project.Read(string.Empty));
        Assert.Throws<ArgumentException>(() => project.CopyFiles(string.Empty));
        Assert.Throws<ArgumentNullException>(() => project.CopyFiles(source.Path, null!));
        Assert.Throws<ArgumentNullException>(() => project.Run((LifecycleHooks)null!, "release"));
        Assert.Throws<ArgumentNullException>(() => project.Run(new LifecycleHooks(), (string[])null!));
    }

    [Fact]
    public void UsesTheGivenBranchAndArtifactDirectory()
    {
        using var other = ReleaseTestProject.Create("main");
        other.Write("README.md", "# Widget\n");
        other.Commit("Add a readme.");
        var artifacts = Path.Combine(other.Directory, "mine");

        var run = other.Run("verify", "--release-version", "1.0.0", "--artifact-directory", artifacts);

        Assert.Equal("main", other.Branch);
        Assert.Equal("# Widget\n", other.RemoteFile("main", "README.md"));
        Assert.Throws<ReleaseException>(() => other.RemoteFile("main", "MISSING.md"));
        Assert.Equal(1, run.ExitCode);
        Assert.Null(run.Result);
        Assert.Equal("origin has no tag v1.0.0.\n", run.Error);
    }

    [Fact]
    public void PassesHelpThrough()
    {
        var run = project.Run("--help");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal($"{NprCli.Usage}\n", run.Output);
        Assert.Equal($"{NprCli.Version}\n", project.Run("--version").Output);
        Assert.Throws<ArgumentException>(() => ReleaseTestProject.Create(string.Empty));
    }

    [Fact]
    public void NeverRunsGh()
    {
        project.CopyFiles(source.Path);
        project.Commit();
        project.Environment.Remove("GITHUB_TOKEN");

        var run = project.Run("release");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("GitHub authentication needs GH_TOKEN, GITHUB_TOKEN, or gh auth login.", run.Error, StringComparison.Ordinal);
        Assert.Empty(project.Feed.Requests);
    }

    [Fact]
    public void RefusesOtherHosts()
    {
        using var http = new HttpClient(project.Services);

        var error = Assert.Throws<InvalidOperationException>(() => http.Send(new HttpRequestMessage(HttpMethod.Get, "https://api.nuget.org/v3/index.json"), TestContext.Current.CancellationToken));

        Assert.Equal("The simulated services do not answer https://api.nuget.org.", error.Message);
    }

    [Fact]
    public void AnswersOnlyItsRepository()
    {
        using var gitHub = new SimulatedReleaseHost("example/other");
        using var http = new HttpClient(gitHub);

        using var response = http.Send(new HttpRequestMessage(HttpMethod.Get, new Uri(SimulatedReleaseHost.Api, "repos/example/widget/releases/tags/v1.0.0")), TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(["GET /repos/example/widget/releases/tags/v1.0.0"], gitHub.Requests);
        Assert.Equal("example/other", gitHub.Client(http).Repository);
    }

    public void Dispose()
    {
        project.Dispose();
        source.Dispose();
    }

    private static List<string> Files(string root) =>
        [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(file => !file.StartsWith(".git/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
}
