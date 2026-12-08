# Releasing

Nothing here authorizes publishing. Setting up releases, dispatching the workflow, publishing, and tags each need explicit authorization from the maintainer.

npr releases itself with the manually dispatched [Publish](.github/workflows/publish.yml) workflow. It calls the repository's own reusable `release.yml` with `tool-ref` set to the dispatched commit, so a release builds npr from the commit it releases. One release publishes `nuget-package-release`, `NuGetPackageRelease`, and `NuGetPackageRelease.Testing` at one version.

## Version

The version lives in `Directory.Build.props`. The `## <version> (Next)` heading in the changelog carries the same version. The workflow releases that version, or the version given when dispatching it, and then advances both to the next patch version.

## Setup

These steps are done once, with authorization.

1. Create a `release` environment limited to `master`, without required reviewers.
2. Remove the `pull_request` rule from the `master` ruleset, and keep the rules against force pushes and deletion with no bypass actors. The workflow pushes the release commit, the tag, and the next development version to `master` with the workflow token. Without the rule every writer can push to `master` directly, but ordinary development still goes through PRs.
3. On nuget.org, add a trusted publishing policy for the `dblock` account, the `dblock/nuget-package-release` repository, the `publish.yml` workflow file, and the `release` environment. The nuget.org documentation does not say whether a policy matches the calling workflow or the reusable `release.yml`, so if nuget.org rejects the token, change the policy to `release.yml`.
4. A trusted publishing policy covers package IDs that already exist. For the first release, nuget.org may need a `NUGET_API_KEY` environment secret scoped to the three package IDs. Remove the secret after the first release.

## Validation

Before dispatching, run the commands in [Contributing](CONTRIBUTING.md) on `master`, including packing and checking the exact packages with `scripts/check-package.cs`. The workflow runs `dotnet test`, packs once, and installs those exact packages in a temporary consumer before it publishes anything.

## Publication

Dispatch Publish from `master`, optionally with an explicit stable version. The workflow publishes the validated packages, pushes the release commit and the `v<version>` tag, creates the GitHub Release with the changelog notes and packages, and pushes the next development version. Its packages and recovery bundle are kept as the `npr-release-<run>-<attempt>` workflow artifact.

Never overwrite or move an existing tag. nuget.org never overwrites or deletes a version, it can only hide one from search. If a release fails, read its log and rerun it: a rerun reuses published packages with the same contents and reconciles the tag and the GitHub Release.

## Verification

After the release, check that nuget.org serves each package, that the tag and the GitHub Release exist, and that `master` has the next development version.

```sh
dotnet run --project src/NuGetPackageRelease.Tool -- verify --release-version 0.1.0 --artifact-directory PATH
```

`PATH` is the downloaded workflow artifact. nuget.org can take a while to show a new version, so a release that reports `not-visible` is not a failure.
