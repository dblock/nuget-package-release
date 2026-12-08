# Limitations

- Versions are stable `MAJOR.MINOR.PATCH` only, and every package shares one version.
- npr publishes to nuget.org only, and does not sign packages.
- A trusted publishing policy lists the packages it covers, so add the ID of every package, or a glob pattern such as `Example.*`, to the policy before its first release. nuget.org accepts IDs that do not exist yet.
- nuget.org matches a policy against the workflow that runs the publishing. When you call the reusable `release.yml`, the policy's workflow file is `release.yml`. When you use the action in your own job, it is that job's workflow file.
- nuget.org validates new packages before it serves them, so the verification at the end of a release can report them as not visible for several minutes. Run `npr verify` later to check.
