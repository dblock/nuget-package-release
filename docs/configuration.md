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
| `version-references` | none | Other files that hold the package version. See [Version References](#version-references). |
| `release-references` | none | Files that point at the latest release, such as an install command. See [Version References](#version-references). |
| `workflow` | `numeric` | `numeric` releases the version file, and `semantic` chooses the version from commit messages. See [Semantic Releases](#semantic-releases). |
| `channels` | none | Channels, such as `{"next": {}}`, that release a prerelease of every passing build. See [Prerelease Channels](#prerelease-channels). |
| `next-version` | `patch` | `patch`, `disabled`, or a version such as `2.0.0`. After a [prerelease](#prereleases), `patch` is the next prerelease. |
| `destinations` | `["nuget", "github"]` | Where a release goes. `["nuget"]` creates no GitHub Release, and `["github"]` is a [GitHub-only release](#releases-without-nuget). Add `container` to publish the `containers`. It replaces `github-release` of version 0.1.0: use `["nuget"]` for `"github-release": false`. |
| `git-user-name` | the GitHub Actions bot | The author name of release and version commits and tags. See [Git Identity](#git-identity). |
| `git-user-email` | the GitHub Actions bot | The author email of release and version commits and tags. |
| `remote` | `origin` | The Git remote. |
| `default-branch` | discovered | The default branch, which releases run from unless `branches` is set. |
| `branches` | the default branch | The exact names of the branches that releases may run from. See [Maintenance Branches](#maintenance-branches). |
| `github-repository` | discovered | The GitHub repository as `owner/name`. |
| `floating-tags` | none | `major` and `minor` tags that follow the latest release of their line. See [Floating Tags](#floating-tags). |
| `verification-attempts` | `6` | How many times to look for the packages on nuget.org, from 1 to 60. |
| `verification-delay-seconds` | `5` | The seconds between looks, from 0 to 60. |
| `runner` | none | A command that runs npr with your own hooks. |
| `success-command` | none | A command that runs after a release succeeds. See [Callbacks](#callbacks). |
| `failure-command` | none | A command that runs after a release fails. |
| `assets` | none | Globs of more files to attach to the GitHub Release. See [Release Assets](#release-assets). |
| `assets-command` | none | The command that builds the `assets`, after packing. |
| `artifact-check-command` | none | The command that checks the kept copies of the `assets`. |
| `containers` | none | Container images to push to registries. See [Container Images](#container-images). |
| `download` | none | Files to download before packing. See [Download Files Built Elsewhere](#download-files-built-elsewhere). |
| `content-audit-allow` | none | Globs of package paths that need not come from Git. See [Content Audit](#content-audit). |

`validation` runs your tests, and its commands may build. They must leave the checkout clean, because the release and development commits include every file. When they write files that Git does not ignore, such as `TestResults/`, the release stops before the release commit and names the lines to add to `.gitignore`. A rerun on a release commit checks the checkout too, so fix `.gitignore` before the first release. `pack` only creates the packages, which npr then installs in a temporary consumer before publishing. Unknown settings and wrong types are errors.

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
- Preparation needs a GitHub repository and a GitHub token, as the GitHub Release does, and `destinations` must include `github`. The workflow and the action already pass the token.

## Release Assets

A release can attach files that your project builds, such as self-contained executables or archives, to the GitHub Release next to the packages:

```json
{
  "assets-command": ["dotnet", "publish", "src/Widget.Cli", "--configuration", "Release", "--runtime", "linux-x64", "--self-contained", "-p:PublishSingleFile=true", "--output", "artifacts/assets"],
  "artifact-check-command": ["dotnet", "run", "--project", "build/CheckAssets", "--", "{artifact-directory}", "{release-version}"],
  "assets": ["artifacts/assets/widget"]
}
```

- The three settings go together, and need `github` in `destinations`. Without them a release works as before. With [`download`](#download-files-built-elsewhere), `assets-command` is optional, and `assets` can select the downloaded files as they are.
- `assets-command` runs from the repository root on the release commit, after npr packs and checks the packages, and before the tag, the bundle, or any publication. It gets `NPR_RELEASE_VERSION`, `NPR_NEXT_VERSION`, `NPR_RELEASE_COMMIT`, and `SOURCE_DATE_EPOCH`, the time of the release commit, and `{release-version}` and `{release-commit}` in its arguments expand to the same values. It runs before the copies exist, so `{artifact-directory}` stays as it is.
- Each glob in `assets` is relative to the repository root and must match at least one regular file. `*` and `?` stay within a directory, `**` matches any number of directories, `[abc]` and `{a,b}` match one of their choices, and `[!abc]` matches any other character. `*` also matches names that start with `.`, so keep files such as `.gitkeep` out of the asset directory. npr never selects files in `.git`, does not walk into linked directories, and rejects symbolic links that a glob matches, two files with the same name, and a name that a package, the inventory, or `release.bundle` already has. GitHub renames release assets with other characters, so names may use only letters, digits, `.`, `_`, and `-`, and may not start or end with `.`.
- npr copies the files unchanged into `assets` in the artifact directory, with an inventory, `<id>-<version>.assets.json`, named after the first package ID in alphabetical order. The inventory lists the package ID, the version, the release commit, and each file's name, size, and SHA-256. It is attached to the GitHub Release too.
- `artifact-check-command` then checks those copies, not the originals. `{artifact-directory}` in its arguments, and `NPR_ASSET_DIRECTORY`, are the directory of the copies, and `{release-version}`, `{release-commit}`, `NPR_RELEASE_VERSION`, and `NPR_RELEASE_COMMIT` are the release identity, and `NPR_NEXT_VERSION` is set as for validation. npr checks the sizes and digests of the copies again after the check and before attaching them, and stops when they changed.
- Neither command may change the repository, so write the output to a directory that Git ignores, such as `artifacts/`. npr stops when `git status` changes.
- npr attaches the copies after the packages. A rerun reuses an attached asset with the same SHA-256, and stops without changing the release when one with the same name differs, because npr never replaces a release asset. A rerun builds the assets again, so make them reproducible, or delete a wrong asset on GitHub before running the release again.

## Container Images

npr can push the container images that your build produces to registries, after it creates the GitHub Release. It talks to the registry itself, so the job needs no Docker or Podman. Save each image as a file and attach it as a [release asset](#release-assets). This example saves the images with `docker save`, from a script of your own, `build/images.sh`:

```json
{
  "destinations": ["nuget", "github", "container"],
  "assets-command": ["sh", "build/images.sh", "{release-version}"],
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
| `registry` | The registry host, such as `ghcr.io`, with a port if it needs one. npr uses HTTPS. |
| `repository` | The repository in the registry, such as `octocat/widget`, in lowercase. |
| `images` | Globs over the names of the release assets. Each matched file is one image, in the shape of `docker save` or an OCI layout archive with a `manifest.json`. |
| `auth` | `github-token`, the default, only for `ghcr.io`, or `variables`. |
| `username-variable`, `token-variable` | With `"auth": "variables"`, the environment variables that hold the login. |

`containers` and `container` in `destinations` go together. They need `github` in `destinations` and `assets`. A registry and repository pair may appear once.

`github-token` sends `GITHUB_ACTOR` and `GH_TOKEN` or `GITHUB_TOKEN` and works only when `registry` is `ghcr.io`, in any letter case and without a port. npr refuses the configuration otherwise, so that no other registry gets your GitHub token. Set `"auth": "variables"` for every other registry. npr sends a login only to the registry and to the HTTPS token service that the registry names, and ignores proxy settings for them. Without a login it asks the registry anonymously.

- Several image files make one multi-platform image, with one entry for each platform. Two images for the same platform are an error.
- A stable version gets the tags `1.2.3`, `1.2`, and `latest`. `1.2` and `latest` never move to an older version, so a patch of an older line leaves them.
- A version tag is never replaced. npr reuses it when it holds the same image, and stops when it holds another.
- A [prerelease](#prereleases) and a [channel](#prerelease-channels) build publish no image and take no tag. npr still reads their images.
- Before it creates the release tag, npr builds the images and reads the tags of each registry, so a taken version stops the release while nothing is published. `npr prepare` does this too, so it needs access to the registries. `npr preflight` reads the tags, but builds no images.
- Registries are published one at a time and independently. A failure names the failed ones. Run the release again, and npr pushes only what a registry lacks.
- A rerun builds the assets again. npr never replaces a release asset, so finishing a registry after a failure needs image files that are the same byte for byte.
- `npr verify` does not check registries.

Compressed layers are pushed as they are. npr compresses plain layers with gzip and refuses zstd layers. An image file, and each uncompressed layer in it, may be at most 2 GiB.

The first push to `ghcr.io` creates the package. If `ghcr.io` answers the first tag listing of a new package with 401 or 403 instead of an empty list, npr stops. Push any image to the repository once by hand, then run the release again.

## Download Files Built Elsewhere

A release can include files that npr does not build: binaries that other jobs built on Windows or macOS runners, assets of an earlier release, or a pinned file from the web. List them in `download`. npr downloads them after the release commit and before it packs, so the files can go into the packages or be selected by `assets`. Each entry names one source and an `into` directory:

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
| `artifact` | Every artifact of the current GitHub Actions run whose name matches, a name or a glob in which `*`, `?`, `[`, and `{` are glob characters. Each ZIP is extracted into `into`. The `npr-release-*` artifacts of npr never match. There must be at least one match, none expired or empty, and no two with the same name. |
| `release` and `asset` | Every uploaded asset of this repository's published release with that tag whose name matches `asset`, a name or a glob. There must be at least one match. |
| `url`, `sha256`, and `name` | One HTTPS file, saved as `name`, which defaults to the last segment of the path of the URL. The download fails unless its SHA-256 equals `sha256`. |

- Before validation, and again before downloading anything, npr checks that every `into` is a repository-relative directory outside `.git` that Git ignores, such as one under `artifacts/`, that does not pass through a file or a symbolic link, and that is empty or does not exist yet.
- Files land under `into` unchanged. Two downloads that write the same path fail instead of replacing each other, and a ZIP entry that is not a regular file or a directory, or that leaves its directory, is rejected. A download may be up to 1 GiB, and an artifact may expand to up to 1 GiB.
- Artifact and release downloads check the size and SHA-256 digest that GitHub lists, when it lists one. They use the GitHub token, `GH_TOKEN`, then `GITHUB_TOKEN`, then `gh auth token`. GitHub redirects downloads to signed storage, which npr asks without the token. A `url` download never sends credentials. npr follows at most five redirects, and only to HTTPS.
- Artifact downloads work only in a GitHub Actions run, and need the `actions: read` permission. npr reports a missing run only when an `artifact` entry needs it. See [Release Files Built by Other Jobs](github-actions.md#release-files-built-by-other-jobs).
- Every run downloads again, because npr keeps nothing from an earlier run. Once a release published anything, re-run only the failed release job, since rebuilt artifacts may differ from what nuget.org or the GitHub Release already has, and npr then stops. A failed download leaves files, so remove the `into` directories before you run again in the same checkout. `npr release` after `npr prepare` in the same checkout needs that too.

To pack downloaded files, add them to a project as items with `Pack="true"`. For example, to ship native libraries in the runtime folder that NuGet picks for each platform:

```xml
<ItemGroup>
  <None Include="../artifacts/native/win-x64/*.dll" Pack="true" PackagePath="runtimes/win-x64/native/" />
  <None Include="../artifacts/native/osx-arm64/*.dylib" Pack="true" PackagePath="runtimes/osx-arm64/native/" />
</ItemGroup>
```

The consumer check then installs the packages with those files. The [content audit](#content-audit) accepts downloaded files, so they need no other setting.

## Content Audit

After packing, npr checks that each package has only what you meant to ship. Every file of a `.nupkg` that is neither build output nor NuGet metadata must have the bytes of a file in Git at the release commit, or of a downloaded file. Build output is everything under `lib/`, `ref/`, `runtimes/`, `analyzers/`, `tools/`, and `tasks/`, and compiled files anywhere, such as `.dll`, `.exe`, `.so`, `.dylib`, `.lib`, `.a`, `.pdb`, and `.winmd`. NuGet metadata is the `.nuspec`, `[Content_Types].xml`, `_rels/`, `package/services/metadata/`, and the `.signature.p7s` of nuget.org. Symbol packages hold only build output, so npr does not audit them.

The audit catches a README, an icon, a license, or a `build/` file that is not committed, or that a build changed. A package does not record where its files came from, so npr matches them by bytes, not by path: a file passes when any file in Git has the same bytes. A text file whose line endings Git converted on checkout still matches. A file whose bytes Git changes on checkout in other ways does not match, such as a Git LFS file, a file from a submodule, or a file with a clean or smudge filter. When a package has such a file, or a file that the build generates, list its path in the package in `content-audit-allow`:

```json
{ "content-audit-allow": ["build/Example.Widget.props", "contentFiles/any/any/*.g.cs"] }
```

The globs match paths inside the package, with forward slashes, decoded and case-sensitive, so `content/a b.txt` and not `content/a%20b.txt`. `**` matches any number of directories, so `["**"]` turns the audit off. A preflight does not pack, so run `npr prepare` locally to see what the audit finds before a release.

## Callbacks

`success-command` and `failure-command` run once, in the repository root, after `npr release` succeeds or fails, for example to notify a team. `npr prepare`, `npr preflight`, and a workflow [dry run](github-actions.md#dry-run) run neither. A release in [two phases](command-line.md), as the action runs it, runs the failure command when the prepare phase fails, or when the publish phase fails, also because the upload between them failed. It runs the success command once after the publish phase.

```json
{
  "success-command": ["dotnet", "run", "--project", "build/Notify", "--", "success"],
  "failure-command": ["dotnet", "run", "--project", "build/Notify", "--", "failure"]
}
```

| Variable | Success | Failure |
| --- | --- | --- |
| `NPR_STATUS` | `success` | `failure` |
| `NPR_RELEASE_VERSION` | The released version. | The version, or empty when the release failed before it was known. |
| `NPR_NEXT_VERSION` | The next development version, or empty. | The same. |
| `NPR_CHANNEL` | The [channel](#prerelease-channels) of a channel prerelease, or empty. | The same. |
| `NPR_TAG` | The tag. | Not set. |
| `NPR_RELEASE_COMMIT` | The release commit. | Not set. |
| `NPR_VERIFICATION` | `verified` or `not-visible`, or `pending` for a release or channel prerelease that publishes nothing to nuget.org. | Not set. |
| `NPR_ERROR` | Not set. | The error of the release. |

The success command runs after the last step, when the release is complete. When it fails, npr reports that the release succeeded but the command failed, and exits with 1 without a JSON result. A rerun then reconciles the release and runs the callbacks again. When the failure command fails, npr reports it, keeps the error of the release, and exits with 1.

The callbacks cover the release steps. A failure before the first step runs no callback, such as an invalid `npr.json` or command line, a runner that does not start, a GitHub setup that fails, or a workflow step before npr, such as setting up .NET. To run C# code instead, use the `OnSuccess` and `OnFailure` [hooks](hooks.md).

## Version References

The version file sets the version of every package. Other files that hold a version, such as a constant in the code or an install command in the README, can follow it:

```json
{
  "version-references": [{ "file": "src/Widget/Constants.cs", "pattern": "const string Version = \"([^\"]+)\"" }],
  "release-references": [{ "file": "README.md", "pattern": "Example\\.Widget --version (\\d+\\.\\d+\\.\\d+)" }]
}
```

A reference is a file and a .NET regular expression with exactly one capture group. The release replaces the group with the version in every match. Each line is matched on its own, without its line break, so `^` and `$` anchor a line. A file keeps its line endings, its encoding, and its byte order mark.

- `version-references` hold the version of the package itself. The release commit sets them to the release version, and the development commit to the next version.
- `release-references` point at the latest release. The release commit sets them to the release version, and the development commit leaves them.

A missing file, a pattern that matches nothing, or a match where the group does not capture stops the release before it changes anything, so a renamed file or a reworded line cannot go unnoticed. A preflight checks them too. Patterns are JSON strings, so write each backslash twice. Make the group match only the version, since `([0-9.]+)` also takes a period that ends a sentence. Each match has a one-second timeout.

## Semantic Releases

By default a release publishes the version in the version file. A semantic release chooses it from [Conventional Commits](https://www.conventionalcommits.org/) instead:

```json
{ "workflow": "semantic" }
```

| Commit | Version Change |
| --- | --- |
| `fix: correct the widget` | Patch |
| `perf: draw faster` or `revert: undo the widget` | Patch |
| `feat: add a widget` | Minor |
| `feat!: change the widget format`, or a `BREAKING CHANGE:` or `BREAKING-CHANGE:` line | Major, also from `0.x` |
| Only other commits, such as `docs:` or `chore:` | None. The release stops before it changes anything. |

- npr reads the full messages of the commits since the highest stable `vX.Y.Z` tag that HEAD contains, including merge commits. Types are lowercase, and a breaking change line counts anywhere after the first line.
- A commit and its revert, as `git revert` writes it, cancel each other. A revert of an older commit is a fix, unless its type makes it more.
- Without a release tag, the first release is the version in the version file, as in a numeric release. Tag the last published version before switching an existing project.
- A rerun on a release commit keeps its version.
- A version passed with `--release-version`, or the `version` input in GitHub Actions, replaces the choice, and must be greater than the last release.
- The next development version and the changelog work as in a numeric release, so keep a `## X.Y.Z (Next)` or `## [Unreleased]` section. The chosen version may be higher than its heading. With an explicit `next-version`, it may also be lower, which an Intridea changelog rejects, so keep `patch`.
- The clone must have full history, and a shallow clone stops the release. The reusable workflow checks out with `fetch-depth: 0`.
- `branches` is not supported, because a maintenance branch could choose a version that belongs to a newer line.

## Prereleases

A version with a SemVer prerelease, such as `1.2.0-rc.1` or `1.2.0-beta`, releases a prerelease. Set it in the version file, or pass it with `--release-version` or the `version` input. Use lowercase identifiers, since nuget.org compares versions without case, and npr compares them as SemVer does, with case.

- nuget.org lists the packages as prereleases, so clients install them only when asked to, for example with `--prerelease` or an exact version.
- The GitHub Release is marked as a prerelease and never becomes the latest release.
- The tag is `v1.2.0-rc.1`, and the changelog gets its own `## 1.2.0-rc.1 (2026/12/07)` or `## [1.2.0-rc.1] - 2026-12-07` section. An Intridea `## 1.2.0 (Next)` section works too, and becomes the `1.2.0-rc.1` section.
- The next development version is the next prerelease: `1.2.0-rc.2` after `1.2.0-rc.1`, and `1.2.0-beta.1` after `1.2.0-beta`. Its `(Next)` section follows the released one.
- To release the final version, set the version file to `1.2.0` and rename the `## 1.2.0-rc.2 (Next)` heading to `## 1.2.0 (Next)`. A release of `1.2.0` dates whatever `(Next)` heading is pending, so the rename is only for readers until then.
- The highest stable `vX.Y.Z` tag stays the base for [GitHub Release Notes](#github-release-notes), so the notes of a prerelease cover everything since the last stable release.
- The [semantic workflow](#semantic-releases) releases only stable versions. It fails when the version file or the given version is a prerelease, and `npr.json` may not set a prerelease `next-version` with it.

## Prerelease Channels

A channel releases a prerelease from each passing CI build of the default branch, through the same reusable workflow as a release. Declare it in `channels`, by a name of lowercase letters, digits, and hyphens that starts with a letter and is not `major`, `minor`, or `patch`:

```json
{ "channels": { "next": {} } }
```

The declaration alone changes nothing. A run releases a channel prerelease when its version is the name of the channel, with `--release-version next` or `version: next` in the workflow. An undeclared name fails and lists the declared channels.

- The version is the next stable version, followed by the channel and a build number, such as `1.2.0-next.14`. The tag is `v1.2.0-next.14`.
- The next stable version is the version file. In the [semantic workflow](#semantic-releases), it is the version that the commits since the last release choose, or the next patch version when no commit is a feature or a fix.
- The number is one more than the highest `v1.2.0-next.N` tag on the remote, starting at 1. Tags of other channels, manual prereleases, and stable tags do not count.
- The version file must hold a stable version that is not released yet, since `1.2.0-next.1` sorts before `1.2.0`.
- npr builds the checked-out commit, which must be on the default branch, or on a listed [maintenance branch](#maintenance-branches) when that branch is checked out. A detached HEAD, as when the workflow checks out the commit that CI tested, must be on the default branch. A commit older than the newest build of the channel is refused, so a higher version always means newer code.
- npr detaches HEAD, sets the version file and the [version references](#version-references) to the channel version, commits, and tags that commit. It pushes only the tag, so nothing is committed to a branch. The changelog and the release references stay unchanged.
- With `github`, the GitHub Release is a prerelease that never becomes the latest. It has the packages and the [release assets](#release-assets).
- GitHub generates the notes from the previous tag of the channel, or the last stable tag when that is higher, also when no pull request was merged. A remote that is not on GitHub, or a top-level `destinations` without `github`, gets notes that list the commits since the last stable tag. The notes are kept in the tag.
- With `nuget`, npr publishes the packages to nuget.org as prereleases, and verifies them, as for a release. nuget.org shows them only to users who ask for prereleases. Without `nuget`, the publish and verify steps do not run, so neither do their hooks. The packages then have the outcome `skipped`, and verification stays `pending`. The next step never runs.
- [Callbacks](#callbacks) and hooks run as for a release, with the channel in `NPR_CHANNEL`.
- Each build gets a new tag, and npr never moves one. Only `keep` deletes tags, of older builds. When another run pushes the same tag first, the release fails and asks to run again. A channel pushes its tag before it publishes to nuget.org, because the tag reserves the number. A version on nuget.org then always has its tag. When publishing fails, the tag stays, and a channel with `github` has no GitHub Release yet. The next build takes the next number, and a rerun of the failed build finishes its version. A version that nuget.org rejects for good keeps its tag without packages.
- A rerun of a build whose tag is already on the remote finds that tag, because its release commit was built from the same commit. It reconciles the release like a rerun of a release: it reuses matching assets and never replaces a differing release asset.

Each channel has these settings:

| Channel setting | Default | Description |
| --- | --- | --- |
| `destinations` | `["github"]` | Where each build goes: `github` for a GitHub prerelease, and `nuget` to publish the packages to nuget.org. |
| `keep` | all | How many builds of the channel to keep on GitHub, from 1 to 1000. It needs `github`. |

```json
{ "channels": { "next": { "destinations": ["github", "nuget"], "keep": 10 } } }
```

With `keep`, each build prunes older builds of the channel after it succeeds, after the success callbacks:

- It ranks the builds by the tags on the remote that are exactly builds of the channel, such as `v1.2.0-next.3`, and keeps the highest versions and the current build. Releases, release candidates, other channels, and releases without a tag stay.
- For each older build, from the highest down, it deletes the GitHub Release when it is a prerelease, then the tag. A published release that is not a prerelease keeps its tag. A draft stays, but its tag goes.
- It looks at 20 older builds per run at most. Later builds prune the rest, since the pruned tags are gone.
- A channel with `nuget` keeps the tags, because the packages on nuget.org point at the tagged commits. It only ever looks at the 20 highest older builds, so when `keep` is added to a channel with more builds, delete the older prereleases by hand.
- When a deletion fails, npr reports that the release succeeded but pruning failed, and exits with 1. The next build prunes again.
- It needs a GitHub repository and `github` in the top-level `destinations`, and otherwise npr skips it and says so. A preflight checks that no tag ruleset restricts deleting the tags.
- Retention cleans only GitHub. Packages on nuget.org stay.

Only a channel with `github` needs `github` in the top-level `destinations`. A channel without `github` still builds and checks the release assets, but attaches them nowhere.

For example, this workflow releases a `next` prerelease after each successful run of the `Test` workflow for a push to the default branch. The reusable workflow checks out the commit that the `Test` run tested, not the newest commit.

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
    if: github.event.workflow_run.conclusion == 'success' && github.event.workflow_run.event == 'push'
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.2.0
    with:
      tool-ref: v0.2.0
      version: next
```

The concurrency group runs one build at a time. GitHub keeps only the newest pending run of a group and cancels older pending ones, so a burst of pushes may skip builds in between, and the next build includes their commits.

The release job runs in the `release` environment, so its deployment branches must include the default branch, as for a release. Required reviewers of that environment would hold every build. The token needs `contents: write` to push the tag and create the GitHub Release, and `actions: read` to download the release artifact again before publishing. A channel with `nuget` also needs `id-token: write` and `nuget-user` for [trusted publishing](github-actions.md#inputs), or the `NUGET_API_KEY` secret.

nuget.org keeps every version. An unlisted version is only hidden from search, so a channel with `nuget` adds a version for every build, which never goes away, also with `keep`.

### Using Prerelease Builds

When the channel publishes to nuget.org, add the newest build of the next version with a floating version. `--prerelease` takes the newest prerelease of any kind, which may be a release candidate or a build of another channel. Tools install the same way.

```sh
dotnet add package Example.Widget --version '1.2.0-next.*'
dotnet add package Example.Widget --prerelease
dotnet tool install --global Example.Widget.Tool --prerelease
```

Otherwise, each channel build is a GitHub prerelease with the packages attached. GitHub's latest release, `/releases/latest`, skips prereleases. Find the newest build of the channel with `gh`, download its packages into a folder, and add that folder as a package source:

```sh
tag=$(gh release list --repo example/widget --json tagName --jq '[.[] | select(.tagName | test("-next\\.[0-9]+$"))][0].tagName')
gh release download "$tag" --repo example/widget --pattern '*.nupkg' --dir packages
dotnet nuget add source "$PWD/packages" --name widget-next
dotnet add package Example.Widget --version "${tag#v}"
```

## Git Identity

In GitHub Actions, npr commits and tags as `github-actions[bot]`, and elsewhere as Git is configured. Set another identity, such as the account of a release bot.

```json
{ "git-user-name": "Release Bot", "git-user-email": "release@example.com" }
```

The `git-user-name` and `git-user-email` inputs of the workflow and the action win over `npr.json`, and the `NPR_GIT_USER_NAME` and `NPR_GIT_USER_EMAIL` variables do the same for the command line. A value must not be empty or have line breaks. The identity names the author and committer. As with any Git command, the `GIT_AUTHOR_*` and `GIT_COMMITTER_*` variables of the runner, and the `author.*` and `committer.*` settings of Git, still win over it. It signs nothing, and pushing still uses the workflow's token.

## Releases Without NuGet

Leave `nuget` out of `destinations` to distribute the packages only as assets of the GitHub Release.

```json
{ "destinations": ["github"] }
```

The release validates, builds, commits, tags, pushes, and creates the GitHub Release with the packages, as any release does. It publishes and verifies nothing on nuget.org, so it needs no `nuget-user`, API key, or `id-token: write`. Its packages have the outcome `skipped`, and its `verification` is `pending`. The remote must be on GitHub, or the release stops before it changes anything.

The GitHub Release is then the only copy of each package, and every build differs in bytes. A rerun keeps an attached package with the same contents, and stops at one with other contents rather than replace it.

## Floating Tags

Set `floating-tags` to move `vX` and `vX.Y` tags to each release, so users can reference, for example, `owner/widget@v1`. It is off by default.

```json
{ "floating-tags": ["major", "minor"] }
```

`major` moves `vX`, and `minor` moves `vX.Y`. A release of 1.2.3 moves `v1` and `v1.2` to its release commit. They are lightweight tags.

- They move after nuget.org and the GitHub Release, and before the next development version.
- A tag never moves back. A patch of an older line, such as 1.1.5 after 1.2.0, moves `v1.1` and leaves `v1` at 1.2.0.
- That holds for a tag that exists. A missing tag is created at the release, even when a later release of its line exists, so after you enable the setting or delete a tag, release the latest version of the line.
- Prereleases and [prerelease channels](#prerelease-channels) move no tag.
- npr moves a tag only from a commit that has a release tag of the same line, such as `v1.0.0` for `v1`. Otherwise the release fails, so check the tag, then delete or move it, and run the release again.
- The push is atomic, and fails when a tag changed after npr read it.
- `npr verify` checks each tag that the `npr.json` of the release commit names. The tag must point at that release or a later one of its line.

A tag ruleset that restricts creating or updating tags also blocks these. Let the workflow create and move `vX` and `vX.Y`. [`npr preflight`](command-line.md) checks this.

## Maintenance Branches

By default a release runs only from the default branch. To release patch versions of an older line, list the branches that may release in `branches`:

```json
{ "branches": ["master", "1-2-stable"] }
```

- The names are exact, not patterns.
- The list replaces the default, so list the default branch to keep releasing from it.
- npr reads `npr.json` from the checked-out branch, so the setting must be on the maintenance branch itself.

A release from a listed branch other than the default branch stays on that branch. npr compares the checkout with that branch on the remote, and pushes the release commit, the tag, and the next development version to it. The default branch is not touched. The GitHub Release is created without becoming the latest release, so a patch to an older line never replaces the latest one. Mark it as latest on GitHub when the maintenance branch is the newest released line.

In GitHub Actions, start the workflow on the maintenance branch, for example with `gh workflow run publish.yml --ref 1-2-stable`. Add the branch to the deployment branches of the `release` environment, and let the workflow push to it, as for the default branch in [Enable Trusted Publishing](../README.md#3-enable-trusted-publishing).
