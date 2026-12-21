# Limitations

- Versions are `MAJOR.MINOR.PATCH`, with an optional SemVer [prerelease](configuration.md#prereleases) but without build metadata, and every package shares one version. The semantic workflow releases only stable versions.
- npr publishes packages to nuget.org only, and does not sign them or container images. It pushes [container images](configuration.md#container-images) from image files, but does not build them, and `npr verify` does not check registries.
- A trusted publishing policy lists the packages it covers, so add the ID of every package, or a glob pattern such as `Example.*`, to the policy before its first release. nuget.org accepts IDs that do not exist yet.
- nuget.org matches a policy against the workflow that runs the publishing. When you call the reusable `release.yml`, the policy's workflow file is `release.yml`. When you use the action in your own job, it is that job's workflow file.
- nuget.org validates new packages before it serves them, so the verification at the end of a release can report them as not visible for several minutes. Run `npr verify` later to check.
