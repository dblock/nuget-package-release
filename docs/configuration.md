# Configuration

## Version File

Keep the version in one `<Version>` element, in `Directory.Build.props` or in the only project file that sets one. Every package shares that version.

## Changelog

Keep a `CHANGELOG.md` with a `## 1.2.0 (Next)` or `## [Unreleased]` section, or no changelog at all. A release dates the section, uses it as the notes of the GitHub Release, and starts the next section.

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
| `changelog` | `CHANGELOG.md` | The changelog. A missing file is skipped, unless `changelog-format` or `placeholder` is set. |
| `changelog-format` | `automatic` | `automatic`, `intridea`, `keep-a-changelog`, or `disabled`. |
| `placeholder` | `- Your contribution here.` | The line that starts a new Intridea section. |
| `timezone` | `UTC` | The IANA time zone of the release date. |
| `next-version` | `patch` | `patch`, `disabled`, or a version such as `2.0.0`. |
| `github-release` | `true` | Whether to create a GitHub Release. |
| `remote` | `origin` | The Git remote. |
| `default-branch` | discovered | The branch to release from. |
| `github-repository` | discovered | The GitHub repository as `owner/name`. |
| `verification-attempts` | `6` | How many times to look for the packages on nuget.org, from 1 to 60. |
| `verification-delay-seconds` | `5` | The seconds between looks, from 0 to 60. |
| `runner` | none | A command that runs npr with your own hooks. |

`validation` runs your tests, and its commands may build. `pack` only creates the packages, which npr then installs in a temporary consumer before publishing. Unknown settings and wrong types are errors.
