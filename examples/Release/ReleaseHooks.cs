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
    public static ReleaseHooks WithVersionPins(this ReleaseHooks hooks) => hooks.After(ReleaseStep.Prepare, context =>
    {
        var path = Path.Combine(context.Root, "README.md");
        var text = File.ReadAllText(path);
        File.WriteAllText(path, Regex.Replace(text, @"(Example\.Widget --version )\S+", $"${{1}}{context.Version}"));
    });

    /// <summary>
    /// Stops the release before it publishes anything when a library has no symbols package.
    /// </summary>
    public static ReleaseHooks WithPackageAudit(this ReleaseHooks hooks) => hooks.After(ReleaseStep.Pack, context =>
    {
        var packed = context.Packages!;
        var missing = packed.Packages.Where(package => package.IsLibrary && !packed.Symbols.Any(symbols => symbols.Id == package.Id)).Select(package => package.Id).ToList();
        if (missing.Count > 0)
        {
            throw new ReleaseException($"Nothing was published, because {string.Join(", ", missing)} has no symbols package.");
        }
    });

    /// <summary>
    /// Tells the team when the release is verified on nuget.org.
    /// </summary>
    public static ReleaseHooks WithSuccessNotice(this ReleaseHooks hooks, Action<string> notify) => hooks.After(ReleaseStep.Verify, context =>
        notify($"Released {string.Join(", ", context.Packages!.Packages.Select(package => $"{package.Id} {package.Version}"))}."));
}
