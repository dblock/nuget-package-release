# Upgrading

## Upgrading to 0.3.0

0.3.0 renames public names to the ones shared with the [sibling release libraries](https://github.com/dblock/releases-as-code/blob/master/design/names.md). These are breaking changes. The old names are not accepted. A release does the same work as before.

Finish a release that has started before you upgrade. A rerun reads `npr.json` from the release commit, and 0.3.0 refuses a setting that it does not know. `npr verify` of an older release with an old setting in its `npr.json` checks the `destinations` of the current file instead.

### Workflows and `npr.json`

| Old | New |
| --- | --- |
| `NUGET_API_KEY` secret of the reusable workflow | `nuget-api-key` |
| `assets-command` | `package-command` |
| `content-audit-allow` | `generated-files` |

GitHub does not allow a hyphen in the name of a repository secret, so keep your secret and pass it under the new name. `secrets: inherit` no longer passes the key. npr then uses trusted publishing, which fails without `nuget-user` and `id-token: write`.

```yaml
name: Publish
on: workflow_dispatch

permissions:
  actions: read
  contents: write
  id-token: write

jobs:
  release:
    uses: dblock/nuget-package-release/.github/workflows/release.yml@v0.3.0
    with:
      tool-ref: v0.3.0
    secrets:
      nuget-api-key: ${{ secrets.NUGET_API_KEY }}
```

The `NUGET_API_KEY` environment variable keeps its name.

npr 0.3.0 no longer explains what replaced `github-release`. It reports an unknown setting. Use `"destinations": ["nuget"]` for `"github-release": false`, and remove `"github-release": true`.

### Library

| Old | New |
| --- | --- |
| `NprConfig` | `Configuration` |
| `NprConfig.AssetsCommand` | `Configuration.PackageCommand` |
| `NprConfig.ContentAuditAllow` | `Configuration.GeneratedFiles` |
| `ReleaseHooks` | `LifecycleHooks` |
| `ReleaseStepContext` | `ReleaseHookContext` |
| `ReleaseStep.Guard` | `ReleaseStep.Capture` |
| `ReleaseStep.Pack` | `ReleaseStep.Build` |
| `DownloadEntry` | `Download` |
| `VersionReference` | `Reference` |
| `ChannelSettings` | `Channel` |
| `ContainerSettings` | `ContainerTarget` |
| `ReleaseOptions.NuGet` | `ReleaseOptions.Publisher` |
| `ReleaseOptions.GitHub` | `ReleaseOptions.Host` |

`ContainerSettings` was never released.

### Testing Package

| Old | New |
| --- | --- |
| `SimulatedNuGetFeed` | `SimulatedRegistry` |
| `SimulatedGitHub` | `SimulatedReleaseHost` |
