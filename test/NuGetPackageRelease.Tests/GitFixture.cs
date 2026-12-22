namespace NuGetPackageRelease.Tests;

/// <summary>
/// A bare remote and a clone, isolated from the user's Git configuration.
/// </summary>
internal sealed class GitFixture : IDisposable
{
    private readonly TemporaryDirectory directory = new();

    public GitFixture()
    {
        // Git's automatic maintenance runs in the background and deletes files while Dispose does.
        var global = directory.Write("gitconfig", $"[user]\n\tname = {Identity.Name}\n\temail = {Identity.Email}\n[gc]\n\tauto = 0\n[maintenance]\n\tauto = false\n[receive]\n\tautogc = false\n");
        Runner = new ProcessRunner(new Dictionary<string, string?>
        {
            ["GIT_CONFIG_GLOBAL"] = global,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_AUTHOR_DATE"] = "2026-12-07T12:00:00Z",
            ["GIT_COMMITTER_DATE"] = "2026-12-07T12:00:00Z",
        });
        Remote = System.IO.Path.Combine(directory.Path, "remote.git");
        Path = System.IO.Path.Combine(directory.Path, "work");
        Runner.Check(["git", "init", "--quiet", "--bare", "--initial-branch=master", Remote], directory.Path);
        Runner.Check(["git", "clone", "--quiet", Remote, Path], directory.Path, Quiet);
        Write("README.md", "# Widget\n");
        Git = Git.Open(Path, Runner, Identity);
        Git.CommitFiles("Initial commit.", ["README.md"]);
        Git.Push("origin", "master");
    }

    public static (string Name, string Email) Identity { get; } = ("Example", "example@example.com");

    public ProcessRunner Runner { get; }

    public string Remote { get; }

    public string Path { get; }

    public Git Git { get; }

    public string Temporary => directory.Path;

    public string Write(string relative, string contents) => directory.Write(System.IO.Path.Combine("work", relative), contents);

    public string Run(params string[] arguments) => Runner.Check(["git", "-c", $"user.name={Identity.Name}", "-c", $"user.email={Identity.Email}", .. arguments], Path);

    /// <summary>
    /// Pushes a commit to the remote from a second clone, as another contributor would.
    /// </summary>
    public string PushElsewhere(string branch = "master")
    {
        var other = System.IO.Path.Combine(directory.Path, $"other-{Guid.NewGuid():N}");
        Runner.Check(["git", "clone", "--quiet", "--branch", branch, Remote, other], directory.Path, Quiet);
        File.WriteAllText(System.IO.Path.Combine(other, "OTHER.md"), "Other.\n");
        var git = Git.Open(other, Runner, Identity);
        var commit = git.CommitFiles("Other change.", ["OTHER.md"]);
        git.Push("origin", branch);
        return commit;
    }

    public void Dispose() => directory.Dispose();

    private static Dictionary<string, string?> Quiet { get; } = new() { ["GIT_ADVICE"] = "0" };
}
