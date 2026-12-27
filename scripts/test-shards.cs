// Splits the test classes into shards, and checks that the shards of a run together ran every class exactly once.
// Usage: dotnet run scripts/test-shards.cs plan <test.dll> <shard> <count> <directory>
//        dotnet run scripts/test-shards.cs check <directory> <name>=<count>...
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

// A sharded run names these projects, so another test project in the solution would not run there.
string[] projects = ["examples/Release.Tests/Release.Tests.csproj", "test/NuGetPackageRelease.Tests/NuGetPackageRelease.Tests.csproj"];

const int ExamplesWeight = 200;

// Rough seconds of the slow classes, only to balance the shards. A new or renamed class still runs.
var weights = new Dictionary<string, int>(StringComparer.Ordinal)
{
    ["PrereleaseChannelTests"] = 526,
    ["ReleaseEngineTests"] = 328,
    ["ReleasePhaseTests"] = 298,
    ["AttestationTests"] = 231,
    ["GitHubReleaseNotesTests"] = 202,
    ["ReleaseEngineRecoveryTests"] = 195,
    ["NprCliReleaseTests"] = 183,
    ["GitHubOnlyReleaseTests"] = 183,
    ["FloatingTagsTests"] = 169,
    ["ReleaseEngineAssetsTests"] = 166,
    ["SemanticReleaseTests"] = 166,
    ["ReleaseEngineGuardTests"] = 146,
    ["NprCliVerifyTests"] = 139,
    ["ContainerReleaseTests"] = 136,
    ["ImageAttestationTests"] = 120,
    ["SbomAttestationTests"] = 120,
    ["GeneratedSbomTests"] = 180,
    ["ReleaseCallbackTests"] = 129,
    ["PrereleaseTests"] = 128,
    ["ReleaseEngineContentAuditTests"] = 64,
    ["NprCliPhaseTests"] = 50,
    ["ReleaseEngineBranchTests"] = 41,
    ["PreflightTests"] = 33,
};

return args switch
{
    ["plan", var assembly, var shard, var count, var directory] => Plan(assembly, Number(shard), Number(count), directory),
    ["check", var directory, .. var expected] when expected.Length > 0 => Check(directory, expected),
    _ => Fail("Usage: dotnet run scripts/test-shards.cs plan <test.dll> <shard> <count> <directory>, or check <directory> <name>=<count>..."),
};

// Writes every class of the assembly to <directory>/classes.txt, and prints the classes of one shard.
int Plan(string assembly, int shard, int count, string directory)
{
    if (shard < 1 || shard > count)
    {
        return Fail($"The shard {shard} is not between 1 and {count}.");
    }

    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true };
    foreach (var argument in new[] { assembly, "-noLogo", "-list", "classes/json" })
    {
        start.ArgumentList.Add(argument);
    }

    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        return Fail($"Listing the classes of {assembly} failed: {output}");
    }

    using var json = JsonDocument.Parse(output[output.IndexOf('[', StringComparison.Ordinal)..]);
    var classes = json.RootElement.EnumerateArray().Select(element => element.GetString()!).Order(StringComparer.Ordinal).ToArray();
    Directory.CreateDirectory(directory);
    File.WriteAllLines(Path.Combine(directory, "classes.txt"), classes);

    // The slowest class goes first, each to the shard with the least work.
    // The first shard also runs the examples, which take about as long as ExamplesWeight.
    var totals = new int[count];
    totals[0] = ExamplesWeight;
    foreach (var item in classes.Select(name => (Name: name, Weight: weights.GetValueOrDefault(name[(name.LastIndexOf(".", StringComparison.Ordinal) + 1)..], 10))).OrderByDescending(item => item.Weight).ThenBy(item => item.Name, StringComparer.Ordinal))
    {
        var lightest = Array.IndexOf(totals, totals.Min());
        totals[lightest] += item.Weight;
        if (lightest == shard - 1)
        {
            Console.WriteLine(item.Name);
        }
    }

    return 0;
}

// Reads <directory>/test-shard-<name>-<shard>/, each with classes.txt and shard.trx. The first shard also has examples.trx.
int Check(string directory, string[] expected)
{
    var errors = XDocument.Load("NuGetPackageRelease.slnx").Descendants("Project")
        .Select(project => project.Attribute("Path")!.Value)
        .Where(path => !projects.Contains(path) && File.ReadAllText(path).Contains("\"xunit", StringComparison.Ordinal))
        .Select(path => $"{path} is a test project that no shard runs.")
        .ToList();
    foreach (var (name, count) in expected.Select(value => value.Split('=')).Select(parts => (parts[0], Number(parts[1]))))
    {
        string[]? all = null;
        var ran = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var shard = 1; shard <= count; shard++)
        {
            var folder = Path.Combine(directory, $"test-shard-{name}-{shard}");
            var report = Path.Combine(folder, "shard.trx");
            var list = Path.Combine(folder, "classes.txt");
            if (!File.Exists(report) || !File.Exists(list))
            {
                errors.Add($"Shard {shard} of {name} has no report or no class list.");
                continue;
            }

            var examples = Path.Combine(folder, "examples.trx");
            if (shard == 1 && (!File.Exists(examples) || Classes(examples).Length == 0))
            {
                errors.Add($"The examples did not run in the first shard of {name}.");
            }

            var classes = File.ReadAllLines(list);
            if (all is not null && !all.SequenceEqual(classes))
            {
                errors.Add($"Shard {shard} of {name} lists other classes than the first shard.");
            }

            all ??= classes;
            foreach (var test in Classes(report))
            {
                if (ran.TryGetValue(test, out var other))
                {
                    errors.Add($"{test} ran in shards {other} and {shard} of {name}.");
                }

                ran[test] = shard;
            }
        }

        errors.AddRange((all ?? []).Where(test => !ran.ContainsKey(test)).Select(test => $"{test} ran in no shard of {name}."));
        errors.AddRange(ran.Keys.Where(test => all is not null && !all.Contains(test)).Select(test => $"{test} ran in {name} but is not in its class list."));
        Console.WriteLine($"{name}: {ran.Count} of {all?.Length ?? 0} classes ran in {count} shards.");
    }

    return errors.Count == 0 ? 0 : Fail(string.Join(Environment.NewLine, errors));
}

static string[] Classes(string report) => [.. XDocument.Load(report).Descendants().Where(element => element.Name.LocalName == "TestMethod").Select(element => element.Attribute("className")!.Value).Distinct()];

static int Number(string value) => int.Parse(value, CultureInfo.InvariantCulture);

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
