using BenchmarkDotNet.Attributes;

namespace NuGetPackageRelease.Benchmarks;

/// <summary>
/// Dates the Next section of a changelog and adds the next one.
/// </summary>
[MemoryDiagnoser]
public class ChangelogBenchmarks
{
    private static readonly ReleaseVersion Version = ReleaseVersion.Parse("100.0.0");
    private static readonly ReleaseVersion NextVersion = ReleaseVersion.Parse("100.0.1");
    private string source = string.Empty;
    private string released = string.Empty;
    private Changelog changelog = null!;

    [Params(100, 1000, 5000)]
    public int Sections { get; set; }

    [Params(ChangelogFormat.Intridea, ChangelogFormat.KeepAChangelog)]
    public ChangelogFormat Format { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        source = Inputs.Changelog(Format, Sections);
        changelog = NuGetPackageRelease.Changelog.For(NuGetPackageRelease.Changelog.Detect(source));
        released = Release();
        Inputs.Expect(released.Contains(Format == ChangelogFormat.Intridea ? "## 100.0.0 (2026/12/07)" : "## [100.0.0] - 2026-12-07", StringComparison.Ordinal), "The changelog release did not date the section.");
        Inputs.Expect(Next().Contains(Format == ChangelogFormat.Intridea ? "## 100.0.1 (Next)" : "## [Unreleased]", StringComparison.Ordinal), "The changelog did not add the next section.");
    }

    [Benchmark]
    public string Release() => changelog.Release(source, Version, new DateOnly(2026, 12, 7)).Source;

    [Benchmark]
    public string Next() => changelog.Next(released, Version, NextVersion);
}
