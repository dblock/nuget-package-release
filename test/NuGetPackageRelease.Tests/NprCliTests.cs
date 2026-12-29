using System.Diagnostics;
using System.Xml.Linq;

namespace NuGetPackageRelease.Tests;

public class NprCliTests
{
    private static readonly string ExpectedVersion = XDocument.Load(Path.Combine(RepositoryRoot(), "Directory.Build.props")).Descendants("Version").Single().Value;

    [Fact]
    public void PrintsTheVersion()
    {
        var (code, output, error) = Run("--version");
        Assert.Equal(0, code);
        Assert.Equal($"{ExpectedVersion}\n", output);
        Assert.Empty(error);
    }

    [Theory]
    [InlineData]
    [InlineData("--help")]
    public void PrintsUsage(params string[] args)
    {
        var (code, output, error) = Run(args);
        Assert.Equal(0, code);
        Assert.Equal($"{NprCli.Usage}\n", output);
        Assert.Empty(error);
    }

    [Theory]
    [InlineData("Unknown command: publish.", "publish")]
    [InlineData("Unknown option: --now.", "release", "--now")]
    [InlineData("--root needs a value.", "prepare", "--root")]
    [InlineData("--config is given more than once.", "release", "--config", "a.json", "--config", "b.json")]
    [InlineData("verify needs --release-version and --artifact-directory.", "verify", "--release-version", "1.2.3")]
    [InlineData("verify needs --release-version and --artifact-directory.", "verify", "--artifact-directory", "artifacts")]
    [InlineData("\"1.2\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1. Or name a channel of npr.json, such as next.", "release", "--release-version", "1.2")]
    [InlineData("Only release takes --phase.", "prepare", "--phase", "prepare")]
    [InlineData("--phase must be preflight, prepare, or publish, not tag.", "release", "--phase", "tag")]
    [InlineData("release --phase publish needs the --artifact-directory of the prepare phase, and takes no --release-version other than a channel or a build of one.", "release", "--phase", "publish")]
    [InlineData("release --phase publish needs the --artifact-directory of the prepare phase, and takes no --release-version other than a channel or a build of one.", "release", "--phase", "publish", "--artifact-directory", "a", "--release-version", "1.2.3")]
    [InlineData("Only release --phase publish takes --artifact-id.", "release", "--artifact-id", "1")]
    [InlineData("Only release --phase publish takes --artifact-id.", "release", "--phase", "prepare", "--artifact-id", "1")]
    [InlineData("--artifact-id must be a positive number, not -1.", "release", "--phase", "publish", "--artifact-directory", "a", "--artifact-id", "-1")]
    [InlineData("--artifact-id must be a positive number, not 0.", "release", "--phase", "publish", "--artifact-directory", "a", "--artifact-id", "0")]
    [InlineData("\"Next\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1. Or name a channel of npr.json, such as next.", "release", "--release-version", "Next")]
    [InlineData("\"patch\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1. Or name a channel of npr.json, such as next.", "preflight", "--release-version", "patch")]
    [InlineData("\"next\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1.", "verify", "--release-version", "next", "--artifact-directory", "a")]
    public void RejectsInvalidArguments(string message, params string[] args)
    {
        var (code, output, error) = Run(args);
        Assert.Equal(NprCli.UsageError, code);
        Assert.Empty(output);
        Assert.Equal($"{message}\n{NprCli.Usage}\n", error);
    }

    [Fact]
    public void PrintsUsageForACommand()
    {
        var (code, output, error) = Run("release", "--root", ".", "--help");
        Assert.Equal(0, code);
        Assert.Equal($"{NprCli.Usage}\n", output);
        Assert.Empty(error);
    }

    [Fact]
    public void RequiresArguments()
    {
        using var writer = new StringWriter();
        Assert.Throws<ArgumentNullException>(() => NprCli.Run(null!, writer, writer));
        Assert.Throws<ArgumentNullException>(() => NprCli.Run([], null!, writer));
        Assert.Throws<ArgumentNullException>(() => NprCli.Run([], writer, null!));
        Assert.Throws<ArgumentNullException>(() => NprCli.Run([], writer, writer, null!));
    }

    [Fact]
    public void RunsAsAProcess()
    {
        var (code, output, error) = Process("--version");
        Assert.Equal(0, code);
        Assert.Equal(ExpectedVersion, output.Trim());
        Assert.Empty(error);
    }

    [Fact]
    public void ExitsWithAUsageErrorAsAProcess()
    {
        var (code, output, error) = Process("publish");
        Assert.Equal(NprCli.UsageError, code);
        Assert.Empty(output);
        Assert.StartsWith("Unknown command: publish.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ExitsWithAnErrorAsAProcess()
    {
        using var directory = new TemporaryDirectory();
        var (code, output, error) = Process("prepare", "--root", directory.Path, "--artifact-directory", Path.Combine(directory.Path, "..", Path.GetFileName(directory.Path) + "-artifacts"));
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.NotEmpty(error);
    }

    private static (int Code, string Output, string Error) Process(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "npr.dll"), .. args])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }

    private static (int Code, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        var code = NprCli.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "NuGetPackageRelease.slnx")))
        {
            directory = directory.Parent!;
        }

        return directory.FullName;
    }
}
