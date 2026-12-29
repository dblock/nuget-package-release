// Checks the code examples in the Markdown documentation: compiles C#, parses JSON and npr.json, runs actionlint on workflows, and checks npr command lines.
// Usage: dotnet run scripts/check-docs.cs [file.md ...]
#:project ../src/NuGetPackageRelease/NuGetPackageRelease.csproj
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using NuGetPackageRelease;

var root = Directory.GetCurrentDirectory();
var files = args.Length > 0 ? args : Run(root, "git", "ls-files", "*.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
var blocks = files.SelectMany(Blocks).ToList();
var errors = new List<string>();
var scratch = Directory.CreateTempSubdirectory("npr-docs-");
try
{
    foreach (var block in blocks)
    {
        try
        {
            errors.AddRange(block.Language switch
            {
                "csharp" => CheckCSharp(block),
                "json" => CheckJson(block),
                "yaml" => CheckWorkflow(block),
                "sh" => CheckShell(block),
                _ => [],
            });
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException)
        {
            errors.Add($"{block.Location}: {error.Message}");
        }
    }
}
finally
{
    scratch.Delete(recursive: true);
}

if (errors.Count > 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, errors));
    return 1;
}

Console.WriteLine($"Checked {blocks.Count} code examples in {files.Length} Markdown files.");
return 0;

IEnumerable<Block> Blocks(string file)
{
    var lines = File.ReadAllLines(Path.Combine(root, file));
    for (var start = 0; start < lines.Length; start++)
    {
        if (!lines[start].StartsWith("```", StringComparison.Ordinal))
        {
            continue;
        }

        var end = Array.FindIndex(lines, start + 1, line => line.StartsWith("```", StringComparison.Ordinal));
        yield return new Block($"{file}:{start + 1}", lines[start][3..].Trim(), string.Join('\n', lines[(start + 1)..end]) + "\n");
        start = end;
    }
}

IEnumerable<string> CheckCSharp(Block block)
{
    var project = scratch.CreateSubdirectory($"csharp-{blocks.IndexOf(block)}").FullName;
    string[] references = ["NuGetPackageRelease", "NuGetPackageRelease.Testing"];
    File.WriteAllText(Path.Combine(project, "Example.csproj"), $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net10.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
          </PropertyGroup>
          <ItemGroup>
            {string.Join("\n    ", references.Select(name => $"<ProjectReference Include=\"{Path.Combine(root, "src", name, $"{name}.csproj")}\" />"))}
          </ItemGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(project, "Program.cs"), block.Code);
    Run(project, "dotnet", "build", "--nologo", "--verbosity", "quiet");
    return [];
}

IEnumerable<string> CheckJson(Block block)
{
    using var document = JsonDocument.Parse(block.Code);
    if (document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.TryGetProperty("operation", out _) && !document.RootElement.TryGetProperty("bomFormat", out _))
    {
        try
        {
            Configuration.Parse(block.Code);
        }
        catch (ReleaseException error)
        {
            return [$"{block.Location}: {error.Message}"];
        }
    }

    return [];
}

IEnumerable<string> CheckWorkflow(Block block)
{
    var directory = scratch.CreateSubdirectory($"yaml-{blocks.IndexOf(block)}/.github/workflows").FullName;
    var path = Path.Combine(directory, "example.yml");
    File.WriteAllText(path, block.Code);
    var lint = Start(directory, "actionlint", "-no-color", path);
    var errors = lint.ExitCode == 0 ? [] : new List<string> { $"{block.Location}: actionlint failed.{Environment.NewLine}{lint.Output}" };
    if (block.Code.Contains("/.github/workflows/release.yml@", StringComparison.Ordinal))
    {
        var inputs = WorkflowInputs(File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml")));
        // The inputs are in the with: of the job that calls the reusable workflow, not of an earlier step.
        var with = Regex.Match(block.Code, @"/\.github/workflows/release\.yml@.*\n(\s+)with:\n((?:\1\s+.*\n)+)");
        if (!with.Success)
        {
            errors.Add($"{block.Location}: put the with: of release.yml right after its uses:, so its inputs can be checked.");
        }

        errors.AddRange(Regex.Matches(with.Groups[2].Value, @"^\s+([\w-]+):", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value)
            .Where(name => !inputs.Contains(name))
            .Select(name => $"{block.Location}: release.yml has no input {name}."));
    }

    return errors;
}

IEnumerable<string> CheckShell(Block block)
{
    foreach (var line in block.Code.Split('\n', StringSplitOptions.RemoveEmptyEntries))
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var npr = line.StartsWith("dotnet npr ", StringComparison.Ordinal) ? 2
            : line.StartsWith("dotnet run --project src/NuGetPackageRelease.Tool -- ", StringComparison.Ordinal) ? 5
            : -1;
        if (npr >= 0)
        {
            if (words[npr] is not ("prepare" or "release" or "preflight" or "verify" or "--help" or "--version"))
            {
                yield return $"{block.Location}: npr has no command {words[npr]}.";
            }

            foreach (var option in words.Skip(npr + 1).Where(word => word.StartsWith("--", StringComparison.Ordinal) && !NprCli.Usage.Contains($"[{word} ", StringComparison.Ordinal) && !NprCli.Usage.Contains($" {word} ", StringComparison.Ordinal)))
            {
                yield return $"{block.Location}: npr has no option {option}.";
            }
        }

        if (words is ["dotnet", "run", var script, ..] && script.EndsWith(".cs", StringComparison.Ordinal) && !File.Exists(Path.Combine(root, script)))
        {
            yield return $"{block.Location}: {script} does not exist.";
        }
    }
}

static HashSet<string> WorkflowInputs(string workflow)
{
    var inputs = Regex.Match(workflow, @"^    inputs:\n((?:      .*\n)+)", RegexOptions.Multiline).Groups[1].Value;
    return [.. Regex.Matches(inputs, @"^      ([\w-]+):$", RegexOptions.Multiline).Select(match => match.Groups[1].Value)];
}

static (int ExitCode, string Output) Start(string directory, string file, params string[] arguments)
{
    var start = new ProcessStartInfo(file, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    Process process;
    try
    {
        process = Process.Start(start)!;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        throw new InvalidOperationException($"{file} is not installed.");
    }

    using (process)
    {
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Result + error);
    }
}

static string Run(string directory, string file, params string[] arguments)
{
    var (code, output) = Start(directory, file, arguments);
    return code == 0 ? output : throw new InvalidOperationException($"{file} {string.Join(' ', arguments)} failed with exit code {code}.{Environment.NewLine}{output}");
}

internal sealed record Block(string Location, string Language, string Code);
