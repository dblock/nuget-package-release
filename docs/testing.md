# Testing a Release

The `NuGetPackageRelease.Testing` package runs a whole release in a test, with a local Git remote and simulated nuget.org and GitHub. It never contacts a real service, except that a [generated SBOM](configuration.md#sbom) installs CycloneDX from your NuGet sources. Reference it from a test project and copy the files the release needs into a `ReleaseTestProject`. These names need 0.3.0; see [Upgrading](../UPGRADING.md).

```csharp
using NuGetPackageRelease;
using NuGetPackageRelease.Testing;

using var project = ReleaseTestProject.Create();
project.CopyFiles("../..", "Directory.Build.props", "CHANGELOG.md", "npr.json", "src");
project.Commit();

var run = project.Run(new LifecycleHooks().After(ReleaseStep.Next, context => Console.WriteLine(context.NextVersion)), "release");

Console.WriteLine(run.Result?["version"]);
Console.WriteLine(project.GitHub.Releases.Keys.Single());
Console.WriteLine(project.RemoteFile("master", "CHANGELOG.md"));
```

`project.Feed` and `project.GitHub` hold what the release published, and can delay or fail requests to test reruns. With [GitHub Release Notes](configuration.md#github-release-notes), set `project.GitHub.PullRequestNotes` to the notes that the simulated GitHub generates, and read its requests from `project.GitHub.GeneratedNotesRequests`. With [releases through pull requests](configuration.md#releases-through-pull-requests), `project.GitHub.PullRequests` holds the pull requests, and a test merges one by setting its `State`. To test [downloads](configuration.md#download-files-built-elsewhere), add artifacts with `project.GitHub.AddArtifact`, releases with `project.GitHub.AddRelease` and `AddAsset`, and files at `https://files.example.com/` to `project.Services.WebFiles`. The environment sets `GITHUB_RUN_ID` to the run of `AddArtifact`.
