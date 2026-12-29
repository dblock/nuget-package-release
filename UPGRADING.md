# Upgrading

## Upgrading to 0.4.0

`npr verify --attestations build-provenance` also checks the [container images](docs/configuration.md#container-images) of a stable release. It now reads the registry, so set the login variables of a private one. A public image needs no login. The command fails for a release that an older version published with images, because those images have no attestation. Check the files of such a release with [`gh attestation verify`](docs/github-actions.md#attest-build-provenance).

If you use a custom [`runner`](docs/hooks.md), update its `NuGetPackageRelease` package to 0.4.0 too. The images are attested only then. With an older package, the release still succeeds and attests its files, but not its images. Update the action together with the runner, because an older action with a newer runner reports an image as attested without signing it.

`npr verify --attestations` now fails when the artifact directory differs from its `release.json`, or when it cannot read the `npr.json` of the release commit. It used the current `npr.json` before. When neither the release commit nor the checkout has an `npr.json`, it fails only if an older version prepared the release, because `release.json` then does not list the images. Pass `--config` if your configuration has another name. A release from before 0.3.0 whose `npr.json` has old names cannot be read, so check its files with `gh attestation verify`.

For hooks and programs that use the library, `ReleaseOptions.Attestations`, a list of `AttestationKind`, replaces `RequireAttestation`. Use `[AttestationKind.BuildProvenance]` for `true`, and leave it out for `false`.

A stable release, `npr preflight`, `npr prepare`, and a dry run now stop when a login variable of a `containers` entry with `"auth": "variables"` is not set. Before, a registry that lets anyone read a public repository, such as Docker Hub, let them continue without a login. Set the variables, also for a dry run in a fork. A prerelease publishes no image and needs no login.

A release, `npr preflight`, and `npr prepare` now stop when a `version-references` or `release-references` pattern matches in a file in `.github/workflows`. GitHub refuses the push of such a change with the token of a workflow, and the push came after the packages were published. This also applies to a release from your own machine, where the push could work before. A channel does not set `release-references`, so there only `version-references` are checked for this. Remove the reference, and update the version in the workflow with a pull request.

A run started by `workflow_run` can now only release a [prerelease channel](docs/configuration.md#prerelease-channels). Before, one without a version or with a stable version published a stable release from the newest commit of the branch, which CI may not have tested. Start stable releases with `workflow_dispatch`.

A `file` with `*`, `?`, `[`, or `{` that is not the name of an existing file is now a glob. It was an error before.

[GitHub Release Notes](docs/configuration.md#github-release-notes) now leave out pull requests titled `Release X.Y.Z`, and [semantic releases](docs/configuration.md#semantic-releases) leave out commits with the subject `Release X.Y.Z` or `Prepare for X.Y.Z development`. They come from [releases through pull requests](docs/configuration.md#releases-through-pull-requests).

## Upgrading to 0.3.0

0.3.0 renames public names to the ones shared with the [sibling release libraries](https://github.com/dblock/releases-as-code/blob/master/design/names.md). These are breaking changes. The old names are not accepted. A release does the same work as before.

Finish a release that has started before you upgrade. A rerun reads `npr.json` from the release commit, and 0.3.0 refuses a setting that it does not know. `npr verify` of an older release with an old setting in its `npr.json` checks the `destinations` of the current file instead.

### Workflows and `npr.json`

| Old | New |
| --- | --- |
| `NUGET_API_KEY` secret of the reusable workflow | `nuget-api-key` |
| `assets-command` | `package-command` |
| `content-audit-allow` | `generated-files` |

GitHub does not allow a hyphen in the name of a repository secret, so keep your secret and pass it under the new name. `secrets: inherit` no longer passes the key. npr then uses trusted publishing, which fails without `nuget-user` and `id-token: write`.

```yaml
name: Publish
on: workflow_dispatch

permissions:
  actions: read
  contents: write
  id-token: write

jobs:
  release:
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.3.0
    with:
      tool-ref: v0.3.0
    secrets:
      nuget-api-key: ${{ secrets.NUGET_API_KEY }}
```

The `NUGET_API_KEY` environment variable keeps its name.

npr 0.3.0 no longer explains what replaced `github-release`. It reports an unknown setting. Use `"destinations": ["nuget"]` for `"github-release": false`, and remove `"github-release": true`.

### Library

| Old | New |
| --- | --- |
| `NprConfig` | `Configuration` |
| `NprConfig.AssetsCommand` | `Configuration.PackageCommand` |
| `NprConfig.ContentAuditAllow` | `Configuration.GeneratedFiles` |
| `ReleaseHooks` | `LifecycleHooks` |
| `ReleaseStepContext` | `ReleaseHookContext` |
| `ReleaseStep.Guard` | `ReleaseStep.Capture` |
| `ReleaseStep.Pack` | `ReleaseStep.Build` |
| `DownloadEntry` | `Download` |
| `VersionReference` | `Reference` |
| `ChannelSettings` | `Channel` |
| `ContainerSettings` | `ContainerTarget` |
| `ReleaseOptions.NuGet` | `ReleaseOptions.Publisher` |
| `ReleaseOptions.GitHub` | `ReleaseOptions.Host` |

`ContainerSettings` was never released.

### Behavior

- Releases of a repository queue across branches, not one queue per branch.
- The reusable workflow runs a preflight before a release. It checks the committed changelog, so a project whose hook writes the release notes must commit them first. A problem that it finds runs the failure callbacks, once.
- Validation, `pack`, and `package-command` get `SOURCE_DATE_EPOCH` of the commit that the release started from. `package-command` got the time of the release commit before.
- A channel build of a detached commit on a listed maintenance branch is accepted. It builds the branch that started the run, such as the branch that CI tested, and the default branch otherwise. Outside GitHub Actions, check out a maintenance branch by name.
- A new version must be higher than every release tagged in the history of the branch, and needs the full history. Release an older line from its maintenance branch.
- A channel prerelease must be higher than every stable release tagged in the history of the branch, also one of a later commit than the build, and needs the full history. Before, only the tag of its own stable version stopped it. A stable tag of another branch no longer does.
- The first release of a semantic workflow is `1.0.0`, not the version in the version file. Give a version to release another one. An Intridea `(Next)` heading must not name a higher version than the release.
- Before the first stable tag, a semantic channel builds `1.0.0-next.N`. Earlier builds with a higher version, such as `1.2.3-next.1`, sort above them and count as newer. Tag the last published stable version first.
- In a semantic workflow, `next-version` is `disabled` by default. Set it to `patch` to start the next development version after a release. Without it, add the `## [Unreleased]` or `## X.Y.Z (Next)` section before a release. Numeric workflows are unchanged.
- Validation runs after the version, references, and changelog are set, not before. It can no longer expect the previous version or the `(Next)` heading, and must not change the edited files. A failure before the release commit puts them back. The `Prepare` step runs before `Validate`, and the values of `ReleaseStep.Prepare` and `ReleaseStep.Validate` are swapped, so rebuild a custom runner.

### Testing Package

| Old | New |
| --- | --- |
| `SimulatedNuGetFeed` | `SimulatedRegistry` |
| `SimulatedGitHub` | `SimulatedReleaseHost` |
