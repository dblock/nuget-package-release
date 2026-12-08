<img src="assets/logo.svg" alt="A purple package with a blue arrow rising above it" width="107">

# nuget-package-release

[![Test](https://github.com/dblock/nuget-package-release/actions/workflows/test.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/test.yml) [![Lint](https://github.com/dblock/nuget-package-release/actions/workflows/lint.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/lint.yml) [![Package](https://github.com/dblock/nuget-package-release/actions/workflows/package.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/package.yml) [![Coverage Status](https://coveralls.io/repos/github/dblock/nuget-package-release/badge.svg?branch=master)](https://coveralls.io/github/dblock/nuget-package-release?branch=master)

Release NuGet packages from a manually dispatched GitHub workflow. `npr` validates the packages, publishes the exact validated packages to nuget.org with trusted publishing, tags, creates the GitHub Release, and advances to the next development version. It is the .NET sibling of [npm-package-release](https://github.com/dblock/npm-package-release), [ruby-gem-release](https://github.com/dblock/ruby-gem-release), and [rust-crate-release](https://github.com/dblock/rust-crate-release).

## Installation

The tool is not published yet. It will install as a local .NET tool.

```sh
dotnet new tool-manifest
dotnet tool install nuget-package-release
```

## Usage

`npr prepare` validates, packs, and creates the release commit and tag locally. `npr release` also publishes the packages to nuget.org, pushes the commit and tag, creates the GitHub Release, and advances to the next development version.

```sh
dotnet npr prepare
dotnet npr release --release-version 1.2.0
```

`npr verify --release-version 1.2.0 --artifact-directory PATH` checks later that nuget.org serves the packages the release kept in its artifact directory.

Each command writes one JSON object with the result to standard output, and progress to standard error.

```json
{"operation":"release","version":"1.2.0","tag":"v1.2.0","packages":[{"id":"Example.Widget","file-name":"Example.Widget.1.2.0.nupkg","outcome":"published"}],"next-version":"1.2.1","verification":"verified"}
```

The JSON above leaves out some fields. Run `dotnet npr --help` for every option.

### GitHub Actions

Add a manually dispatched workflow that calls the reusable release workflow at a release tag, and pass the same tag as `tool-ref`. Create a `release` environment limited to the default branch, and a nuget.org trusted publishing policy for this repository and the `release` environment. The nuget.org documentation does not say which workflow file a reusable workflow matches. If the policy rejects the token, use the action in your own job instead.

```yaml
name: Publish

on:
  workflow_dispatch:
    inputs:
      version:
        description: Optional explicit stable release version
        required: false
        default: ''

permissions:
  contents: write
  id-token: write

jobs:
  release:
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.1.0
    with:
      tool-ref: v0.1.0
      version: ${{ inputs.version }}
      nuget-user: example
```

The workflow pushes the release commit, the tag, and the next development version to the default branch with the workflow token, so the branch rules must let the workflow push. To run the steps inside your own job instead, use the `dblock/nuget-package-release@v0.1.0` action with the same inputs, after checking out the repository with `fetch-depth: 0`.

## Configuration

An optional `npr.json` in the repository root changes the defaults. To run custom code around the release steps, point `runner` at a console project that references the `NuGetPackageRelease` package at the same version as the tool, and calls `NprCli.Run` with its own hooks.

```json
{ "runner": ["dotnet", "run", "--project", "build/Release", "--"] }
```

```csharp
using NuGetPackageRelease;

return NprCli.Run(args, Console.Out, Console.Error, new NprHost
{
    Hooks = new ReleaseHooks().Before(ReleaseStep.Prepare, context => Console.Error.WriteLine($"Preparing {context.Version}.")),
});
```

### Testing a Release Setup

The `NuGetPackageRelease.Testing` package runs a whole release in a test, with a local Git remote and simulated nuget.org and GitHub. It never contacts a real service. Reference it from a test project and copy the files the release needs into a `ReleaseTestProject`.

```csharp
using NuGetPackageRelease;
using NuGetPackageRelease.Testing;

using var project = ReleaseTestProject.Create();
project.CopyFiles("../..", "Directory.Build.props", "CHANGELOG.md", "npr.json", "src");
project.Commit();

var run = project.Run(new ReleaseHooks().After(ReleaseStep.Next, context => Console.WriteLine(context.NextVersion)), "release");

Console.WriteLine(run.Result?["version"]);
Console.WriteLine(project.GitHub.Releases.Keys.Single());
Console.WriteLine(project.RemoteFile("master", "CHANGELOG.md"));
```

`project.Feed` and `project.GitHub` hold what the release published, and can delay or fail requests to test reruns.

## Contributing

See [Contributing](CONTRIBUTING.md), [Design](DESIGN.md), [Releasing](RELEASING.md), [Security](SECURITY.md), and the [Changelog](CHANGELOG.md).

## License

[MIT](LICENSE)
