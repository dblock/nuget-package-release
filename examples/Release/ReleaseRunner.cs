using NuGetPackageRelease;

namespace Release;

/// <summary>
/// Runs npr with the example hooks, and tells the team when the release fails.
/// </summary>
public static class ReleaseRunner
{
    public static int Run(string[] args, TextWriter output, TextWriter error, Action<string> notify, NprHost? host = null)
    {
        using var captured = new StringWriter { NewLine = "\n" };
        var hooks = new ReleaseHooks().WithVersionPins().WithPackageAudit().WithSuccessNotice(notify);
        var code = NprCli.Run(args, output, new Tee(error, captured), (host ?? new NprHost()) with { Hooks = hooks });
        if (code != 0)
        {
            notify($"The release failed: {captured.ToString().Trim().Split('\n')[^1]}");
        }

        return code;
    }

    private sealed class Tee(TextWriter first, TextWriter second) : TextWriter
    {
        public override System.Text.Encoding Encoding => first.Encoding;

        public override void Write(char value)
        {
            first.Write(value);
            second.Write(value);
        }
    }
}
