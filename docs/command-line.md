# Command Line

Install `npr` as a local .NET tool, as the [README](../README.md#installation) shows.

`npr prepare` tests, packs, and creates the release commit and tag locally, without pushing or publishing. With [GitHub Release Notes](configuration.md#github-release-notes), it also asks GitHub for the notes, which needs a GitHub token. `npr release` also publishes to nuget.org, pushes, creates the GitHub Release, and advances the version.

```sh
dotnet npr prepare
dotnet npr release --release-version 1.2.0
```

`npr release` can also run in two phases, which is how the [action](github-actions.md#release-artifact) runs it. `--phase prepare` stops after the local tag, like `npr prepare`, and writes `release.json` into the artifact directory, a manifest with the SHA-256 of every package, release asset, and the bundle. `--phase publish` continues in the same checkout from that artifact directory. It checks every file against the manifest, then publishes those files without packing again, pushes, creates the GitHub Release, and advances the version. Unlike `npr prepare`, a failing prepare phase runs the [failure callbacks](configuration.md#callbacks), and the publish phase runs the success or failure callbacks.

```sh
dotnet npr release --phase prepare --artifact-directory ../npr-release
dotnet npr release --phase publish --artifact-directory ../npr-release
```

In GitHub Actions, where `GITHUB_ACTIONS` is `true`, the publish phase needs `--artifact-id ID`, and fails without it. It downloads the uploaded `npr-release-<run>-<attempt>` artifact through the REST API before anything is published. It must belong to the current run and attempt from `GITHUB_RUN_ID` and `GITHUB_RUN_ATTEMPT`, not be expired, match the size and SHA-256 that GitHub lists, and hold exactly the files of the manifest with the same bytes. This needs the `actions: read` permission. The action passes `--attestations build-provenance`, `--attestation-id`, and `--attestation-url` when it [attests](github-actions.md#attest-build-provenance) the files. With `--attestations build-provenance` and no `--attestation-id`, the publish phase fails before it publishes. `build-provenance` is the only kind, and an empty list means none.

`--release-version` also takes the name of a [channel](configuration.md#prerelease-channels) that `npr.json` declares, such as `next`. It releases a channel prerelease of the checked-out commit, such as `1.2.0-next.14`, instead of the version file. It works with `npr prepare`, `npr release`, both phases, and `npr preflight`, and the publish phase needs the same channel as the prepare phase. A channel prerelease uses GitHub for its notes, so it needs a GitHub token when the remote is on GitHub, also to prepare. It leaves the checkout on a detached HEAD at the release commit. Its preflight checks that the remote would accept the tag, and only the tag rulesets, since nothing is pushed to a branch.

```sh
dotnet npr release --release-version next
```

`npr verify` checks later that nuget.org serves the packages that a release kept in its artifact directory, such as the downloaded workflow artifact.

```sh
dotnet npr verify --release-version 1.2.0 --artifact-directory npr-release
```

For a stable release, it also checks each [floating tag](configuration.md#floating-tags) that the `npr.json` of the release commit names. When the `destinations` of `npr.json`, or of the channel for a channel build, have no `nuget`, it looks up nothing on nuget.org, and reports each package as `not-checked` with a `verification` of `pending`.

With `--attestations build-provenance`, it first runs `gh attestation verify FILE --repo OWNER/REPO` for each package and each file in the `assets` directory, and fails on the first file without a valid [build provenance attestation](github-actions.md#attest-build-provenance). The `gh` command must be installed and signed in. The repository is `github-repository`, the Actions repository, or the GitHub remote. Its JSON then has an `attestations` entry of the `kind` `build-provenance`, with the `name` of each checked file under `subjects`.

`npr preflight` checks what a release needs, without changing the working tree, the branches, the tags, the remote, nuget.org, or GitHub. It runs no hooks and never starts the `runner` of `npr.json`.

```sh
dotnet npr preflight
```

- The guard of a release: the branch, a clean working tree at the remote tip, a free tag, and the [download](configuration.md#download-files-built-elsewhere) directories.
- The changelog has notes for the version.
- `git push --dry-run` of the branch and the tag, which fails without push access, such as the `contents: write` permission in GitHub Actions. It sends nothing.
- The nuget.org credentials, unless `destinations` has no `nuget`. Trusted publishing exchanges the GitHub OpenID Connect token for a short-lived API key, as a release does, and never uses the key. An API key in `NUGET_API_KEY` can only be checked by publishing, so npr reports only that it is set.
- With [container images](configuration.md#container-images), the login and the tags of each registry. It builds no images.
- The GitHub [rulesets](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/about-rulesets) of the branch and the tag. A branch rule that requires pull requests, status checks, signed commits, deployments, or a merge queue, or that restricts updates, fails the check, and so does a tag rule that restricts creation or requires signatures. Rules that the token can bypass are fine. Classic branch protection needs admin access to read, so it only produces a warning. The rulesets are read from the repository of `github-repository`, or of the remote when it is on GitHub, also without a GitHub Release. With [floating tags](configuration.md#floating-tags), a tag rule that restricts creating or updating them, or forbids non-fast-forward pushes, fails too. Rules on commit messages, authors, or tag names are not checked.

It reports every problem at once and exits with 1 when there is one. On success, its JSON has the `version`, `tag`, and `branch` that a release would use, and what each check found in `checks`.

Each command writes one JSON object to standard output, and progress to standard error. It exits with 0 on success, 1 when the release fails or a preflight finds a problem, and 2 for a usage error. A release that nuget.org does not show in time still succeeds, with `"verification":"not-visible"`. Run `dotnet npr --help` for every option.

## Result

A release writes a result like this one.

```json
{"operation":"release","version":"1.2.0","tag":"v1.2.0","packages":[{"id":"Example.Widget","file-name":"Example.Widget.1.2.0.nupkg","outcome":"published"}],"next-version":"1.2.1","verification":"verified"}
```

A phase adds `"phase":"prepare"` or `"phase":"publish"`. A channel prerelease, and its preflight, add `"channel":"next"`. Its packages have the outcome `skipped` when the release or channel does not publish to nuget.org. A publish phase with an attestation adds `attestations`, with one entry of the `kind` `build-provenance`, with its `id`, its `url` when the workflow reported one, and the `name` and `sha256` of each file under `subjects`. With [release assets](configuration.md#release-assets), the result also lists each attached file under `assets`, with its `name`, `size`, and `sha256`, ending with the inventory. With [floating tags](configuration.md#floating-tags), `floating-tags` lists the `vX` and `vX.Y` tags that point at the release, or for `npr verify`, the tags that it checked. It is omitted when there are none.
