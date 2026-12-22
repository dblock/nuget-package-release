# Releasing

Nothing here authorizes publishing. Setting up releases, dispatching the workflow, publishing, and tags each need explicit authorization from the maintainer.

npr releases itself with the manually dispatched [Publish](.github/workflows/publish.yml) workflow, which builds npr from the commit it releases. One release publishes `nuget-package-release`, `NuGetPackageRelease`, and `NuGetPackageRelease.Testing` at one version.

## Version

The version lives in `Directory.Build.props`. The `## <version> (Next)` heading in the changelog carries the same version. The workflow releases that version, or the version given when dispatching it, and then advances both to the next patch version.

## Setup

These steps are done once, with authorization.

1. Create a `release` environment limited to `master`, without required reviewers.
2. Remove the `pull_request` rule from the `master` ruleset, and keep the rules against force pushes and deletion with no bypass actors. The workflow pushes the release commit, the tag, and the next development version to `master` with the workflow token. Without the rule every writer can push to `master` directly, but ordinary development still goes through PRs.
3. On nuget.org, add a trusted publishing policy for the `dblock` account, the `dblock/nuget-package-release` repository, the `release.yml` workflow file, which is the reusable workflow that publishes, and the `release` environment. Select the scope to push new packages and package versions, and list the three package IDs as patterns. nuget.org accepts IDs that do not exist yet, so no API key is needed.

## Validation

Before dispatching, run the commands in [Contributing](CONTRIBUTING.md) on `master`, including packing and checking the packages.

## Publication

Dispatch Publish from `master`, optionally with an explicit version. Never overwrite or move an existing tag. nuget.org never overwrites or deletes a version, it can only hide one from search. If a release fails, read its log and rerun it. A workflow rerun also accepts a tag that the failed run already pushed. If other commits reached the branch since, commit the next version by hand. See [Release Artifact](docs/github-actions.md#release-artifact).

## Verification

After the release, check that nuget.org serves each package, that the tag and the GitHub Release exist, and that `master` has the next development version.

```sh
dotnet run --project src/NuGetPackageRelease.Tool -- verify --release-version 0.1.0 --artifact-directory PATH
```

`PATH` is the downloaded workflow artifact. See [Verify](docs/command-line.md#verify). nuget.org can take a while to show a new version, so a release that reports `not-visible` is not a failure.
