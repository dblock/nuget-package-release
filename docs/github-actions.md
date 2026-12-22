# GitHub Actions

The reusable `release.yml` workflow releases a repository from a workflow that you start by hand. The [README](../README.md#usage) has a complete calling workflow and the one-time setup.

The workflow releases the branch it was started on. That is the default branch, unless the `branches` setting lists [maintenance branches](configuration.md#maintenance-branches). When a `workflow_run` event starts a [channel prerelease](configuration.md#prerelease-channels), it checks out the commit of the run that triggered it. Each channel queues in its own concurrency group, apart from releases.

## Inputs

Call the workflow at a release tag, and pass the same tag as `tool-ref`.

| Input | Default | Description |
| --- | --- | --- |
| `tool-ref` | required | The nuget-package-release tag, the same as the tag of the workflow. |
| `version` | the version file | An explicit version to release, which may be a [prerelease](configuration.md#prereleases), or a [channel](configuration.md#prerelease-channels) such as `next`. |
| `config` | `npr.json` | The path of the settings file, relative to the repository root. |
| `dotnet-version` | `11.0.x` | The .NET SDK versions to set up. |
| `nuget-user` | none | The nuget.org account of the trusted publishing policy. |
| `dry-run` | `false` | Check what a release needs and build its packages, instead of releasing. See [Dry Run](#dry-run). |
| `runs-on` | `ubuntu-latest` | The runner label of the release job. See [Run on a Pinned Runner or Container](#run-on-a-pinned-runner-or-container). |
| `container` | none | A container image to run the release job in. |
| `system-setup-command` | none | A command as JSON argv that runs first in the job, before any checkout. |
| `git-user-name` | `github-actions[bot]` | The author name of release and version commits and tags, instead of [`git-user-name`](configuration.md#settings) of `npr.json`. |
| `git-user-email` | the email of the bot | The author email of release and version commits and tags, instead of `git-user-email` of `npr.json`. |
| `attestations` | none | Attestations to create for every published file, such as `build-provenance`. See [Attest Build Provenance](#attest-build-provenance). |

The optional `NUGET_API_KEY` secret publishes with an API key instead of trusted publishing.

The action passes its `github-token` input, which defaults to the workflow's token, to npr in every configuration, also when it only prepares a release. Preparation uses it for [GitHub Release Notes](configuration.md#github-release-notes), and needs no other permission than the `contents: write` that the GitHub Release already needs.

## Permissions

The reusable workflow declares no permissions, so its job runs with the permissions of the calling workflow. Declare these in the caller, as the [README](../README.md#usage) does, and add `attestations: write` when you set `attestations`.

| Permission | Purpose |
| --- | --- |
| `actions: read` | Download the [release artifact](#release-artifact) again before publishing, and the artifacts of other jobs with [`download`](configuration.md#download-files-built-elsewhere). |
| `contents: write` | Push the release commit, the tag, and the next version, and create the GitHub Release. |
| `packages: write` | Push [container images](#publish-container-images) to `ghcr.io`. Only with `containers`. |
| `id-token: write` | Request the OpenID Connect token for nuget.org trusted publishing. |

Version 0.1.0 of the workflow requests `contents: write` and `id-token: write` itself. Later versions request nothing, so a caller that relied on the default token permissions must now declare all three. A release without `actions: read` fails when it downloads its release artifact, before it publishes.

## Publish Container Images

To publish [container images](configuration.md#container-images) to `ghcr.io`, the job that calls `release.yml` also needs `packages: write`, next to the [permissions](#permissions) that every release needs.

The workflow and the action already pass the workflow's token to npr. After the first push, link the package to the repository in the package's settings on GitHub, and set its visibility.

A registry with `"auth": "variables"` needs the [action](#action) in your own job, because `release.yml` cannot receive environment variables from its caller. Set them in the job's `env`, not in one step, because the preflight and the preparation read the registry too:

```yaml
name: Release
on: workflow_dispatch
jobs:
  release:
    runs-on: ubuntu-latest
    environment: release
    permissions:
      actions: read
      contents: write
      id-token: write
      packages: write
    env:
      ACR_USERNAME: ${{ secrets.ACR_USERNAME }}
      ACR_TOKEN: ${{ secrets.ACR_TOKEN }}
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 0
      - uses: dblock/nuget-package-release@v0.3.0
        with:
          nuget-user: octocat
```

## Run on a Pinned Runner or Container

By default the release job runs on `ubuntu-latest`. To release on the same environment as your CI, pin the runner label with `runs-on`, and run the job in a container image with `container`. Pin the image by digest. An empty `container` runs the job on the runner itself.

A minimal image may lack what the release needs. Checkout needs Git 2.18 or later, setting up .NET needs Bash and `curl`, and the action needs Bash and `jq`. Install them with `system-setup-command`, JSON argv that runs first in the job, as the container's user, before any checkout. It can't run a file from your repository, which isn't checked out yet. It gets no action inputs, such as the repository token, and no `ACTIONS_*` runner credentials for the cache, artifacts, or OIDC. Shell syntax needs an explicit shell. With `dotnet-version` set to an empty string, the job uses the SDK of the image instead of setting up .NET. For example, in the .NET SDK image:

```yaml
name: Publish

on:
  workflow_dispatch:

permissions:
  actions: read
  contents: write
  id-token: write

jobs:
  release:
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.1.0
    with:
      tool-ref: v0.1.0
      nuget-user: example
      dotnet-version: ''
      runs-on: ubuntu-24.04
      container: mcr.microsoft.com/dotnet/sdk:10.0@sha256:0000000000000000000000000000000000000000000000000000000000000000
      system-setup-command: '["sh", "-c", "apt-get update && apt-get install --yes jq"]'
```

Use a release of the workflow that has these inputs, and replace the digest with that of the image you tested. The image must use glibc, because GitHub runs JavaScript actions, such as checkout and the artifact upload, with its own Node.js inside the container. When an image defines no `PATH`, the job keeps the search path the container starts with. Steps run as the image's user, usually root, and so do validation and packing.

## Dry Run

Set `dry-run: true` to try a release without releasing. The job runs [`npr preflight`](command-line.md), which checks the trusted publishing policy, push access, and the rulesets that a release would meet, and then `npr prepare`. It runs your validation and hooks, runs no `success-command` or `failure-command`, builds the packages and release assets, and keeps them as the release artifact. The release commit and tag stay in the checkout of the job. Nothing is pushed or published, and nothing is attested. The job uses the same `release` environment and permissions as a release, and the environment's protection rules still apply, so its required reviewers approve a dry run too. To dispatch dry runs, add a boolean input:

```yaml
name: Publish

on:
  workflow_dispatch:
    inputs:
      dry-run:
        description: Check what a release needs without releasing
        type: boolean
        default: false

permissions:
  actions: read
  contents: write
  id-token: write

jobs:
  release:
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.1.0
    with:
      tool-ref: v0.1.0
      nuget-user: example
      dry-run: ${{ inputs.dry-run }}
```

Then run `gh workflow run publish.yml -f dry-run=true`. A dry run builds packages from version 0.3.0 of the workflow. In 0.2.0, it only runs the preflight. The outputs have the version and the tag, and `verification` is empty. The action takes `command: dry-run` for the same in your own job, or `command: preflight` to only check, without building.

## Outputs

| Output | Description |
| --- | --- |
| `version` | The released version. |
| `tag` | The release tag. |
| `verification` | `verified`, `not-visible`, or `pending` when the release did not publish, and empty for a dry run. |
| `result` | The JSON result of npr. |

## Release Artifact

The packages, the [release assets](configuration.md#release-assets) with their inventory, a Git bundle, and the `release.json` manifest of each run are kept as the `npr-release-<run>-<attempt>` workflow artifact, to recover a failed release. A failed run can be started again. It reuses packages that nuget.org already has, and does not publish twice.

A release runs in [two phases](command-line.md) around the upload. The action first runs `npr release --phase prepare`, which validates, packs, checks, builds the release assets, and creates the release commit and tag locally, without publishing. The upload step then keeps the files. Finally `npr release --phase publish --artifact-id ID` downloads the uploaded artifact again through the GitHub REST API, and checks that it belongs to this run and attempt, matches the size and digest that GitHub lists, and holds exactly the prepared files with the same bytes. Only then does it publish those files, without packing again. An artifact that is missing, expired, or different publishes nothing. When the upload fails, the publish step still runs, fails without publishing, and runs the [failure callbacks](configuration.md#callbacks). The artifact may be at most 1 GiB, with the packages, the release assets, and the Git bundle together.

The `version`, `tag`, `verification`, and `result` outputs of a release come from the publish phase, so they stay empty when a release fails.

## Attest Build Provenance

The reusable workflow and the composite [action](#action) accept `attestations`, a list of attestation kinds separated by spaces or commas, empty by default. The only kind is `build-provenance`. Set `attestations: build-provenance` to create a GitHub [build provenance attestation](https://docs.github.com/en/actions/security-for-github-actions/using-artifact-attestations/using-artifact-attestations-to-establish-provenance-for-builds) for every file the release publishes: each `.nupkg` and `.snupkg`, and the [release assets](configuration.md#release-assets) with their inventory. The pinned `actions/attest` step runs after the prepare phase and the upload of the release artifact, and before the step that verifies the artifact and publishes. When the attestation fails, npr fails the publish phase without publishing anything, and runs the [failure callbacks](configuration.md#callbacks).

The calling workflow, or the job that runs the action, needs two permissions besides the ones of a release:

| Permission | Purpose |
| --- | --- |
| `attestations: write` | Store the attestation in the repository. |
| `id-token: write` | Sign the attestation with the job's OpenID Connect identity. Trusted publishing already needs it. |

Attestations are available for public repositories, and for private ones on GitHub Enterprise Cloud. The publish phase records the attestation ID, its URL, and the name and SHA-256 of each attested file under `attestations` in its [JSON result](command-line.md#result). To check the attestations later, add `--attestations build-provenance` to [`npr verify`](command-line.md).

## Release Files Built by Other Jobs

A release can include files that only another runner builds, such as native libraries for Windows and macOS. Build each in a job that the release job `needs`, upload it with `actions/upload-artifact`, and list the artifacts in [`download`](configuration.md#download-files-built-elsewhere). Downloading artifacts needs the `actions: read` permission, which the reusable workflow requests:

```yaml
name: Publish

on:
  workflow_dispatch:

permissions:
  actions: read
  contents: write
  id-token: write

jobs:
  native:
    name: Build Native Library
    runs-on: ${{ matrix.entry.os }}
    permissions:
      contents: read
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
    needs: native
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.1.0
    with:
      tool-ref: v0.1.0
      nuget-user: example
```

Use a release of the workflow that has `download`. With this `npr.json`, the release job downloads both artifacts into `artifacts/native/`. Each artifact holds a `<rid>` directory, as `build-native.sh` writes it, and the project packs the files as the [configuration](configuration.md#download-files-built-elsewhere) shows:

```json
{ "download": [{ "artifact": "native-*", "into": "artifacts/native" }] }
```

- Give the files of different artifacts different paths, since two files at the same path fail the release.
- A release fails when two artifacts of the run share a name, so upload with `overwrite: true`. Re-running all jobs then replaces each artifact instead of adding another, and re-running only the failed release job downloads the earlier jobs' artifacts again.
- Artifacts do not keep executable permissions, so set them again in `assets-command` when an asset needs them.
- The earlier jobs build the dispatched commit, before the release commit of npr, so their files must not depend on what npr changes, such as the version or the changelog. npr keeps and checks downloaded assets like any other, but cannot prove which source an earlier job built them from.

## Action

To run the steps inside your own job instead, use the `dblock/nuget-package-release@v0.1.0` action with the same inputs, after checking out the repository with `fetch-depth: 0`. Give the job `actions: read`, `contents: write`, and `id-token: write`, since a release downloads its release artifact again before it publishes. The action also takes [`attestations`](#attest-build-provenance), which needs `attestations: write`.
