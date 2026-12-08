namespace NuGetPackageRelease.Tests;

public class ProcessRunnerTests
{
    [Fact]
    public void PassesArgumentsLiterally()
    {
        using var directory = new TemporaryDirectory();
        var output = new ProcessRunner().Check(["git", "-c", "npr.value=$HOME 'quoted' \"double\" *", "config", "npr.value"], directory.Path);
        Assert.Equal("$HOME 'quoted' \"double\" *", output);
    }

    [Fact]
    public void SetsAndRemovesEnvironmentVariables()
    {
        using var directory = new TemporaryDirectory();
        var runner = new ProcessRunner(new Dictionary<string, string?>
        {
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = "npr.value",
            ["GIT_CONFIG_VALUE_0"] = "runner",
        });
        string[] read = ["git", "config", "npr.value"];
        Assert.Equal("runner", runner.Check(read, directory.Path));
        Assert.Equal("command", runner.Check(read, directory.Path, new Dictionary<string, string?> { ["GIT_CONFIG_VALUE_0"] = "command" }));
        Assert.False(runner.Run(read, directory.Path, new Dictionary<string, string?> { ["GIT_CONFIG_COUNT"] = null }).Succeeded);
        Assert.Equal("runner", runner.Environment["GIT_CONFIG_VALUE_0"]);
    }

    [Fact]
    public void ReportsFailuresWithOutput()
    {
        using var directory = new TemporaryDirectory();
        var exception = Assert.Throws<ReleaseException>(() => new ProcessRunner().Check(["git", "rev-parse", "--verify", "no such ref"], directory.Path));
        Assert.StartsWith("git rev-parse --verify 'no such ref' failed with exit code ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("\n", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsFailuresWithoutOutput() =>
        Assert.Equal("a failed with exit code 3.", ProcessRunner.Failure(["a"], new ProcessResult(3, " ", "\n")).Message);

    [Fact]
    public void ReportsAMissingProgram()
    {
        using var directory = new TemporaryDirectory();
        var exception = Assert.Throws<ReleaseException>(() => new ProcessRunner().Run(["npr-missing-program"], directory.Path));
        Assert.StartsWith("Could not start npr-missing-program: ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAnEmptyCommand()
    {
        using var directory = new TemporaryDirectory();
        Assert.Throws<ArgumentException>(() => new ProcessRunner().Run([], directory.Path));
    }

    [Theory]
    [InlineData(new[] { "dotnet", "pack", "-c", "Release", "--output=a/b" }, "dotnet pack -c Release --output=a/b")]
    [InlineData(new[] { "echo", "two words", "", "it's" }, "echo 'two words' '' 'it'\\''s'")]
    public void DisplaysCommands(string[] command, string display) => Assert.Equal(display, ProcessRunner.Display(command));
}
