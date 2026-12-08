# Limitations

- Versions are stable `MAJOR.MINOR.PATCH` only, and every package shares one version.
- npr publishes to nuget.org only, and does not sign packages.
- A trusted publishing policy covers package IDs that already exist on nuget.org. For the first push of a new package ID, set a `NUGET_API_KEY` secret in the `release` environment, and remove it afterwards.
- The nuget.org documentation does not say whether a policy matches the calling workflow file or the reusable `release.yml`. If nuget.org rejects the token, use the action in your own job instead.
