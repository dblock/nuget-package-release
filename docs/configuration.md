# Configuration

## Version File

Keep the version in one `<Version>` element, in `Directory.Build.props` or in the only project file that sets one. Every package shares that version.

## Changelog

Keep a `CHANGELOG.md` with a `## 1.2.0 (Next)` or `## [Unreleased]` section, or no changelog at all. A release dates the section, uses it as the notes of the GitHub Release, and starts the next section. To use the notes that GitHub generates from merged pull requests instead, see [GitHub Release Notes](#github-release-notes).

## Settings

An optional `npr.json` in the repository root changes the defaults. For example, to run only unit tests, and to keep the version unchanged after a release:

```json
{ "validation": [["dotnet", "test", "test/Unit"]], "next-version": "disabled" }
```

| Setting | Default | Description |
| --- | --- | --- |
| `validation` | `[["dotnet", "test", "--configuration", "Release"]]` | Commands that run before any change, in order. |
| `pack` | `["dotnet", "pack", "--configuration", "Release"]` | The pack command. npr adds `--output`. |
| `version-file` | discovered | The MSBuild file that sets `<Version>`. |
| `changelog` | `CHANGELOG.md` | The changelog. A missing file is skipped, unless `changelog-format` or `placeholder` is set. `disabled` and `github-release-notes` never read it. |
| `changelog-format` | `automatic` | `automatic`, `intridea`, `keep-a-changelog`, `disabled`, or `github-release-notes`. See [GitHub Release Notes](#github-release-notes). |
| `placeholder` | `- Your contribution here.` | The line that starts a new Intridea section. |
| `timezone` | `UTC` | The IANA time zone of the release date. |
| `next-version` | `patch` | `patch`, `disabled`, or a version such as `2.0.0`. |
| `github-release` | `true` | Whether to create a GitHub Release. |
| `remote` | `origin` | The Git remote. |
| `default-branch` | discovered | The default branch, which releases run from unless `branches` is set. |
| `branches` | the default branch | The exact names of the branches that releases may run from. See [Maintenance Branches](#maintenance-branches). |
| `github-repository` | discovered | The GitHub repository as `owner/name`. |
| `verification-attempts` | `6` | How many times to look for the packages on nuget.org, from 1 to 60. |
| `verification-delay-seconds` | `5` | The seconds between looks, from 0 to 60. |
| `runner` | none | A command that runs npr with your own hooks. |
| `assets` | none | Globs of more files to attach to the GitHub Release. See [Release Assets](#release-assets). |
| `assets-command` | none | The command that builds the `assets`, after packing. |
| `artifact-check-command` | none | The command that checks the kept copies of the `assets`. |

`validation` runs your tests, and its commands may build. `pack` only creates the packages, which npr then installs in a temporary consumer before publishing. Unknown settings and wrong types are errors.

## GitHub Release Notes

To publish the release notes that GitHub generates from merged pull requests, instead of keeping a changelog, set `changelog-format`:

```json
{ "changelog-format": "github-release-notes" }
```

- npr never reads or changes the changelog file, and does not accept `placeholder`.
- The version still comes from the version file, and the next version from `next-version`.
- When npr prepares a release, it asks GitHub's [generated release notes](https://docs.github.com/en/repositories/releasing-projects-on-github/automatically-generated-release-notes) API once. The notes cover the pull requests merged since the highest stable `vX.Y.Z` tag in the history of the released branch, or follow GitHub's default without such a tag. npr reads the tags of the checkout, so fetch them first when you prepare a release on your machine. Labels and `.github/release.yml` in your repository shape them as usual.
- A GitHub error, or notes with no pull requests, stops the release before npr changes any file. GitHub always adds a `**Full Changelog**` link, so notes with only that link count as empty.
- npr keeps the notes in the message of the release tag. `npr release` after `npr prepare`, and a rerun after a failure, reuse those notes without asking GitHub again, even when pull requests or tags change. A tag prepared with another format is refused, rather than generating notes for it.
- Preparation needs a GitHub repository and a GitHub token, as the GitHub Release does, and `github-release` must stay `true`. The workflow and the action already pass the token.

## Release Assets

A release can attach files that your project builds, such as self-contained executables or archives, to the GitHub Release next to the packages:

```json
{
  "assets-command": ["dotnet", "publish", "src/Widget.Cli", "--configuration", "Release", "--runtime", "linux-x64", "--self-contained", "-p:PublishSingleFile=true", "--output", "artifacts/assets"],
  "artifact-check-command": ["dotnet", "run", "--project", "build/CheckAssets", "--", "{artifact-directory}", "{release-version}"],
  "assets": ["artifacts/assets/widget"]
}
```

- The three settings go together, and need `github-release`. Without them a release works as before.
- `assets-command` runs from the repository root on the release commit, after npr packs and checks the packages, and before the tag, the bundle, or any publication. It gets `NPR_RELEASE_VERSION`, `NPR_NEXT_VERSION`, `NPR_RELEASE_COMMIT`, and `SOURCE_DATE_EPOCH`, the time of the release commit, and `{release-version}` and `{release-commit}` in its arguments expand to the same values. It runs before the copies exist, so `{artifact-directory}` stays as it is.
- Each glob in `assets` is relative to the repository root and must match at least one regular file. `*` and `?` stay within a directory, `**` matches any number of directories, `[abc]` and `{a,b}` match one of their choices, and `[!abc]` matches any other character. `*` also matches names that start with `.`, so keep files such as `.gitkeep` out of the asset directory. npr never selects files in `.git`, does not walk into linked directories, and rejects symbolic links that a glob matches, two files with the same name, and a name that a package, the inventory, or `release.bundle` already has. GitHub renames release assets with other characters, so names may use only letters, digits, `.`, `_`, and `-`, and may not start or end with `.`.
- npr copies the files unchanged into `assets` in the artifact directory, with an inventory, `<id>-<version>.assets.json`, named after the first package ID in alphabetical order. The inventory lists the package ID, the version, the release commit, and each file's name, size, and SHA-256. It is attached to the GitHub Release too.
- `artifact-check-command` then checks those copies, not the originals. `{artifact-directory}` in its arguments, and `NPR_ASSET_DIRECTORY`, are the directory of the copies, and `{release-version}`, `{release-commit}`, `NPR_RELEASE_VERSION`, and `NPR_RELEASE_COMMIT` are the release identity, and `NPR_NEXT_VERSION` is set as for validation. npr checks the sizes and digests of the copies again after the check and before attaching them, and stops when they changed.
- Neither command may change the repository, so write the output to a directory that Git ignores, such as `artifacts/`. npr stops when `git status` changes.
- npr attaches the copies after the packages. A rerun reuses an attached asset with the same SHA-256, and stops without changing the release when one with the same name differs, because npr never replaces a release asset. A rerun builds the assets again, so make them reproducible, or delete a wrong asset on GitHub before running the release again.

## Maintenance Branches

By default a release runs only from the default branch. To release patch versions of an older line, list the branches that may release in `branches`:

```json
{ "branches": ["master", "1-2-stable"] }
```

- The names are exact, not patterns.
- The list replaces the default, so list the default branch to keep releasing from it.
- npr reads `npr.json` from the checked-out branch, so the setting must be on the maintenance branch itself.

A release from a listed branch other than the default branch stays on that branch. npr compares the checkout with that branch on the remote, and pushes the release commit, the tag, and the next development version to it. The default branch is not touched. The GitHub Release is created without becoming the latest release, so a patch to an older line never replaces the latest one. Mark it as latest on GitHub when the maintenance branch is the newest released line.

In GitHub Actions, start the workflow on the maintenance branch, for example with `gh workflow run publish.yml --ref 1-2-stable`. Add the branch to the deployment branches of the `release` environment, and let the workflow push to it, as for the default branch in the [first release](../README.md#first-release).
