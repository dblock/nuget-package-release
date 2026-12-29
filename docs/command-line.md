# Command Line

Install `npr` as a local .NET tool, as the [README](../README.md#installation) shows. Run `dotnet npr --help` for every option.

| Command | What it does |
| --- | --- |
| `npr prepare` | Tests, packs, and creates the release commit and tag locally, without pushing or publishing. |
| `npr release` | Also publishes to nuget.org, pushes, creates the GitHub Release, and advances the version. A [tag-only release](configuration.md#tag-only-releases) does not change the branch, and one [through a pull request](configuration.md#releases-through-pull-requests) opens a pull request. |
| `npr preflight` | Checks what a release needs, without changing anything. |
| `npr verify` | Checks that nuget.org serves a finished release. |

## Prepare and Release

```sh
dotnet npr prepare
dotnet npr release --release-version 1.2.0
```

With [GitHub Release Notes](configuration.md#github-release-notes) or [releases through pull requests](configuration.md#releases-through-pull-requests), `prepare` needs a GitHub token.

`--release-version` also takes the name of a [channel](configuration.md#prerelease-channels), such as `next`, to release a prerelease of the checked-out commit. A channel uses GitHub for its notes, so it needs a GitHub token when the remote is on GitHub, also to prepare. It leaves the checkout on a detached HEAD at the release commit.

```sh
dotnet npr release --release-version next
```

An exact version of a declared channel, such as `1.2.0-next.4`, is a [build of that channel](configuration.md#choose-the-version-of-a-build-first) too.

## Preflight

```sh
dotnet npr preflight
```

It runs no hooks and never starts the `runner`. It checks:

- The branch, a clean working tree at the remote tip, a free tag, and the [download](configuration.md#download-files-built-elsewhere) directories.
- The changelog has notes for the version, and the [version references](configuration.md#version-references) match.
- Push access to the branch and the tag, with `git push --dry-run`.
- The nuget.org credentials, unless `destinations` has no `nuget`. In GitHub Actions, npr masks a key that nuget.org issues. An API key in `NUGET_API_KEY` can only be checked by publishing, so npr reports only that it is set.
- With [container images](configuration.md#container-images), the login and the tags of each registry. It builds no images.
- The GitHub [rulesets](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/about-rulesets) of the branch and the tags. A branch rule that requires pull requests, status checks, signed commits, deployments, or a merge queue, or that restricts updates, fails the check. So does a tag rule that restricts creation or requires signatures, or, with [floating tags](configuration.md#floating-tags), that restricts creating or updating them or forbids non-fast-forward pushes. Rules that the token can bypass are fine, but a bypass for pull requests only does not count. The error says whether a release [through a pull request](configuration.md#releases-through-pull-requests) satisfies the branch rules, and also offers a [tag-only release](configuration.md#tag-only-releases). Rules on commit messages, authors, or tag names are not checked. Classic branch protection needs admin access to read, so it only warns, with the same advice. A dry run cannot confirm that classic protection lets the workflow push, and a refused push fails after publication.

For a channel, the push and ruleset checks cover only the tag. So they do for a [tag-only release](configuration.md#tag-only-releases), which also needs a version and a dated changelog section, and whose commit only has to be in the history of the remote branch.

For a release [through a pull request](configuration.md#releases-through-pull-requests), the push and ruleset checks cover the tag and the `release/` branch. It also checks that the pull request of the last release is merged, and that GitHub Actions may create pull requests. Most tokens cannot read that setting, so it then only warns.

With `--attestations sbom`, it also checks that `npr.json` sets [`sbom`](configuration.md#sbom).

`npr release --phase preflight` is the same check as the first step of a release: a problem runs the [failure callbacks](configuration.md#callbacks). The reusable workflow and the `release-preflight` action command use it.

It reports every problem at once. On success, its JSON has the `version`, `tag`, and `branch` that a release would use, and what each check found in `checks`.

## Verify

Run it on the artifact directory of a release, such as the downloaded workflow artifact.

```sh
dotnet npr verify --release-version 1.2.0 --artifact-directory npr-release
```

- It checks that the remote has the tag, and looks for each package on nuget.org. Symbol packages are `not-checked`, since nuget.org does not serve them.
- Without `nuget` in the `destinations` of the release or channel, each package is `not-checked` and `verification` is `pending`.
- For a stable release, it checks each [floating tag](configuration.md#floating-tags) in the `npr.json` of the release commit.
- With `--attestations build-provenance`, it first runs `gh attestation verify` on each package, release asset, and [container image](configuration.md#container-images), and fails on the first without a valid [attestation](github-actions.md#attest-build-provenance). It accepts an attestation of a release that ran in your repository, signed by one of your workflows or by the reusable workflow of `nuget-package-release`. This needs `gh`, signed in. The repository is `github-repository`, the Actions repository, or the GitHub remote.
- With `--attestations sbom`, it does the same for the [SBOM attestation](github-actions.md#attest-an-sbom) of each file and image, in the format of the release's SBOM. It fails without a configuration that sets `sbom`. One SBOM signed for each file and image must be the SBOM in the artifact directory, or it fails. It compares the JSON values, since signing rewrites the JSON. It checks only the kinds that you name, so list both as `build-provenance,sbom`.
- `--attestations` needs the whole artifact directory of the release, and fails when a file differs from `release.json`. It also fails when it cannot read the `npr.json` of the release commit. When neither the release commit nor the checkout has an `npr.json`, it fails only if `release.json` has no `images`, as in a release that a version before 0.4.0 prepared. Pass `--config` if your configuration has another name.
- For the images of a stable release, `--attestations` first checks that the version tag in each registry holds the digest in `release.json`. A public image needs no login. A private one needs the login variables of its registry. npr downloads the index of each image and never builds it again, so any computer can check a release.
- It exits with 1 when nuget.org does not serve a package in time.

## Release in Two Phases

The [action](github-actions.md#release-artifact) releases in two phases, so it can upload the files before publishing them. You can too.

```sh
dotnet npr release --phase prepare --artifact-directory ../npr-release
dotnet npr release --phase publish --artifact-directory ../npr-release
```

`prepare` stops after the local tag and writes `release.json`, with the SHA-256 of each file. Unlike `npr prepare`, it runs the [failure callbacks](configuration.md#callbacks) when it fails. `publish` must run in the same checkout. It checks every file against `release.json` and publishes without packing again. For a channel, give `publish` the name of the channel or the exact version of the build with `--release-version`.

In GitHub Actions, `publish` also needs `--artifact-id ID` of the uploaded `npr-release-<run>-<attempt>` artifact of the current run and attempt, and the `actions: read` permission. It publishes nothing unless the download matches the prepared files. With `--attestations build-provenance`, it also needs `--attestation-id`, and accepts `--attestation-url`. With `--attestations sbom`, it needs `--sbom-attestation-id`, and accepts `--sbom-attestation-url`. Give `prepare` the same `--attestations`, so that a release without an SBOM stops before it changes anything.

## Output and Exit Codes

Each command writes one JSON object to standard output, and progress to standard error. It exits with 0 on success, 1 when the release fails or a preflight or verify finds a problem, and 2 for a usage error. A release that nuget.org does not show in time still succeeds, with `"verification":"not-visible"`.

A release writes a result like this.

```json
{"operation":"release","version":"1.2.0","tag":"v1.2.0","packages":[{"id":"Example.Widget","file-name":"Example.Widget.1.2.0.nupkg","outcome":"published"}],"next-version":"1.2.1","verification":"verified"}
```

| Field | When it is there |
| --- | --- |
| `phase` | `prepare` or `publish`, for a phase. |
| `channel` | A channel prerelease or its preflight. |
| `assets` | With [release assets](configuration.md#release-assets) or an [SBOM](configuration.md#sbom): the `name`, `size`, and `sha256` of each. With `assets` in `npr.json`, the inventory is the last. |
| `floating-tags` | With [floating tags](configuration.md#floating-tags): the tags that point at the release, or that `verify` checked. |
| `pull-request` | For a release [through a pull request](configuration.md#releases-through-pull-requests): its URL. |
| `attestations` | With attestations, one entry for each kind: the `kind`, `build-provenance` or `sbom`, and `subjects` with the `name` of each file and container image. A publish phase adds the `id`, the `url` when reported, and each `sha256`. |

A package's `outcome` is `skipped` when nothing is published to nuget.org.
