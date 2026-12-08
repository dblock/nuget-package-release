using System.Reflection;

namespace NuGetPackageRelease;

/// <summary>
/// The npr command line.
/// </summary>
public static class NprCli
{
    /// <summary>
    /// The usage text.
    /// </summary>
    public const string Usage = "Usage: npr [--help | --version].";

    /// <summary>
    /// Runs npr with the given arguments and returns the process exit code.
    /// </summary>
    /// <param name="args">The command line arguments.</param>
    /// <param name="output">Where normal output is written.</param>
    /// <param name="error">Where errors are written.</param>
    /// <returns>Zero on success, and 1 on a usage error.</returns>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        switch (args)
        {
            case ["--version"]:
                output.WriteLine(Version);
                return 0;
            case [] or ["--help"]:
                output.WriteLine(Usage);
                return 0;
            default:
                error.WriteLine($"Unknown arguments: {string.Join(' ', args)}.");
                error.WriteLine(Usage);
                return 1;
        }
    }

    /// <summary>
    /// The informational version of npr, without source revision metadata.
    /// </summary>
    public static string Version
    {
        get
        {
            var version = typeof(NprCli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            var metadata = version.IndexOf('+', StringComparison.Ordinal);
            return metadata < 0 ? version : version[..metadata];
        }
    }
}
