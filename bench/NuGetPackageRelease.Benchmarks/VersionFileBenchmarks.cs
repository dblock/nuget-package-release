using BenchmarkDotNet.Attributes;

namespace NuGetPackageRelease.Benchmarks;

/// <summary>
/// Finds the single version declaration in a repository with many projects.
/// </summary>
[MemoryDiagnoser]
public class VersionFileBenchmarks
{
    private DirectoryInfo root = null!;

    [Params(100, 1000, 5000)]
    public int Projects { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        root = Directory.CreateTempSubdirectory("npr-bench-");
        Inputs.Repository(root.FullName, Projects);
        Inputs.Expect(Find().Version.ToString() == "1.0.0", "The version file did not have version 1.0.0.");
    }

    [GlobalCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [Benchmark]
    public VersionFile Find() => VersionFile.Find(root.FullName);
}
