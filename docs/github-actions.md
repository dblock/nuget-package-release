# GitHub Actions

The reusable `release.yml` workflow releases a repository from a workflow that you start by hand. The [README](../README.md#usage) has a complete calling workflow and the one-time setup.

The workflow releases the branch it was started on. That is the default branch, unless the `branches` setting lists [maintenance branches](configuration.md#maintenance-branches).

## Inputs

Call the workflow at a release tag, and pass the same tag as `tool-ref`.

| Input | Default | Description |
| --- | --- | --- |
| `tool-ref` | required | The nuget-package-release tag, the same as the tag of the workflow. |
| `version` | the version file | An explicit stable version to release. |
| `config` | `npr.json` | The path of the settings file, relative to the repository root. |
| `dotnet-version` | `11.0.x` | The .NET SDK versions to set up. |
| `nuget-user` | none | The nuget.org account of the trusted publishing policy. |

The optional `NUGET_API_KEY` secret publishes with an API key instead of trusted publishing.

The action passes its `github-token` input, which defaults to the workflow's token, to npr in every configuration, also when it only prepares a release. Preparation uses it for [GitHub Release Notes](configuration.md#github-release-notes), and needs no other permission than the `contents: write` that the GitHub Release already needs.

## Outputs

| Output | Description |
| --- | --- |
| `version` | The released version. |
| `tag` | The release tag. |
| `verification` | `verified`, `not-visible`, or `pending` when the release did not publish. |
| `result` | The JSON result of npr. |

## Release Artifact

The packages, the [release assets](configuration.md#release-assets) with their inventory, and a Git bundle of each run are kept as the `npr-release-<run>-<attempt>` workflow artifact, to recover a failed release. A failed run can be started again. It reuses packages that nuget.org already has, and does not publish twice.

## Action

To run the steps inside your own job instead, use the `dblock/nuget-package-release@v0.1.0` action with the same inputs, after checking out the repository with `fetch-depth: 0`.
