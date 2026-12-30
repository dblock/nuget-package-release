# Configuration

npr works without settings. Keep the version in one `<Version>` element, in `Directory.Build.props` or in the only project file that sets one. Every package shares it.

Change the defaults in an optional `npr.json` in the repository root. For example, run only unit tests and keep the version unchanged after a release:

```json
{ "validation": [["dotnet", "test", "test/Unit"]], "next-version": "disabled" }
```

## Settings

Commands are lists of a program and its arguments, run without a shell. Unknown settings and wrong types are errors.

| Setting | Default | Description |
| --- | --- | --- |
| `validation` | `[["dotnet", "test", "--configuration", "Release"]]` | Commands that run on the files of the release, before the release commit. See [Validation](#validation). |
| `pack` | `["dotnet", "pack", "--configuration", "Release"]` | The pack command. npr adds `--output`, and from 0.4.0 replaces `{release-version}` in its arguments. |
| `version-file` | discovered | The MSBuild file that sets `<Version>`. |
| `changelog` | `CHANGELOG.md` | The [changelog](#changelog). |
| `changelog-format` | `automatic` | `automatic`, `intridea`, `keep-a-changelog`, `disabled`, or [`github-release-notes`](#github-release-notes). |
| `placeholder` | `- Your contribution here.` | The line that starts a new Intridea section. |
| `timezone` | `UTC` | The IANA time zone of the release date. |
| `version-references`, `release-references` | none | [Other files](#version-references) that hold a version. |
| `workflow` | `numeric` | `numeric` releases the version file. [`semantic`](#semantic-releases) chooses the version from commit messages. |
| `next-version` | `patch`, or `disabled` in a [semantic workflow](#semantic-releases) or a [tag-only release](#tag-only-releases) | `patch`, `disabled`, or a version such as `2.0.0`. |
| `branch-updates` | `push` | `push` pushes the release commit and the next version to the branch. `pull-request` brings them there with a [pull request](#releases-through-pull-requests), and `none` makes a [tag-only release](#tag-only-releases), both from 0.4.0. |
| `tag-updates` | `commit` | `commit` tags a release commit. `none` commits nothing and [tags the source commit](#tag-the-source-commit), from 0.4.0. |
| `channels` | none | [Prerelease channels](#prerelease-channels). |
| `destinations` | `["nuget", "github"]` | Where a release goes: `nuget`, `github`, and `container`. `["nuget"]` creates no GitHub Release, and `["github"]` [does not publish to nuget.org](#releases-without-nuget). |
| `git-user-name`, `git-user-email` | the GitHub Actions bot | The [Git identity](#git-identity). |
| `remote` | `origin` | The Git remote. |
| `default-branch` | discovered | The default branch. |
| `branches` | the default branch | The [branches](#maintenance-branches) that may release. |
| `github-repository` | discovered | The GitHub repository as `owner/name`. |
| `floating-tags` | none | [`major` and `minor` tags](#floating-tags). |
| `verification-attempts` | `6` | How many times to look for the packages on nuget.org, from 1 to 60. |
| `verification-delay-seconds` | `5` | The seconds between looks, from 0 to 60. |
| `runner` | none | A command that runs npr with your own [hooks](hooks.md). |
| `success-command`, `failure-command` | none | [Callbacks](#callbacks). |
| `assets`, `package-command`, `artifact-check-command` | none | [Release assets](#release-assets). |
| `sbom` | none | The [SBOM](#sbom) that npr generates, or the path of the one that your project builds. |
| `containers` | none | [Container images](#container-images). |
| `download` | none | [Files to download](#download-files-built-elsewhere) before packing. |
| `generated-files` | none | Package paths that need not come from Git. See [Content Audit](#content-audit). |

## Validation

Validation runs after `npr` sets the version, references, and changelog, and before it commits or publishes anything, so it tests what gets released. When the release fails before its commit, `npr` puts back the files that it and its `Prepare` hooks changed. A new file, or a change that validation made to another file, stays in the checkout and is listed.

Validation, `pack`, and `package-command` run with `SOURCE_DATE_EPOCH` set to the committer time of the commit that the release started from, also in a rerun. They get the version of the release as `NPR_RELEASE_VERSION`, `pack` from 0.4.0.

Validation commands may build, but must not change the checkout, including the files that `npr` changed, because the release commits include every file. If they write files that Git does not ignore, such as `TestResults/`, the release stops and names the lines to add to `.gitignore`. Fix `.gitignore` before the first release, since a rerun checks the checkout too.

## Changelog

Keep a `CHANGELOG.md` with a `## 1.2.0 (Next)` or `## [Unreleased]` section. A release dates the section, uses it as the GitHub Release notes, and starts the next one. A project without a changelog releases too, unless `changelog-format` or `placeholder` is set. With `disabled` or `github-release-notes`, the file is never read. You can edit the notes on GitHub after the release, and a rerun keeps them.

## GitHub Release Notes

To use the [release notes that GitHub generates](https://docs.github.com/en/repositories/releasing-projects-on-github/automatically-generated-release-notes) from merged pull requests instead of a changelog:

```json
{ "changelog-format": "github-release-notes" }
```

- The notes cover pull requests merged since the highest stable `vX.Y.Z` tag of the branch. Shape them with labels and `.github/release.yml`.
- To prepare on your machine, fetch the tags first.
- Notes with no pull requests stop the release before any change.
- The notes are kept in the release tag, so reruns reuse them. A tag prepared with another format is refused.
- This needs a GitHub repository, a GitHub token, and `github` in `destinations`. It does not accept `placeholder`.

## Version References

Update other files that hold the version, such as a constant or an install command:

```json
{
  "version-references": [{ "file": "src/Widget/Constants.cs", "pattern": "const string Version = \"([^\"]+)\"" }],
  "release-references": [{ "file": "README.md", "pattern": "Example\\.Widget --version (\\d+\\.\\d+\\.\\d+)" }]
}
```

- `version-references` are set to the release version, and then to the next version.
- `release-references` are set to the release version, also a prerelease, and stay there. A channel changes neither them nor the changelog.
- A pattern is a .NET regular expression with exactly one capture group, which is replaced in every match. Each line is matched on its own.
- A missing file or a pattern that matches nothing stops the release before any change.
- A match in a file in `.github/workflows` stops the release too, because the token of a workflow cannot push a change to it. This includes a release from your own machine. Update the version there with a pull request. A [tag-only release](#tag-only-releases) accepts a match that already has the released version. A channel does not stop for `release-references`, because it does not change them.
- Patterns are JSON strings, so write each backslash twice. Capture only the version: `([0-9.]+)` also takes a period that ends a sentence.
- Each match times out after one second.

When the same version is in many files, `file` can be a glob. This needs 0.4.0, which is not released yet:

```json
{ "release-references": [{ "file": "samples/**/*.csproj", "pattern": "Include=\"Example\\.Widget\" Version=\"([^\"]+)\"" }] }
```

- `*` and `?` stop at `/`. `**` matches any number of directories, and must stand alone between slashes. `[ab]`, `[!ab]`, and `{a,b}` work too. An existing file with exactly that name is not a glob.
- Only files that Git tracks match, so `bin/` and `obj/` stay out. A file that a [hook](hooks.md) adds is not tracked yet, so it matches in that release only when the hook also runs `git add` for it. A deleted file does not match. A file that a sparse checkout leaves out stops the release. A file named literally does not have to be tracked. A symbolic link that matches stops the release.
- A glob with a backslash, an empty segment, or a `.` or `..` segment is an error.
- Every matching file with a match of the pattern gets the version. The others are skipped, such as a project that does not use the package, or a file that is not UTF-8 text.
- A glob without a file, or without a match in any file, stops the release.
- `**/*.md` also matches your changelog and upgrade guides, which name old versions. Choose a glob and a pattern that leave them alone.

Because files are skipped, a glob cannot prove that every file is covered. The output of `npr preflight`, `npr prepare`, and `npr release` names the files that are set and the ones that are skipped. Use one entry per file when each of them must have the version.

## Semantic Releases

Choose the version from [Conventional Commits](https://www.conventionalcommits.org/):

```json
{ "workflow": "semantic" }
```

| Commit | Version Change |
| --- | --- |
| `fix:`, `perf:`, or `revert:` | Patch |
| `feat:` | Minor |
| `feat!:`, or a `BREAKING CHANGE:` or `BREAKING-CHANGE:` line | Major, also from `0.x` |
| Only others, such as `docs:` or `chore:` | None. The release stops. |

- Commits since the highest stable `vX.Y.Z` release of the branch count. Types are lowercase. A commit and its `git revert` cancel each other.
- Without a release tag, the first release is `1.0.0`, whatever the version file says, unless you give a version. Tag the last published version before switching an existing project.
- `--release-version`, or the `version` input, replaces the choice and must be greater than the last release.
- `next-version` is `disabled` by default, so the version file keeps the released version and no changelog section is started. Add a `## [Unreleased]` or `## X.Y.Z (Next)` section with your notes before a release. An Intridea heading must not name a higher version than the release, such as `1.0.0` for the first one.
- With `next-version` set to `patch`, a release starts the next section. With an explicit `next-version`, the chosen version may be lower than the pending heading, which an Intridea changelog rejects. A prerelease `next-version` is an error.
- The clone needs full history. The reusable workflow fetches it.
- Prereleases and `branches` are not supported.

## Releases Through Pull Requests

A release can reach its branch through a pull request. Use this when the rules of the branch refuse a direct push. This needs 0.4.0, which is not released yet:

```json
{ "branch-updates": "pull-request" }
```

npr makes the release commit and the tag as usual, but pushes only the tag, and publishes from the tagged commit. After it has verified the release, it opens one pull request, `Release 1.2.0`, with the release commit and the next development version. Merge it with a merge commit, a squash, or a rebase. [Preflight](command-line.md#preflight) says when your rules need this, but npr never changes the setting by itself. It does not help with rules that refuse the pull request too, such as signed commits. Use a [tag-only release](#tag-only-releases) for those. The [GitHub Actions guide](github-actions.md#release-through-a-pull-request) has the permission and the repository setting that this needs.

- **The branch has the old version and changelog until you merge the pull request.** The next release stops until then, also when the pull request is missing or was closed. If it was closed, reopen and merge it, or merge the tag.
- A new [channel](#prerelease-channels) build stops while the pull request is open. A rerun still finishes a build that exists.
- The pull request comes from the branch `release/v1.2.0`. npr never forces a push to it, and no release runs from it. A branch named exactly `release` blocks it, because Git cannot have both.
- The branch may move during the release. When its changelog changed, the log and the pull request say so. An entry that was added meanwhile can end up in the released section, so move it before you merge. Resolve conflicts in the pull request.
- If the pull request cannot be opened, the run fails after publication and names the reason. Release again and give the same version to open it. See [Finish a Release Through a Pull Request](github-actions.md#finish-a-release-through-a-pull-request).
- After the release, the checkout is back at the commit it started from. A [`success-command`](#callbacks) sees the old version and changelog there, so read the version from its variables.
- A release that changes no file and has no next version opens no pull request.

The release commit has a `Branch-Updates: pull-request` trailer. A squash or a rebase leaves that commit out of the history of the branch, so the trailer tells npr which branch the release belongs to, also after you change the setting. Cut a [maintenance branch](#maintenance-branches) from the tag of a release, or from the branch after the merge.

[Semantic releases](#semantic-releases) leave out the commits of these pull requests, and [GitHub Release Notes](#github-release-notes) leave out the pull requests. npr knows them by their titles, so keep the title when you squash. A release from your own machine opens the pull request with your GitHub login. `npr prepare` pushes and opens nothing.

## Tag-Only Releases

A release can push only its tag. Use this when the rules of the branch refuse a direct push, for example because they require pull requests. This needs 0.4.0, which is not released yet:

```json
{ "branch-updates": "none" }
```

Give the version of every release, with `npr release --release-version 1.2.0` or the `version` input of the [workflow](github-actions.md#inputs). Without one, the release stops before it changes anything. A [semantic release](#semantic-releases) still chooses its version from commits, and a [channel build](#prerelease-channels) needs none either.

- npr releases the version that you give, whatever the version file on the branch says. It must be higher than every release of the branch, also those made from later commits.
- The changelog needs a dated section for the version first, such as `## 1.2.0 (2026/12/07)` or `## [1.2.0] - 2026-12-07`. Date it in a pull request. This is not needed without a changelog, or with [GitHub Release Notes](#github-release-notes).
- The version file and [references](#version-references) are committed on top of the commit that you release, and only the tag points to that commit. When nothing changes, the tag points to the commit that you release.
- The branch keeps its version and changelog, and `next-version` is `disabled`. The version there can be a placeholder, such as `0.0.0`.
- A [channel build](#prerelease-channels) uses the version in the version file when it is higher than the highest stable release of the branch. Otherwise it uses the next patch after that release. Before the first stable release, it uses the version in the version file.
- The branch may move before or during the release. The commit that you release only has to be in its history. From GitHub Actions, the [`commit`](github-actions.md#release-an-earlier-commit) input releases such a commit.
- To finish a failed release, release the same version again, also after the branch moved or released a higher version. With the `commit` input, give the same commit too. If `branch-updates` had another value at that commit, run without `commit`. A semantic release without a version finishes the highest stable release of that commit.
- Several versions can be released from one commit, such as `1.2.0-rc.1` and then `1.2.0`. In a local checkout, run `git reset --keep` with the source commit between them, because a release leaves the checkout at its own commit.

The release commit has a `Branch-Updates: none` trailer. It tells npr which branch the release belongs to, also after you change the setting.

### Tag the Source Commit

A tag-only release can also make no commit. Its tag then points to the commit that you release, as it is. This needs 0.4.0, which is not released yet:

```json
{ "branch-updates": "none", "tag-updates": "none" }
```

- The version file keeps its version, which can be a placeholder, such as `0.0.0`. The packages, the SBOM and the GitHub Release have the released version.
- The default `pack` command adds `-p:Version={release-version}`. Pass the version in your own `pack` command too. A package with another version stops the release before it creates the tag.
- Validation and `package-command` find the version in `NPR_RELEASE_VERSION`. A build from the tag without npr has the version in the version file.
- The release stops before it builds when a [reference](#version-references), the changelog or a [hook](hooks.md) would change a file that Git tracks, or add one that Git does not ignore. Remove `version-references` and `release-references`, unless the files have the version already.
- The changelog still needs a dated section for the version.
- The tag of a [channel build](#prerelease-channels) points to the commit that CI tested. Such a build does not count as a release of the branch while `channels` declares the channel. After you remove the channel, its builds count as ordinary prereleases.
- When you change `tag-updates`, the next build of a commit gets a new number, also when the commit has a build with the other setting. Finish a release with the setting that started it.

## Prereleases

Set a version such as `1.2.0-rc.1` in the version file, or pass it with `--release-version` or the `version` input. Use lowercase, since nuget.org ignores case. A version passed this way that fits a declared [channel](#prerelease-channels), such as `1.2.0-next.4` for `next`, is a build of that channel instead.

- nuget.org lists it as a prerelease, and the GitHub Release is a prerelease.
- The changelog gets its own `## 1.2.0-rc.1 (2026/12/07)` or `## [1.2.0-rc.1] - 2026-12-07` section. A pending `## 1.2.0 (Next)` section becomes it.
- The next version is `1.2.0-rc.2` after `1.2.0-rc.1`, and `1.2.0-beta.1` after `1.2.0-beta`.
- To release the final version, set `1.2.0` in the version file, and optionally rename the pending heading.

## Prerelease Channels

A channel releases a prerelease, such as `1.2.0-next.14`, from each build that passes CI. Declare it by a name of lowercase letters, digits, and hyphens that starts with a letter and is not `major`, `minor`, or `patch`:

```json
{ "channels": { "next": {} } }
```

Then release with the channel name as the version: `--release-version next`, or `version: next` in the workflow.

| Channel setting | Default | Description |
| --- | --- | --- |
| `destinations` | `["github"]` | `github` for a GitHub prerelease, `nuget` to publish to nuget.org, or both. |
| `keep` | all | How many builds to keep on GitHub, from 1 to 1000. Needs `github`. |

```json
{ "channels": { "next": { "destinations": ["github", "nuget"], "keep": 10 } } }
```

A build must be higher than every stable release tagged in the history of the branch, so after `1.2.0` is released there, a numeric workflow needs a higher version in the version file. With [`"branch-updates": "none"`](#tag-only-releases), the build takes its version from the last stable release instead. A build of an older commit is compared with the releases up to the tip of the branch. Stable tags of other branches do not count. A detached commit builds the branch that started the run, such as the branch that CI tested before a `workflow_run`, when it is a release branch, and the default branch otherwise. When `branches` leaves out the default branch, the first listed branch takes its place.

A channel with `github` needs `github` in the top-level `destinations`. Without `github`, release assets are built and checked but attached nowhere.

Running again on a commit that already has a build of the channel finishes that build. It keeps its version, also after a newer stable release.

### Release a Build After CI

```yaml
name: Next

on:
  workflow_run:
    workflows: [Test]
    types: [completed]
    branches: [master]

permissions:
  actions: read
  contents: write

concurrency:
  group: next-${{ github.repository }}
  cancel-in-progress: false

jobs:
  next:
    if: github.event.workflow_run.conclusion == 'success' && github.event.workflow_run.event == 'push' && github.event.workflow_run.head_repository.full_name == github.repository
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.2.0
    with:
      tool-ref: v0.2.0
      version: next
```

- A `workflow_run` can only release a channel, by its name or [by the exact version of a build](#choose-the-version-of-a-build-first). npr stops without a version, with a stable one, or with an ordinary prerelease. Start those releases by hand.
- A channel with `nuget` also needs `id-token: write` and `nuget-user`, or the `nuget-api-key` secret.
- The deployment branches of the `release` environment must include the default branch. Required reviewers would hold every build. To hold only releases, [use another environment](github-actions.md#require-approval-for-a-release) for them.
- GitHub keeps only the newest pending run of a concurrency group, so a burst of pushes may skip builds. The next build of the same branch includes their commits. With maintenance branches, a push to one branch can cancel the pending build of another.

### Choose the Version of a Build First

An earlier job can choose the version, for example to put it into something it builds. Pass it on as an exact version, with `--release-version 1.2.0-next.4` or `version: 1.2.0-next.4`. It is still a build of `next`, with the destinations and settings of that channel.

- `npr preflight --release-version next` prints the next version of the checked-out commit as `version`.
- The release stops when the version is not the next build of the channel, or the build that the commit already has.
- With [`"branch-updates": "none"`](#tag-only-releases), the version stays valid when a stable release is published in between. In a [semantic workflow](#semantic-releases), it does not.
- A prerelease that fits no declared channel, such as `1.2.0-rc.1`, is an ordinary [prerelease](#prereleases).

### How a Channel Numbers Builds

- The base is the version in the version file, which must be stable and not released yet. With [`"branch-updates": "none"`](#tag-only-releases), it is the next patch of the last stable release of the branch, unless the file has a higher version. When another branch already released that version, the build stops until you raise the version in the file. In a [semantic workflow](#semantic-releases), it is `1.0.0` before the first release, then the version chosen from commits, or the next patch.
- The number is one more than the highest tag of this channel and base on the remote. When another run pushes the same tag first, the release fails, and you run it again.
- The commit must be on the default branch, or on a listed [maintenance branch](#maintenance-branches). A commit older than the newest build of its branch is refused. With `"branch-updates": "none"`, so is a commit older than the last stable release. A build of another release branch does not count.
- To build maintenance branches after CI, add them to `branches` of `workflow_run` and run CI on their pushes. Keep the `if`, which skips failed runs, pull requests, and forks. Outside GitHub Actions, check out a maintenance branch by name, because a detached commit builds the default branch.
- Only the tag is pushed. No branch, changelog, or release reference changes. The tag is on a commit with the version of the build, or on the tested commit with [`"tag-updates": "none"`](#tag-the-source-commit).
- GitHub generates the notes, also without merged pull requests. Without GitHub, the notes list the commits since the last stable tag.

The tag is pushed before publishing to nuget.org. If publishing fails, rerun the failed build to finish its version, or let the next build take the next number. A version that nuget.org rejects for good keeps its tag without packages.

Without `nuget`, packages are `skipped`, `verification` is `pending`, and `Publish` and `Verify` hooks do not run.

nuget.org keeps every version, also with `keep`. You can only hide a version from search.

### Delete Old Builds

With `keep`, each successful build deletes the GitHub prereleases and tags of older builds of the channel. Releases, release candidates, and other channels stay. Builds of all branches count together, ordered by version.

- A published release that is not a prerelease keeps its tag. A draft stays, but its tag goes.
- A run looks at 20 older builds at most.
- A channel with `nuget` keeps the tags, because the packages point at them. It only looks at the 20 highest older builds, so delete older prereleases by hand when you add `keep` to a channel with more.
- A failed deletion makes npr exit with 1 although the release succeeded. The next build tries again.
- If the top-level `destinations` has no `github`, or there is no GitHub repository, nothing is deleted.
- A tag ruleset must allow deleting the tags, which [preflight](command-line.md#preflight) checks.

### Use a Channel Build

From nuget.org, use a floating version. `--prerelease` takes the newest prerelease of any kind, which may be from another channel.

```sh
dotnet add package Example.Widget --version '1.2.0-next.*'
dotnet add package Example.Widget --prerelease
dotnet tool install --global Example.Widget.Tool --prerelease
```

From GitHub, download the packages of the newest build and add the folder as a source:

```sh
tag=$(gh release list --repo example/widget --json tagName --jq '[.[] | select(.tagName | test("-next\\.[0-9]+$"))][0].tagName')
gh release download "$tag" --repo example/widget --pattern '*.nupkg' --dir packages
dotnet nuget add source "$PWD/packages" --name widget-next
dotnet add package Example.Widget --version "${tag#v}"
```

## Releases Without NuGet

Distribute the packages only as assets of the GitHub Release:

```json
{ "destinations": ["github"] }
```

No nuget.org account, key, or `id-token: write` is needed. The remote must be on GitHub. Packages are `skipped` and `verification` is `pending`. A rerun stops rather than replace an attached package that has other contents.

## Floating Tags

Move `vX` and `vX.Y` tags to each release:

```json
{ "floating-tags": ["major", "minor"] }
```

- `major` moves `vX` and `minor` moves `vX.Y`, after nuget.org and the GitHub Release.
- An existing tag never moves back. A missing tag is created at the release, even behind a later one, so after you enable this or delete a tag, release the latest version of the line.
- Prereleases and channels move no tag.
- A tag on a commit without a release tag of its line stops the release. Delete or move it and run again.
- The push fails when a tag changed after npr read it.
- Tag rulesets must let the workflow create and update these tags.

## Maintenance Branches

List the branches that may release, to patch an older line:

```json
{ "branches": ["master", "1-2-stable"] }
```

- Names are exact. The list replaces the default, so include the default branch.
- Put the setting in `npr.json` on the maintenance branch itself.
- Start the workflow on that branch, for example `gh workflow run publish.yml --ref 1-2-stable`.
- Add the branch to the deployment branches of the `release` environment, and of [any other](github-actions.md#require-approval-for-a-release) that you release in, and let the workflow push to it, as in [Enable Trusted Publishing](../README.md#3-enable-trusted-publishing).
- The release commit, tag, and next version go to that branch. A [tag-only release](#tag-only-releases) pushes only the tag, and a release [through a pull request](#releases-through-pull-requests) opens a pull request for that branch. Its GitHub Release is not marked latest, so mark it on GitHub if it should be.

## Git Identity

npr commits and tags as `github-actions[bot]` in GitHub Actions, and as Git is configured elsewhere. To use another identity:

```json
{ "git-user-name": "Release Bot", "git-user-email": "release@example.com" }
```

The `git-user-name` and `git-user-email` workflow and action inputs, or the `NPR_GIT_USER_NAME` and `NPR_GIT_USER_EMAIL` variables, win over `npr.json`. Git's `GIT_AUTHOR_*` and `GIT_COMMITTER_*` variables and `author.*` and `committer.*` settings win over both. This signs nothing, and pushing still uses the workflow's token.

## Release Assets

Attach files that your project builds, such as executables, to the GitHub Release:

```json
{
  "package-command": ["dotnet", "publish", "src/Widget.Cli", "--configuration", "Release", "--runtime", "linux-x64", "--self-contained", "-p:PublishSingleFile=true", "--output", "artifacts/assets"],
  "artifact-check-command": ["dotnet", "run", "--project", "build/CheckAssets", "--", "{artifact-directory}", "{release-version}"],
  "assets": ["artifacts/assets/widget"]
}
```

The three settings go together and need `github` in `destinations`. With [`download`](#download-files-built-elsewhere), `package-command` is optional.

| Command | Runs | Placeholders | Variables |
| --- | --- | --- | --- |
| `package-command` | on the release commit, after packing and before any publication | `{release-version}`, `{release-commit}` | `NPR_RELEASE_VERSION`, `NPR_NEXT_VERSION`, `NPR_RELEASE_COMMIT`, `SOURCE_DATE_EPOCH` |
| `artifact-check-command` | on the copies of the assets | `{artifact-directory}`, `{release-version}`, `{release-commit}` | `NPR_ASSET_DIRECTORY`, `NPR_RELEASE_VERSION`, `NPR_NEXT_VERSION`, `NPR_RELEASE_COMMIT` |

- Neither command may change the repository, make a commit, or switch branches, so write to an ignored directory such as `artifacts/`.
- Each glob is relative to the root and must match a file. `*` and `?` stay within a directory, `**` spans directories, and `[abc]`, `[!abc]`, and `{a,b}` work. `*` also matches names that start with `.`, so keep `.gitkeep` out of the directory.
- Files in `.git` and in linked directories are never selected. Symbolic links, duplicate names, and names of packages, the inventory, or `release.bundle` are errors.
- Names may use only letters, digits, `.`, `_`, and `-`, and may not start or end with `.`, since GitHub renames others.
- npr also attaches `<id>-<version>.assets.json`, which lists the package ID, version, commit, and each file's name, size, and SHA-256.
- npr checks the copies again before attaching them, and stops if a command changed them.
- A published asset is never replaced, and a rerun builds again. Make builds reproducible, or delete a wrong asset on GitHub before rerunning.

### SBOM

An SBOM, a software bill of materials, lists what is in the packages, images, and other files of a release. One setting is enough. This needs 0.4.0, which is not released yet:

```json
{
  "sbom": { "generate": "cyclonedx" }
}
```

npr then lists the packages and their dependencies with [CycloneDX for .NET](https://github.com/CycloneDX/cyclonedx-dotnet), and attaches `sbom.cdx.json` to the GitHub Release. You install nothing, and your checkout does not change.

- The versions are those that NuGet restored when the packages were built. Someone who installs a package can get other versions within its ranges. Commit [`packages.lock.json`](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#locking-dependencies), so that a rerun restores the same versions.
- Indirect dependencies and projects that a package references are listed. Packages that only tests or other unreleased projects use are not. A project that the release does not publish has no package URL. Neither have the released packages when neither `destinations` nor a [channel](#prerelease-channels) sends them to nuget.org, because a URL would mean a package there.
- A package that only the build uses, such as an analyzer, is not listed when its reference has `PrivateAssets="all"`. Without that, a released library depends on it, so it is listed. A tool has no such dependencies, so an analyzer of a tool is not listed. A package with assemblies is always listed, and so is an analyzer that depends on one.
- A self-contained tool is listed with the .NET runtime of each platform that it ships. npr reads that from the `.runtimeconfig.json` and `.deps.json` files in the package. A tool with `PublishAot` or `PublishSingleFile` has no such files, so it stops the release and needs a path instead. The small program that starts a tool, from `Microsoft.NETCore.App.Host`, is not listed.
- Several packages share one SBOM. The first by package ID is its main component, and the others are components with their dependencies.
- The same commit and restore give the same file in any directory. With container images, this needs image files that are the same too, because the SBOM has their digests. The time is that of the commit the release started from. User names, passwords, and tokens in URLs are left out.
- Every package needs one project in the checkout with its package ID, which `pack` restores there. A package that is packed from a `.nuspec` file or elsewhere needs a path instead.
- For [container images](#container-images), it also lists each image and the packages of its operating system. See [Images in a Generated SBOM](#images-in-a-generated-sbom).
- For [release assets](#release-assets), it lists only the packages of the release and their dependencies. If your files hold anything else, [include files of your own](#include-your-own-files).
- npr reads the restored packages before `package-command` runs, so that command can restore again for other platforms. No asset can have the name `sbom.cdx.json`.
- npr installs CycloneDX 6.3.2 in a temporary directory, from the NuGet sources of the repository. It needs nuget.org or another source that has this version. CycloneDX itself reads only the packages that NuGet restored, and contacts no source. When the installation or the tool fails, the release stops before anything is published, also in a dry run.

To publish an SBOM that your project builds, set its path instead. Build it with `package-command` or a [hook](hooks.md), or [download](#download-files-built-elsewhere) it:

```json
{
  "package-command": ["sh", "build/sbom.sh", "{release-version}"],
  "sbom": "artifacts/widget.spdx.json"
}
```

- The file is SPDX 2 JSON, or CycloneDX JSON with a `serialNumber`, of at most 16 MiB. A missing, larger, or invalid file stops the release before anything is published, also in a dry run.
- The path is relative to the root, with no wildcards. It does not need `assets` or `artifact-check-command`. The rules for [asset names](#release-assets) apply.
- npr attaches the file to the GitHub Release once, also when a glob of `assets` selects it, and lists it in the inventory of the assets. Without `assets`, there is no inventory. An image glob of `containers` never selects it.
- Build the same file in a rerun, too. Use a fixed serial number or namespace, and `SOURCE_DATE_EPOCH` for the time. `package-command` gets it, and a hook reads it from `context.SourceDateEpoch`.
- If you publish container images, list the packages of their operating system too. npr cannot tell that they are missing.

An SBOM with other contents is never replaced on GitHub, so a rerun that makes another one stops there. Both forms need `github` in `destinations`. To sign the SBOM for every published file and image, set [`attestations: sbom`](github-actions.md#attest-an-sbom).

#### Images in a Generated SBOM

npr reads the packages from the image files, without Docker or a network connection. An `os-release` file or package database of more than 64 MiB, or more than 256 MiB in one image, stops the release.

| Image | Listed |
| --- | --- |
| Alpine, Wolfi, Debian, Ubuntu, distroless, and others with apk or dpkg | The image in each repository, its operating system, and every installed package. |
| `FROM scratch` | The image in each repository. |
| Fedora, Red Hat, and other systems without apk or dpkg | The release stops, because npr cannot read their packages. Publish an SBOM that your project builds. |

npr does not find programs, libraries, or npm packages that a `Dockerfile` copies or downloads into the image. An image without an `os-release` file and a package database, such as `busybox`, counts as `FROM scratch`. A prerelease or channel build lists its images in the same way, although npr does not push them. If your images hold such files, [include a list of them](#include-your-own-files).

#### Include Your Own Files

npr does not find everything that a release can hold, such as the npm packages of a web application, or a C library that is linked into a program. List them in CycloneDX files, and npr adds them to the SBOM that it generates:

```json
{
  "sbom": { "generate": "cyclonedx", "include": ["artifacts/portal.cdx.json", "linked.cdx.json"] }
}
```

A tool can write such a file, for example npm, here for the application in `portal/`:

```json
{
  "sbom": { "generate": "cyclonedx", "include": ["artifacts/portal.cdx.json"] },
  "package-command": ["sh", "-c", "mkdir -p artifacts && cd portal && npm sbom --sbom-format cyclonedx --omit dev --package-lock-only > ../artifacts/portal.cdx.json"]
}
```

The `package.json` needs a `version`, such as `0.0.0`. Without one, npm fails with `EINVALIDPURLTYPE`.

You can also write one yourself and commit it:

```json
{
  "bomFormat": "CycloneDX",
  "specVersion": "1.6",
  "components": [{ "type": "library", "name": "musl", "version": "1.2.5" }]
}
```

- Each entry is a path or a glob relative to the root, as for [release assets](#release-assets), and must match a file. No two files can have the same name. Build the files with `package-command`, which needs no `assets` here, in a directory that Git ignores.
- Each file is CycloneDX JSON of a version from 1.4 to 1.6, of at most 16 MiB. Many tools write another version unless you ask for 1.6, for example with `syft scan dir:. -o cyclonedx-json@1.6` or `cdxgen --spec-version 1.6`. A missing or invalid file, or one that takes longer than a minute to read, stops the release before anything is published, also in a dry run.
- npr takes the components and their dependencies, with the component that the file describes. It leaves out the annotations and the other metadata, such as the serial number, time, and tools, so a tool that changes them with each run still gives the same SBOM. npm names the application after its directory, so keep that name the same.
- It also leaves out the `evidence` and `signature` of a component, links to local files, and user names, passwords, and tokens in URLs. A URL that can have a password or token that npr cannot remove is an error. One such URL is `https://user:pa/ss@example.com`, because nothing says where the password ends. Another is `https://example.com:8080/a@main`, which can have the password `8080/a`. Percent-encode `/`, `?`, `#`, `&`, `@`, spaces, and quotes in a password, and an `@` after a port. An `@` before an npm scope, a version, a commit, or a digest is allowed, and so is one after `.git`.
- It does not find every secret. Everything else is published, so check the file. npr does not find:
  - a password outside a URL, such as in a description or a property.
  - encoded text, such as a license text in Base64.
  - a token in the path of a URL, or in a parameter whose name does not say so, such as `?t=`.
  - a user name or token without a colon that has an unencoded `/`, `?`, or `#`, such as `https://to/ken@example.com`, which reads as the host `to`.
  - every user name, password, or token with an unencoded space or quote, such as `https://my name:password@example.com`, or the rest of a token after an unencoded `#` or `&`.
  - every password in a URL that is malformed in another way, such as `https:/token@example.com` or one with several unencoded `@`.
  - a password after which the `@` reads as one that is allowed, such as `https://user:12/@example.com` or `https://user:12/34@1.2.3`.
  - paths of your machine in text other than links.
- A package that npm marks as private, because its `package.json` has `"private": true`, keeps its name and version but not its package URL. That URL would mean the package with the same name in the public npm registry, which can be another one. With `--package-lock-only`, npm does not mark a private package that you install from a tarball. Other tools, such as `cdxgen`, mark none, so remove those package URLs yourself. A file that lists the same name and version both as a private and as a public package is an error. Rename the private one.
- Each `bom-ref` gets the name of its file in front, such as `portal.cdx.json#ms@2.1.3`, so files cannot conflict. A component that npr also finds itself is then listed twice.
- A file with anything else, such as `services`, `vulnerabilities`, `compositions`, or cryptographic assets, is an error, because npr would have to leave it out.

## Container Images

Push images that your build saves as files, with `docker save` or as OCI layouts, to registries after the GitHub Release. No Docker is needed in the release job. Attach each image as a [release asset](#release-assets):

```json
{
  "destinations": ["nuget", "github", "container"],
  "package-command": ["sh", "build/images.sh", "{release-version}"],
  "artifact-check-command": ["sh", "build/check-images.sh"],
  "assets": ["artifacts/images/widget-*.tar.gz"],
  "containers": [
    { "registry": "ghcr.io", "repository": "octocat/widget", "images": ["widget-*.tar.gz"] },
    { "registry": "widget.azurecr.io", "repository": "widget", "images": ["widget-*.tar.gz"], "auth": "variables", "username-variable": "ACR_USERNAME", "token-variable": "ACR_TOKEN" }
  ]
}
```

| Setting | Description |
| --- | --- |
| `registry` | The registry host, with a port if needed. npr uses HTTPS. |
| `repository` | The repository, in lowercase. |
| `images` | Globs over release asset names. Each file is one image with a `manifest.json`. |
| `auth` | `github-token` (default), only for `ghcr.io`, or `variables`. |
| `username-variable`, `token-variable` | With `variables`, the environment variables that hold the login. |

`containers` needs `container` and `github` in `destinations`, and `assets`. `container` needs `containers`. A registry and repository pair may appear once.

`github-token` sends `GITHUB_ACTOR` and `GH_TOKEN` or `GITHUB_TOKEN`, and works only for `ghcr.io` without a port, so no other registry gets your GitHub token. npr sends a login only to the registry and its HTTPS token service, ignoring proxy settings. A stable release, also a dry run, needs the login and stops without one before it publishes the packages. A prerelease publishes no image, so it needs none. `npr verify` needs a login only for a private image.

- Several files make one multi-platform image. Two images for one platform are an error.
- A stable version is tagged `1.2.3`, `1.2`, and `latest`. `1.2` and `latest` never move back.
- A version tag is never replaced. The same image is reused, and another stops the release.
- Prereleases and channels push no image, but npr still reads their image files, so a bad file stops them.
- A version tag that holds another image stops the release before anything is published. So `npr prepare` needs registry access too.
- If a registry fails, run the release again and npr pushes what is missing. It needs byte-identical image files.
- Run a failed release again with the same .NET runtime. Another one can compress plain layers to other bytes, and npr then stops, because the version tag holds another digest.
- Plain layers are compressed with gzip, compressed layers are pushed as they are, and zstd is refused. Files and uncompressed layers may be at most 2 GiB.
- The first push creates the `ghcr.io` package. If listing its tags fails with 401 or 403, push any image once by hand, and run again.
- `npr verify` checks registries only with [`--attestations`](command-line.md#verify).

See [Publish Container Images](github-actions.md#publish-container-images) for permissions.

## Download Files Built Elsewhere

Download files before packing, so that packages and release assets can include them:

```json
{
  "download": [
    { "artifact": "native-*", "into": "artifacts/native" },
    { "release": "v1.2.0", "asset": "widget-1.2.0-*.zip", "into": "artifacts/previous" },
    { "url": "https://example.com/tools/signer-2.1.zip", "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "into": "artifacts/tools" }
  ]
}
```

| Setting | Downloads |
| --- | --- |
| `artifact` | Each artifact of the current GitHub Actions run with a matching name or glob, extracted into `into`. At least one must match, none expired or empty, and no two with one name. `npr-release-*` never match. Needs `actions: read`. |
| `release` and `asset` | Each asset of this repository's published release with that tag whose name matches. At least one must. |
| `url`, `sha256`, and `name` | One HTTPS file with that SHA-256, saved as `name`, by default the last part of the URL. |

- Each `into` must be an empty or new directory in the repository that Git ignores, outside `.git`, and not through a symbolic link.
- Two downloads of one path fail. A ZIP entry that leaves its directory is rejected. A download, and an expanded artifact, may be up to 1 GiB.
- Artifact and release downloads use `GH_TOKEN`, `GITHUB_TOKEN`, or `gh auth token`, and check the size and digest that GitHub lists. A `url` download sends no credentials. At most five redirects are followed, only to HTTPS, without the token.
- Every run downloads again. Remove the `into` directories before you run again in the same checkout, also for `npr release` after `npr prepare`.
- Once a release published anything, rerun only the failed job, since rebuilt files may differ and stop the release.

To pack downloaded files, add them to a project:

```xml
<ItemGroup>
  <None Include="../artifacts/native/win-x64/*.dll" Pack="true" PackagePath="runtimes/win-x64/native/" />
  <None Include="../artifacts/native/osx-arm64/*.dylib" Pack="true" PackagePath="runtimes/osx-arm64/native/" />
</ItemGroup>
```

See [Release Files Built by Other Jobs](github-actions.md#release-files-built-by-other-jobs) for a workflow.

## Content Audit

Every file in a `.nupkg` must be build output, NuGet metadata, or have the same bytes as a file in Git at the release commit or a downloaded file. This catches an uncommitted or changed README, icon, license, or `build/` file.

- Build output is everything under `lib/`, `ref/`, `runtimes/`, `analyzers/`, `tools/`, and `tasks/`, and `.dll`, `.exe`, `.so`, `.dylib`, `.lib`, `.a`, `.pdb`, and `.winmd` files anywhere. Symbol packages are not audited.
- NuGet metadata is the `.nuspec`, `[Content_Types].xml`, `_rels/`, `package/services/metadata/`, and `.signature.p7s`.
- Files are matched by bytes, not path. Converted line endings still match, but Git LFS, submodule, and filtered files do not.

List generated and other such files by their path in the package:

```json
{ "generated-files": ["build/Example.Widget.props", "contentFiles/any/any/*.g.cs"] }
```

Globs are case-sensitive, use `/`, let `**` span directories, and match decoded names, such as `content/a b.txt`. `["**"]` turns the audit off. A preflight does not pack, so run `npr prepare` to see what the audit finds.

## Callbacks

Run a command after a release succeeds or fails:

```json
{
  "success-command": ["dotnet", "run", "--project", "build/Notify", "--", "success"],
  "failure-command": ["dotnet", "run", "--project", "build/Notify", "--", "failure"]
}
```

| Variable | Success | Failure |
| --- | --- | --- |
| `NPR_STATUS` | `success` | `failure` |
| `NPR_RELEASE_VERSION` | The version. | The version, or empty if not yet known. |
| `NPR_NEXT_VERSION` | The next version, or empty. | The same. |
| `NPR_CHANNEL` | The channel, or empty. | The same. |
| `NPR_TAG` | The tag. | Not set. |
| `NPR_RELEASE_COMMIT` | The release commit. | Not set. |
| `NPR_VERIFICATION` | `verified`, `not-visible`, or `pending` when nothing was published. | Not set. |
| `NPR_ERROR` | Not set. | The error. |

- Commands run in the repository root, once per release. `npr prepare`, `npr preflight`, and dry runs run none.
- If the success command fails, the release is still complete, but npr exits with 1 without a JSON result. A rerun runs the callbacks again.
- If the failure command fails, npr reports it and keeps the release's error.
- A failure before the release starts runs no callback, such as an invalid `npr.json` or command line, a runner that does not start, a refused [`commit`](github-actions.md#release-an-earlier-commit) input, or a failed setup step in the workflow.

For C# code, use [hooks](hooks.md).
