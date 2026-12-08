using BenchmarkDotNet.Attributes;

namespace NuGetPackageRelease.Benchmarks;

/// <summary>
/// Reads a package's metadata and computes its content digest.
/// </summary>
[MemoryDiagnoser]
public class PackageFileBenchmarks
{
    private DirectoryInfo directory = null!;
    private string path = string.Empty;

    [Params(100, 1000, 5000)]
    public int Entries { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        directory = Directory.CreateTempSubdirectory("npr-bench-");
        path = Inputs.Package(directory.FullName, "Example.Widget", "1.0.0", Entries);
        var package = Read();
        Inputs.Expect(package.Id == "Example.Widget" && package.ContentDigest.Length > 0, "The package did not read as Example.Widget.");
    }

    [GlobalCleanup]
    public void Cleanup() => directory.Delete(recursive: true);

    [Benchmark]
    public PackageFile Read() => PackageFile.Read(path);
}
