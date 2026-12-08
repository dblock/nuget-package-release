using BenchmarkDotNet.Running;

// Without --job or --iterationCount, measures 10 iterations after 3 warmups, which keeps a full run to a few minutes.
// Runs in-process, so the benchmarks also work on runtimes newer than BenchmarkDotNet knows, such as .NET 11 with DOTNET_ROLL_FORWARD=Major.
List<string> arguments = [.. args];
if (!arguments.Contains("--inProcess"))
{
    arguments.Add("--inProcess");
}

if (!arguments.Contains("--job") && !arguments.Contains("--iterationCount"))
{
    arguments.AddRange(["--warmupCount", "3", "--iterationCount", "10"]);
}

var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run([.. arguments]);
var failed = summaries.SelectMany(summary => summary.Reports).Where(report => !report.Success).Select(report => report.BenchmarkCase.DisplayInfo).ToList();
if (summaries.Any(summary => summary.HasCriticalValidationErrors) || failed.Count > 0)
{
    Console.Error.WriteLine($"Benchmarks failed: {string.Join(", ", failed)}.");
    return 1;
}

return 0;
