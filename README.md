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

The release is a tested .NET program, not shell steps in YAML. A failed release can be run again, and it picks up where it stopped without publishing twice.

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
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.2.0
    with:
      tool-ref: v0.2.0
      version: ${{ inputs.version }}
      nuget-user: example
```

### 3. Enable Trusted Publishing

1. Commit both files and push them to the default branch.
2. On GitHub, open **Settings**, then **Environments**, and click **New environment**. Name it `release`. Under **Deployment branches and tags**, choose **Selected branches and tags** and add the default branch.
3. If a ruleset or a branch protection rule requires pull requests on the default branch, remove that rule. The workflow pushes the release commit, the tag, and the next version to the default branch. Every writer can then push to it directly. From 0.4.0, a release [through a pull request](docs/configuration.md#releases-through-pull-requests) or with [only a tag](docs/configuration.md#tag-only-releases) works without removing the rule.
4. On nuget.org, click your username, choose **Trusted Publishing**, and add a policy. Choose yourself as the package owner and GitHub Actions as the provider, and enter the owner and the name of your GitHub repository, `release.yml` as the workflow file, and `release` as the environment. Select **Push** with **Push new packages and package versions**, and list the IDs of your packages under **Glob Patterns and Packages**, one per line. The policy names `release.yml`, not `publish.yml`, because nuget.org matches the reusable workflow that does the publishing.

### 4. Make a Release

On GitHub, open **Actions**, choose **Publish**, and click **Run workflow** on the default branch.

The run tests and packs your projects, publishes version `0.1.0` of every package to nuget.org, creates the `v0.1.0` tag and a GitHub Release, and commits `0.1.1` to `Directory.Build.props`. nuget.org validates new packages before it serves them, which can take several minutes, and the run reports a release that is not served yet as unverified, not as failed. For the next release, run the workflow again.

If nuget.org rejects the packages, see [Limitations](docs/limitations.md). A failed run can be started again.

## Features

The workflow above uses v0.2.0. Some features [need a later version](docs/github-actions.md).

- [Trusted Publishing](#3-enable-trusted-publishing) publishes to nuget.org without a stored API key. The first release [creates a new package](docs/limitations.md).
- [Changelogs](docs/configuration.md#changelog) in Keep a Changelog or Intridea format become the notes of the release. The [release notes that GitHub generates](docs/configuration.md#github-release-notes) can be used instead.
- [Dry Runs](docs/github-actions.md#dry-run) check a release and build its packages without publishing them. From 0.4.0, a tag-only release or a channel build can [release the commit](docs/github-actions.md#release-an-earlier-commit) that a dry run checked.
- [Release Approval](docs/github-actions.md#require-approval-for-a-release) waits for a reviewer. From 0.4.0, it can hold releases but not dry runs.
- [Preflight](docs/command-line.md#preflight) checks what a release needs, without changing anything.
- [Validation](docs/configuration.md#validation) tests the files of the release before anything is committed or published.
- [Recovery](docs/github-actions.md#release-artifact) continues a failed release without publishing twice.
- [Several Packages per Release](docs/configuration.md) share one version.
- [Version and Release References](docs/configuration.md#version-references) keep the version in other files current, and accept globs from 0.4.0.
- [Markdown Section Editing](docs/markdown.md) replaces one section of a Markdown file in a hook.
- [Next Development Version](docs/configuration.md#settings) can follow each release, as the next patch or a version that you choose.
- [Releases Through Tags and Pull Requests](docs/configuration.md#releases-through-pull-requests) do not push to the release branch. From 0.4.0, a release can open a pull request with its version and changelog, or push [only its tag](docs/configuration.md#tag-only-releases), also on [the source commit](docs/configuration.md#tag-the-source-commit).
- [Git Identity](docs/configuration.md#git-identity) sets who makes the release commits and tags.
- [Floating Tags](docs/configuration.md#floating-tags), such as `v1` and `v1.2`, follow the latest release.
- [Semantic Releases](docs/configuration.md#semantic-releases) choose the version from commit messages.
- [Maintenance Branches](docs/configuration.md#maintenance-branches) release patches of older versions.
- [Prerelease Versions](docs/configuration.md#prereleases), such as `1.2.0-rc.1`, are marked as prereleases on nuget.org and GitHub.
- [Prerelease Channels](docs/configuration.md#prerelease-channels) release a prerelease from each build that passes CI.
- [GitHub-Only Releases](docs/configuration.md#releases-without-nuget) attach the packages to the GitHub Release and do not publish to nuget.org.
- [Release Assets](docs/configuration.md#release-assets) attach executables and other files that your project builds.
- [Files Built Elsewhere](docs/configuration.md#download-files-built-elsewhere), in [other jobs](docs/github-actions.md#release-files-built-by-other-jobs), in earlier releases, or on the web, can go into packages and release assets.
- [Archive Checks](docs/configuration.md#content-audit) check, before publishing, that files in the packages other than build output come from Git or a download.
- [Container Images](docs/configuration.md#container-images) that your build saves as files are [pushed to registries](docs/github-actions.md#publish-container-images).
- [Build Provenance](docs/github-actions.md#attest-build-provenance) can sign the packages and release assets, and from 0.4.0 the container images, to show which workflow run they came from.
- [SBOMs](docs/configuration.md#sbom), from 0.4.0, list what is in a release. npr can generate one, also for [container images](docs/configuration.md#images-in-a-generated-sbom) and with [files of your own](docs/configuration.md#include-your-own-files), or publish one that your project builds. It can also [sign it](docs/github-actions.md#attest-an-sbom) for every published file and image.
- [Verification](docs/command-line.md#verify) checks that nuget.org serves a finished release. It can also check the build provenance of packages and release assets. From 0.4.0, it can check that of container images and of releases made with the reusable workflow, and SBOMs.
- [Hooks and Project Commands](docs/hooks.md) run your code in a release. Hooks are C# code that runs before or after a release step. Commands can replace the default [validation and packing](docs/configuration.md#settings), and [run after a release](docs/configuration.md#callbacks) succeeds or fails. Start from the [examples](docs/examples.md).
- [Testing a Release](docs/testing.md) runs a whole release in a test, with simulated nuget.org and GitHub, before you run it for real.
- [Pinned Runners and Containers](docs/github-actions.md#run-on-a-pinned-runner-or-container) release on the same environment as your CI.
- [Custom Jobs](docs/github-actions.md#action) run the release as an action inside your own job.

## Documentation

- [GitHub Actions](docs/github-actions.md): the workflow inputs and outputs, the release artifact, and the action.
- [Command Line](docs/command-line.md): the `npr prepare`, `npr release`, `npr preflight`, and `npr verify` commands.
- [Configuration](docs/configuration.md): the version file, the changelog, [container images](docs/configuration.md#container-images), and every `npr.json` setting.
- SBOMs, from 0.4.0: [configure or generate one](docs/configuration.md#sbom), [sign it](docs/github-actions.md#attest-an-sbom), and [verify it](docs/command-line.md#verify).
- [Hooks](docs/hooks.md): C# code that runs before or after a release step.
- [Updating Markdown Sections](docs/markdown.md): replace one section of a Markdown file in a hook.
- [Examples](docs/examples.md): hooks that update version pins, audit packages, and notify, with tests.
- [Testing a Release](docs/testing.md): a whole release in a test, with simulated nuget.org and GitHub.
- [Limitations](docs/limitations.md): what npr does not do.

## Contributing

See [Contributing](CONTRIBUTING.md), [Design](DESIGN.md), [Releasing](RELEASING.md), [Security](SECURITY.md), [Upgrading](UPGRADING.md), [Agent Instructions](AGENTS.md), and the [Changelog](CHANGELOG.md).

## License

Distributed under the [MIT License](LICENSE).
