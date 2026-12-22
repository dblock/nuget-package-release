<img src="assets/logo.svg" alt="A purple package with a blue arrow rising above it" width="107">

# NuGet Package Release

[![NuGet](https://img.shields.io/nuget/v/nuget-package-release.svg)](https://www.nuget.org/packages/nuget-package-release) [![Test](https://github.com/dblock/nuget-package-release/actions/workflows/test.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/test.yml) [![Lint](https://github.com/dblock/nuget-package-release/actions/workflows/lint.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/lint.yml) [![Package](https://github.com/dblock/nuget-package-release/actions/workflows/package.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/package.yml) [![Coverage Status](https://coveralls.io/repos/github/dblock/nuget-package-release/badge.svg?branch=master)](https://coveralls.io/github/dblock/nuget-package-release?branch=master)

**Release your NuGet packages from GitHub Actions without maintaining custom release scripts or storing a nuget.org API key.**

Implements [Releases as Code](https://code.dblock.org/2026/11/12/releases-as-code.html) for .NET. You start a GitHub Actions workflow by hand, and it:

- runs your tests,
- packs your packages once and publishes those exact files to nuget.org,
- updates the changelog, or uses the release notes that GitHub generates from merged pull requests (optional),
- creates a Git tag and a GitHub Release,
- bumps the version for the next development iteration.

The release is a tested .NET program, not shell steps in YAML. You can customize it with C# hooks that run before or after any step, and test the whole release locally against simulated nuget.org and GitHub. Trusted publishing means you don't store a nuget.org API key. A failed release can be run again, and it picks up where it stopped without publishing twice.

See also [npm-package-release](https://github.com/dblock/npm-package-release), [ruby-gem-release](https://github.com/dblock/ruby-gem-release), [rust-crate-release](https://github.com/dblock/rust-crate-release), [swift-package-release](https://github.com/dblock/swift-package-release), and the [shared conventions and feature map](https://github.com/dblock/releases-as-code).

## Installation

To run `npr` on your machine, install it as a local .NET tool. It needs the .NET 10 SDK or newer, and `git`.

```sh
dotnet new tool-manifest
dotnet tool install nuget-package-release
```

## Usage

### 1. Configure Your Package

A release needs two files. The first is a `Directory.Build.props` next to your solution, with the version to release.

```xml
<Project>
  <PropertyGroup>
    <Version>0.1.0</Version>
  </PropertyGroup>
</Project>
```

### 2. Add the Release Workflow

The second is a `.github/workflows/publish.yml` workflow that you start by hand. Replace `example` with your nuget.org username.

```yaml
name: Publish

on:
  workflow_dispatch:
    inputs:
      version:
        description: Optional explicit release version, which may be a prerelease such as 1.2.0-rc.1
        required: false
        default: ''

permissions:
  actions: read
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

### 3. Enable Trusted Publishing

1. Commit both files and push them to the default branch.
2. On GitHub, open **Settings**, then **Environments**, and click **New environment**. Name it `release`. Under **Deployment branches and tags**, choose **Selected branches and tags** and add the default branch.
3. If a ruleset or a branch protection rule requires pull requests on the default branch, remove that rule. The workflow pushes the release commit, the tag, and the next version to the default branch.
4. On nuget.org, click your username, choose **Trusted Publishing**, and add a policy. Choose yourself as the package owner and GitHub Actions as the provider, and enter the owner and the name of your GitHub repository, `release.yml` as the workflow file, and `release` as the environment. Select **Push** with **Push new packages and package versions**, and list the IDs of your packages under **Glob Patterns and Packages**, one per line. The policy names `release.yml`, not `publish.yml`, because nuget.org matches the reusable workflow that does the publishing.

### 4. Make a Release

On GitHub, open **Actions**, choose **Publish**, and click **Run workflow** on the default branch.

The run tests and packs your projects, publishes version `0.1.0` of every package to nuget.org, creates the `v0.1.0` tag and a GitHub Release, and commits `0.1.1` to `Directory.Build.props`. nuget.org validates new packages before it serves them, which can take several minutes, and the run reports a release that is not served yet as unverified, not as failed. For the next release, run the workflow again.

If nuget.org rejects the packages, see [Limitations](docs/limitations.md). A failed run can be started again.

## Extending the Workflow

Write [hooks](docs/hooks.md) in C# to run your own code before or after a release step, starting from the [examples](docs/examples.md). [Test a whole release](docs/testing.md) before running it for real.

## Documentation

- [GitHub Actions](docs/github-actions.md): the workflow inputs and outputs, the release artifact, and the action.
- [Command Line](docs/command-line.md): the `npr prepare`, `npr release`, and `npr verify` commands.
- [Configuration](docs/configuration.md): the version file, the changelog, [container images](docs/configuration.md#container-images), and every `npr.json` setting.
- [Hooks](docs/hooks.md): C# code that runs before or after a release step.
- [Updating Markdown Sections](docs/markdown.md): replace one section of a Markdown file in a hook.
- [Examples](docs/examples.md): hooks that update version pins, audit packages, and notify, with tests.
- [Testing a Release](docs/testing.md): a whole release in a test, without a real service.
- [Limitations](docs/limitations.md): what npr does not do.

## Contributing

See [Contributing](CONTRIBUTING.md), [Design](DESIGN.md), [Releasing](RELEASING.md), [Security](SECURITY.md), [Agent Instructions](AGENTS.md), and the [Changelog](CHANGELOG.md).

## License

Distributed under the [MIT License](LICENSE).
