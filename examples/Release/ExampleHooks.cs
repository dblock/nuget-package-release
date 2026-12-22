using System.Text.RegularExpressions;
using NuGetPackageRelease;

namespace Release;

/// <summary>
/// Hooks that customize a release of the Example.Widget packages.
/// </summary>
public static class ExampleHooks
{
    /// <summary>
    /// Updates the version in the install command of the README, so the release commit documents the version it releases.
    /// </summary>
    public static LifecycleHooks WithVersionPins(this LifecycleHooks hooks) => hooks.After(ReleaseStep.Prepare, context =>
    {
        var path = Path.Combine(context.Root, "README.md");
        var text = File.ReadAllText(path);
        File.WriteAllText(path, Regex.Replace(text, @"(Example\.Widget --version )\S+", $"${{1}}{context.Version}"));
    });

    /// <summary>
    /// Stops the release before it publishes anything when a library has no symbols package.
    /// </summary>
    public static LifecycleHooks WithPackageAudit(this LifecycleHooks hooks) => hooks.After(ReleaseStep.Build, context =>
    {
        var packed = context.Packages!;
        var missing = packed.Packages.Where(package => package.IsLibrary && !packed.Symbols.Any(symbols => symbols.Id == package.Id)).Select(package => package.Id).ToList();
        if (missing.Count > 0)
        {
            throw new ReleaseException($"Nothing was published, because {string.Join(", ", missing)} has no symbols package.");
        }
    });

    /// <summary>
    /// Tells the team when the release succeeds, after it is verified on nuget.org, or when it fails.
    /// </summary>
    public static LifecycleHooks WithNotices(this LifecycleHooks hooks, Action<string> notify) => hooks
        .OnSuccess(result => notify($"Released {string.Join(", ", result.Packages.Where(package => package.FileName.EndsWith(".nupkg", StringComparison.Ordinal)).Select(package => $"{package.Id} {result.Version}"))}."))
        .OnFailure(error => notify($"The release failed: {error.Message}"));
}
