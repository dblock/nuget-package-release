# GitHub Actions

Release with the reusable `release.yml` workflow, from a workflow that you start by hand. The [README](../README.md#usage) has a complete calling workflow and the one-time setup. Call the workflow at a release tag, and pass the same tag as `tool-ref`.

The examples use v0.2.0. These need 0.3.0: [container images](#publish-container-images), [floating tags](configuration.md#floating-tags), the [Git identity](configuration.md#git-identity) inputs and settings, stable [releases without nuget.org](configuration.md#releases-without-nuget), [`MarkdownSection`](markdown.md), dry runs that build packages, the preflight before a release, one queue per repository, 30-day artifacts, and channel builds of maintenance branches after CI. The names in [Upgrading](../UPGRADING.md), such as `package-command` and the `nuget-api-key` secret, also need 0.3.0. With v0.2.0, use the old names. [Attestations of container images](#attest-build-provenance), those of an [SBOM](#attest-an-sbom), [releases through a pull request](#release-through-a-pull-request), [tag-only releases](configuration.md#tag-only-releases), and the [`environment`](#require-approval-for-a-release) and [`commit`](#release-an-earlier-commit) inputs need 0.4.0, which is not released yet.

The workflow releases the branch it was started on: the default branch, or a listed [maintenance branch](configuration.md#maintenance-branches). A [channel](configuration.md#prerelease-channels) started by `workflow_run` builds the commit that the triggering run tested. A `workflow_run` cannot start any other release. A dispatched tag-only release or channel build can also release [an earlier commit](#release-an-earlier-commit) of its branch. Releases of a repository queue, also across branches, and each channel queues apart from releases. GitHub keeps only one pending run of a queue, so a third dispatch cancels the one that waits.

## Inputs

| Input | Default | Description |
| --- | --- | --- |
| `tool-ref` | required | The nuget-package-release tag, the same as the tag of the workflow. |
| `version` | the version file | A version to release, which may be a [prerelease](configuration.md#prereleases), a channel such as `next`, or [a build of one](configuration.md#choose-the-version-of-a-build-first) such as `1.2.0-next.4`. A [tag-only release](configuration.md#tag-only-releases) needs a version, unless it is semantic. |
| `commit` | the newest commit | The full SHA of an [earlier commit](#release-an-earlier-commit) of the branch to release. It needs a [tag-only release](configuration.md#tag-only-releases) or a [channel](configuration.md#prerelease-channels). |
| `config` | `npr.json` | The settings file, relative to the repository root. |
| `dotnet-version` | `11.0.x` | The .NET SDK versions to set up, or empty to use the SDK of the runner or image. |
| `nuget-user` | none | The nuget.org account of the trusted publishing policy. |
| `dry-run` | `false` | Check a release and build its packages without releasing. See [Dry Run](#dry-run). |
| `runs-on` | `ubuntu-latest` | The runner label of the release job. |
| `container` | none | A container image for the release job. |
| `system-setup-command` | none | A command that runs first in the job. See [Run on a Pinned Runner or Container](#run-on-a-pinned-runner-or-container). |
| `environment` | `release` | The GitHub environment of the release job. Empty is `release` too. See [Require Approval for a Release](#require-approval-for-a-release). |
| `git-user-name`, `git-user-email` | the GitHub Actions bot | The [Git identity](configuration.md#git-identity) of release commits and tags, instead of the one in `npr.json`. |
| `attestations` | none | `build-provenance`, `sbom`, or both, separated by a space or a comma. Each attests every published file and container image. See [Attest Build Provenance](#attest-build-provenance) and [Attest an SBOM](#attest-an-sbom). |

The optional `nuget-api-key` secret publishes with an API key instead of trusted publishing.

## Permissions

The reusable workflow declares no permissions, so grant them in the calling workflow.

| Permission | When | Purpose |
| --- | --- | --- |
| `actions: read` | always | Download the [release artifact](#release-artifact) before publishing, and [files of other jobs](#release-files-built-by-other-jobs). |
| `contents: write` | always | Push the commits and tags, and create the GitHub Release. |
| `id-token: write` | trusted publishing, attestations | Get the OpenID Connect token. |
| `attestations: write` | `attestations` | Store attestations. |
| `packages: write` | `containers` with `ghcr.io` | Push images. |
| `pull-requests: write` | `branch-updates` set to `pull-request` | Open the [release pull request](#release-through-a-pull-request). A workflow that only builds a channel or does a dry run needs `read`. |

Version 0.1.0 of the workflow requested `contents: write` and `id-token: write` itself. Later versions request nothing, so declare all the permissions. Without `actions: read`, a release fails before it publishes.

## Release Through a Pull Request

With [`"branch-updates": "pull-request"`](configuration.md#releases-through-pull-requests), a release opens a pull request instead of pushing to the branch. This needs 0.4.0, which is not released yet.

1. Grant `pull-requests: write` beside the other permissions of the calling workflow.
2. In **Settings**, **Actions**, **General**, turn on **Allow GitHub Actions to create and approve pull requests**. An organization can forbid it.
3. Run the workflow as usual, then review and merge the pull request `Release 1.2.0`.

The rules of the repository must still allow the tag and `release/` branches. When a rule requires status checks on `release/` branches, turn on **Do not require status checks on creation**.

**GitHub holds the CI of this pull request** until someone approves its workflow runs, because the token of the job opens it.

If your organization does not allow this, use a [tag-only release](configuration.md#tag-only-releases). It needs neither the permission nor the setting.

### Finish a Release Through a Pull Request

When the pull request cannot be opened, the version is already published. Fix the permission or the setting that the error names, then run the workflow again and set `version` to the released version, also if it was empty before. It finds the tag, publishes nothing twice, and opens the missing pull request.

- An existing pull request is left alone, whether it is open, merged, or closed.
- A `release/v1.2.0` branch that has only the release commit and the next version is reused. The run stops for any other branch. Look at it, delete it, and run again.
- Do not merge the pull request into another branch, and do not move the tag.

## Dry Run

A dry run checks a release without pushing, publishing, or attesting. Add an input to your workflow:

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
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.2.0
    with:
      tool-ref: v0.2.0
      nuget-user: example
      dry-run: ${{ inputs.dry-run }}
```

Then run `gh workflow run publish.yml -f dry-run=true`.

A release runs [`npr preflight`](command-line.md#preflight) as its own step first, so it stops before any change when something is missing.

It runs [`npr preflight`](command-line.md#preflight) and then `npr prepare`, so your validation and hooks run, but no `success-command` or `failure-command`. It keeps the packages and release assets as the release artifact. The job uses the `release` environment, so required reviewers approve dry runs too, unless releases [use another environment](#require-approval-for-a-release). The `verification` output is empty. In 0.2.0, a dry run only runs the preflight.

## Release an Earlier Commit

The `commit` input releases an earlier commit of the branch, such as the one that a [dry run](#dry-run) checked, after the branch moved. This needs 0.4.0, which is not released yet. Pass it from your workflow. The example leaves out `permissions`, so keep the ones that your workflow already grants.

```yaml
on:
  workflow_dispatch:
    inputs:
      version:
        description: Version to release
        required: true
        type: string
      commit:
        description: Full SHA of an earlier commit to release, or empty for the newest
        default: ''
        type: string

jobs:
  release:
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.4.0
    with:
      tool-ref: v0.4.0
      nuget-user: example
      version: ${{ inputs.version }}
      commit: ${{ inputs.commit }}
```

- Give the full SHA, 40 lowercase characters, of a commit in the history of the branch that you dispatch. For any other value, the release stops before it runs anything of your project. No `failure-command` runs then either.
- The release must be [tag-only](configuration.md#tag-only-releases) or a [channel](configuration.md#prerelease-channels) build. Any other release starts at the head of its branch, so it refuses the input. A dry run makes the same checks.
- A channel refuses a commit older than the [newest build](configuration.md#how-a-channel-numbers-builds) of its branch.
- To finish a failed release, give the commit that it released. A version that was already released from another commit is refused. If `branch-updates` had another value at that commit, run without `commit`.
- The workflow files come from the head of the branch. `npr.json` and the project come from the commit.
- Only a `workflow_dispatch` run accepts the input. A `workflow_run` already builds the commit that was tested.
- Jobs and steps that you add before the release run before this check. Check out the same commit there, at the root of the checkout, and check that it is in the history of the branch before you run its code. In a subdirectory, the files of the commit could pose as the repository.
- [Attestations](#attest-build-provenance) name the head of the branch, not the released commit. The tag is on the released commit, or on the release commit that npr adds on top of it.

## Require Approval for a Release

Required reviewers on `release` hold every run, including dry runs and [channel builds](configuration.md#prerelease-channels). The `environment` input chooses another environment. This needs 0.4.0, which is not released yet. In this calling workflow, every run waits except a dry run. The example leaves out `permissions`, so keep the ones that your workflow already grants.

```yaml
on:
  workflow_dispatch:
    inputs:
      dry-run:
        description: Check and build the release without publishing it
        type: boolean
        default: false

jobs:
  release:
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.4.0
    with:
      tool-ref: v0.4.0
      nuget-user: example
      dry-run: ${{ inputs.dry-run }}
      environment: ${{ inputs.dry-run && 'release' || 'versioned-release' }}
```

**Create the environment before you name it.** GitHub creates a missing environment without any protection, and npr does not check it, so a release would run without approval. On the Free, Pro and Team plans, GitHub offers required reviewers only for public repositories.

1. In **Settings > Environments**, which needs admin access, create `versioned-release`.
2. Add the required reviewers, and turn on **Prevent self-review**.
3. Turn off **Allow administrators to bypass configured protection rules**.
4. Allow deployments from your release branches only, here and in `release`.
5. Leave `release` without required reviewers.
6. If you use trusted publishing, add a [policy](../README.md#3-enable-trusted-publishing) on nuget.org with the environment `versioned-release`.
7. Decide whether to keep the policy for `release`. While it exists, a run in `release` can publish without approval. Without it, dry runs and nuget.org channel builds in `release` fail, because they check or use it.

Check the settings, and check them again before a release if others can change them:

```sh
gh api repos/acme/widget/environments/versioned-release \
  --jq '{can_admins_bypass, deployment_branch_policy, protection_rules}'
```

`can_admins_bypass` must be `false`, and `protection_rules` must have a `required_reviewers` rule with your reviewers and `prevent_self_review` set to `true`.

A policy that names no environment accepts every environment, so it does not enforce the approval. Neither does the `nuget-api-key` secret.

The job waits before its first step, so nothing is built or checked before the approval. Do a [dry run](#dry-run) first. It does not check the policy for `versioned-release`.

While a release waits:

- Do not merge to its branch. A release that pushes to the branch stops after the approval if the branch has moved, and you must start it again.
- Other releases and dry runs of the repository wait too, but not channel builds that `workflow_run` starts or that you start by channel name.

GitHub compares accounts, not people. The approval also guards only this job. Someone with write access can still push a tag, or run an edited workflow that names another environment. Only nuget.org checks the environment, through its policy.

## Outputs

| Output | Description |
| --- | --- |
| `version` | The released version. |
| `tag` | The release tag. |
| `verification` | `verified`, `not-visible`, or `pending` when the release did not publish, and empty for a dry run. |
| `pull-request` | The URL of the [release pull request](#release-through-a-pull-request), when the release has one. |
| `result` | The [JSON result](command-line.md#output-and-exit-codes) of npr. |

The outputs of a release stay empty when it fails.

## Release Artifact

Each run keeps the packages, the [release assets](configuration.md#release-assets), a Git bundle, and `release.json` as the `npr-release-<run>-<attempt>` artifact, at most 1 GiB, for 30 days, to recover a failed release. The release downloads it again and publishes only the files that match what it prepared. If the upload fails, nothing is published.

If a release fails, read its log and run it again. It reuses packages that nuget.org already has, and does not publish twice.

If the branch moved after a tag-only release failed, set [`commit`](#release-an-earlier-commit) to the commit that the failed run released, and give the same version.

## Attest Build Provenance

Set `attestations: build-provenance` to create a GitHub [build provenance attestation](https://docs.github.com/en/actions/security-for-github-actions/using-artifact-attestations/using-artifact-attestations-to-establish-provenance-for-builds) for each `.nupkg`, `.snupkg`, release asset, the asset inventory, and [container image](configuration.md#container-images), before publishing. If attesting fails, nothing is published. Grant `attestations: write` and `id-token: write`.

Provenance says which workflow run signed a file. It does not say how another job built a file that the release only downloaded. It names the head of the dispatched branch as the source, also when the release is of an [earlier commit](#release-an-earlier-commit).

An image is attested by the digest that its tag has in the registry. Prereleases and channels publish no image, so they attest none. Attestations are stored on GitHub, not in the registry. Images need 0.4.0, which is not released yet. With a custom [`runner`](hooks.md), the runner needs 0.4.0 too, or its images are not attested.

Attestations work for public repositories, and for private ones on GitHub Enterprise Cloud. Check them later with [`npr verify --attestations build-provenance`](command-line.md#verify).

Anyone can also check a file downloaded from the GitHub Release. The reusable workflow signs as itself, so name it:

```sh
gh attestation verify Example.Widget.1.0.0.nupkg --repo OWNER/REPO --signer-workflow dblock/nuget-package-release/.github/workflows/release.yml
```

For a container image, use `oci://REGISTRY/REPOSITORY:TAG` in place of the file. For a private image, `gh` needs a registry login, such as `docker login`.

This does not work for a `.nupkg` downloaded from nuget.org, because nuget.org adds a signature to every package, which changes its SHA-256.

Leave out `--signer-workflow` if your own workflow runs the composite action, because then that workflow signs. If a shared workflow in another repository runs the action, that one signs. Name it with `--signer-workflow` instead, because `npr verify` does not accept it.

## Attest an SBOM

Set `attestations: sbom` to sign the [SBOM](configuration.md#sbom) of the release for the same files and images, so that anyone can check which SBOM belongs to a file. This needs 0.4.0, which is not released yet. Set `sbom` in `npr.json` first, for example to `{ "generate": "cyclonedx" }`. Without it, the release stops before it changes anything. The permissions are the same as for build provenance. `sbom` alone signs no provenance, so name both to get both, as in `attestations: build-provenance sbom`.

If either attestation fails, nothing is published. The action signs the copy of the SBOM that the release attaches, not a later build. GitHub accepts at most 1024 files and images in an attestation.

Check the attestations later with [`npr verify --attestations build-provenance,sbom`](command-line.md#verify), which also checks that the signed SBOM is that of the release. Or check one file with `gh`, which does not compare them. By default `gh` looks for provenance, so name the type of the SBOM. It is `https://spdx.dev/Document/v2.3` for SPDX 2.3, and `https://cyclonedx.org/bom` for CycloneDX:

```sh
gh attestation verify Example.Widget.1.0.0.nupkg --repo OWNER/REPO --predicate-type https://spdx.dev/Document/v2.3 --signer-workflow dblock/nuget-package-release/.github/workflows/release.yml
```

Like provenance, this works for the `.nupkg` of the GitHub Release, not for the one that nuget.org signed. The SBOM attestation is stored on GitHub too, not on nuget.org or in the container registry.

## Publish Container Images

To publish [container images](configuration.md#container-images) to `ghcr.io`, grant `packages: write` to the job that calls `release.yml`. After the first push, link the package to the repository in the package's settings on GitHub, and set its visibility. To attest the images before they are pushed, set [`attestations`](#attest-build-provenance).

A registry with `"auth": "variables"` needs the [action](#action) in your own job, because `release.yml` cannot receive environment variables from its caller. Set them in the job's `env`, not in one step, because several steps read the registry. Containers need 0.3.0:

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

Release on the same environment as your CI with `runs-on` and `container`. Pin the image by digest, and replace the one below with the image you tested.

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
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.2.0
    with:
      tool-ref: v0.2.0
      nuget-user: example
      dotnet-version: ''
      runs-on: ubuntu-24.04
      container: mcr.microsoft.com/dotnet/sdk:10.0@sha256:0000000000000000000000000000000000000000000000000000000000000000
      system-setup-command: '["sh", "-c", "apt-get update && apt-get install --yes jq"]'
```

The image needs glibc, Git 2.18 or later, Bash, `curl`, and `jq`. Install what is missing with `system-setup-command`:

- It is a JSON list of a program and its arguments. Use an explicit shell for shell syntax.
- It runs as the image's user, usually root, before checkout, so it cannot run a file of your repository.
- It gets no action inputs, such as the repository token, and no `ACTIONS_*` variables.

Validation and packing also run as the image's user.

## Release Files Built by Other Jobs

To release files that only another runner builds, such as native libraries, build each in a job that the release job `needs`, upload it, and [download](configuration.md#download-files-built-elsewhere) it.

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
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.2.0
    with:
      tool-ref: v0.2.0
      nuget-user: example
```

With this `npr.json`, the release job downloads both artifacts into `artifacts/native/`, and the project [packs them](configuration.md#download-files-built-elsewhere).

```json
{ "download": [{ "artifact": "native-*", "into": "artifacts/native" }] }
```

- Give the files of different artifacts different paths, or the release fails.
- Upload with `overwrite: true`, because two artifacts with one name fail the release.
- Artifacts drop executable permissions, so set them again in `package-command` if needed.
- With the [`commit`](#release-an-earlier-commit) input, the earlier jobs must check out that commit too, after checking that it is in the history of the branch.
- The earlier jobs build the source commit, not the release commit, so their files must not depend on the version or the changelog. npr cannot prove which source they came from.

## Action

To run the release inside your own job, check out with `fetch-depth: 0`, then use `dblock/nuget-package-release@v0.2.0` with the same [inputs](#inputs), except `tool-ref`, `runs-on`, `container`, `system-setup-command`, `environment`, and `dry-run`. Your job sets its own `environment`. Grant the job the [permissions](#permissions). The action also has:

- `command`: `release` (default), `prepare`, `preflight`, `release-preflight`, or `dry-run` (from 0.3.0). `release-preflight` is the preflight as a step before `release`, so a problem runs the failure callbacks.
- `root`: the checkout path, `.` by default.
- `commit`: the same as for the workflow, but your job must check out the commit, with `ref: ${{ inputs.commit }}` and `fetch-depth: 0`. The action checks it before it runs anything of your project.
- `nuget-api-key` and `github-token`, which defaults to the workflow's token.
