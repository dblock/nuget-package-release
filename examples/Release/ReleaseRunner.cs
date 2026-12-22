using NuGetPackageRelease;

namespace Release;

/// <summary>
/// Runs npr with the example hooks, and tells the team when the release succeeds or fails.
/// </summary>
public static class ReleaseRunner
{
    public static int Run(string[] args, TextWriter output, TextWriter error, Action<string> notify, NprHost? host = null)
    {
        var hooks = new LifecycleHooks().WithVersionPins().WithPackageAudit().WithNotices(notify);
        return NprCli.Run(args, output, error, (host ?? new NprHost()) with { Hooks = hooks });
    }
}
