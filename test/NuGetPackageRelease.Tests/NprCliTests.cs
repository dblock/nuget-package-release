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

    [Fact]
    public void RejectsUnknownArguments()
    {
        var (code, output, error) = Run("release", "--now");
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal($"Unknown arguments: release --now.\n{NprCli.Usage}\n", error);
    }

    [Fact]
    public void RunsAsAProcess()
    {
        var start = new ProcessStartInfo("dotnet", [typeof(NprCli).Assembly.Location, "--version"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        Assert.Equal(ExpectedVersion, output.Trim());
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
