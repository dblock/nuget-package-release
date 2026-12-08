using BenchmarkDotNet.Attributes;
using NuGetPackageRelease.Testing;

namespace NuGetPackageRelease.Benchmarks;

/// <summary>
/// Runs <c>npr verify</c> end to end against a local remote and a simulated nuget.org that serves every package.
/// </summary>
[MemoryDiagnoser]
public class VerifyBenchmarks
{
    private ReleaseTestProject project = null!;
    private string artifacts = string.Empty;

    [Params(1, 10, 50)]
    public int Packages { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        project = ReleaseTestProject.Create();
        project.Write("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <Version>1.0.1</Version>\n  </PropertyGroup>\n</Project>\n");
        project.Commit();
        project.Git("tag", "v1.0.0");
        project.Git("push", "origin", "v1.0.0");
        artifacts = System.IO.Path.Combine(project.Directory, "release");
        var packages = Directory.CreateDirectory(System.IO.Path.Combine(artifacts, "packages")).FullName;
        for (var package = 0; package < Packages; package++)
        {
            project.Feed.Publish(Inputs.Package(packages, $"Example.Widget{package}", "1.0.0", 200, Inputs.Seed + package));
        }

        var run = Verify();
        Inputs.Expect(run.ExitCode == 0 && run.Result?["verification"]?.GetValue<string>() == "verified", $"npr verify failed: {run.Error}");
    }

    [GlobalCleanup]
    public void Cleanup() => project.Dispose();

    [Benchmark]
    public ReleaseRun Verify() => project.Run("verify", "--release-version", "1.0.0", "--artifact-directory", artifacts);
}
