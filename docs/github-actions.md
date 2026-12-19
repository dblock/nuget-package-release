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

## Release Files Built by Other Jobs

A release can include files that only another runner builds, such as native libraries for Windows and macOS. Build each in a job that the release job `needs`, upload it with `actions/upload-artifact`, and list the artifacts in [`download`](configuration.md#download-files-built-elsewhere). Downloading artifacts needs the `actions: read` permission. The reusable `release.yml` does not request it, so existing callers keep working. Use the action in your own job instead:

```yaml
name: Publish

on:
  workflow_dispatch:

permissions:
  contents: read

jobs:
  native:
    name: Build Native Library
    runs-on: ${{ matrix.entry.os }}
    strategy:
      matrix:
        entry:
          - { os: windows-latest, rid: win-x64 }
          - { os: macos-latest, rid: osx-arm64 }
    steps:
      - name: Check Out Repository
        uses: actions/checkout@v7.0.1
        with:
          persist-credentials: false
      - name: Build Native Library
        shell: bash
        env:
          RID: ${{ matrix.entry.rid }}
        run: ./build-native.sh "$RID" "dist/$RID"
      - name: Upload Native Library
        uses: actions/upload-artifact@v7.0.2
        with:
          name: native-${{ matrix.entry.rid }}
          path: dist
          if-no-files-found: error
          overwrite: true
  release:
    name: Release Packages
    needs: native
    runs-on: ubuntu-latest
    environment: release
    permissions:
      actions: read
      contents: write
      id-token: write
    steps:
      - name: Check Out Repository
        uses: actions/checkout@v7.0.1
        with:
          fetch-depth: 0
      - name: Release
        uses: dblock/nuget-package-release@v0.1.0
        with:
          nuget-user: example
```

Use a release of the action that has `download`. With this `npr.json`, the release job downloads both artifacts into `artifacts/native/`. Each artifact holds a `<rid>` directory, as `build-native.sh` writes it, and the project packs the files as the [configuration](configuration.md#download-files-built-elsewhere) shows:

```json
{ "download": [{ "artifact": "native-*", "into": "artifacts/native" }] }
```

- Give the files of different artifacts different paths, since two files at the same path fail the release.
- A release fails when two artifacts of the run share a name, so upload with `overwrite: true`. Re-running all jobs then replaces each artifact instead of adding another, and re-running only the failed release job downloads the earlier jobs' artifacts again.
- Artifacts do not keep executable permissions, so set them again in `assets-command` when an asset needs them.
- The earlier jobs build the dispatched commit, before the release commit of npr, so their files must not depend on what npr changes, such as the version or the changelog. npr keeps and checks downloaded assets like any other, but cannot prove which source an earlier job built them from.

## Action

To run the steps inside your own job instead, use the `dblock/nuget-package-release@v0.1.0` action with the same inputs, after checking out the repository with `fetch-depth: 0`.
