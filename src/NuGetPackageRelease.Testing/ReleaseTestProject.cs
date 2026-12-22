using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Testing;

/// <summary>
/// The outcome of one npr run in a <see cref="ReleaseTestProject"/>.
/// </summary>
/// <param name="ExitCode">The exit code: zero on success, 1 when the release fails, and 2 on a usage error.</param>
/// <param name="Output">The JSON result that npr writes to standard output.</param>
/// <param name="Error">The progress and errors that npr writes to standard error.</param>
public sealed record ReleaseRun(int ExitCode, string Output, string Error)
{
    /// <summary>
    /// The parsed JSON result, or null when npr wrote none.
    /// </summary>
    public JsonObject? Result => string.IsNullOrWhiteSpace(Output) ? null : JsonNode.Parse(Output)!.AsObject();
}

/// <summary>
/// A temporary repository with a local bare remote, a simulated nuget.org, and a simulated GitHub, to test a project's release setup without publishing anything.
/// </summary>
public sealed class ReleaseTestProject : IDisposable
{
    private static readonly string[] Skipped = [".git", "bin", "obj"];

    private readonly HttpClient http;
    private int runs;

    private ReleaseTestProject(string branch)
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("npr-project-").FullName;
        Branch = branch;
        var config = System.IO.Path.Combine(Directory, "gitconfig");
        // Git's automatic maintenance runs in the background and deletes files while Dispose does.
        File.WriteAllText(config, $"[user]\n\tname = {Identity.Name}\n\temail = {Identity.Email}\n[gc]\n\tauto = 0\n[maintenance]\n\tauto = false\n[receive]\n\tautogc = false\n");
        Runner = new ProcessRunner(new Dictionary<string, string?>
        {
            ["GIT_CONFIG_GLOBAL"] = config,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        });
        Services = new SimulatedServices(new SimulatedRegistry(), new SimulatedReleaseHost());
        http = new HttpClient(Services);
        Environment = new Dictionary<string, string?>
        {
            ["GITHUB_ACTIONS"] = "true",
            ["GITHUB_REPOSITORY"] = Services.GitHub.Repository,
            ["GITHUB_RUN_ID"] = SimulatedReleaseHost.DefaultRun.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["GITHUB_TOKEN"] = "github-token",
            ["NUGET_API_KEY"] = "api-key",
            [NprCli.RunnerVariable] = "1",
        };
        Runner.Check(["git", "init", "--quiet", "--bare", $"--initial-branch={branch}", Remote], Directory);
        Runner.Check(["git", "init", "--quiet", $"--initial-branch={branch}", Path], Directory);
        Git("remote", "add", "origin", Remote);
    }

    /// <summary>
    /// The author of the project's commits.
    /// </summary>
    public static (string Name, string Email) Identity { get; } = ("Example", "example@example.com");

    /// <summary>
    /// The temporary directory that holds the checkout, the remote, and the artifact directories.
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// The checkout, which npr releases.
    /// </summary>
    public string Path => System.IO.Path.Combine(Directory, "checkout");

    /// <summary>
    /// The bare remote, which is the checkout's <c>origin</c>.
    /// </summary>
    public string Remote => System.IO.Path.Combine(Directory, "remote.git");

    /// <summary>
    /// The artifact directory of the latest run. Each run gets a new one, because npr needs an empty artifact directory.
    /// </summary>
    public string Artifacts => System.IO.Path.Combine(Directory, $"artifacts-{runs}");

    /// <summary>
    /// The default branch.
    /// </summary>
    public string Branch { get; }

    /// <summary>
    /// Runs Git and the project's commands with a Git configuration that only has <see cref="Identity"/>.
    /// </summary>
    public ProcessRunner Runner { get; }

    /// <summary>
    /// The simulated services that npr talks to.
    /// </summary>
    public SimulatedServices Services { get; }

    /// <summary>
    /// The simulated nuget.org.
    /// </summary>
    public SimulatedRegistry Feed => Services.Feed;

    /// <summary>
    /// The simulated GitHub, for the repository <c>example/widget</c>.
    /// </summary>
    public SimulatedReleaseHost GitHub => Services.GitHub;

    /// <summary>
    /// The environment variables that npr sees. They start as in the release workflow, with test credentials and <c>GITHUB_REPOSITORY</c> set to the simulated repository and <c>GITHUB_RUN_ID</c> to <see cref="SimulatedReleaseHost.DefaultRun"/>, so npr commits as <c>github-actions[bot]</c>. <c>NPR_RUNNER=1</c> makes npr release with the given hooks instead of starting a project runner.
    /// </summary>
    public Dictionary<string, string?> Environment { get; }

    /// <summary>
    /// The time that npr sees, for the release date in the changelog.
    /// </summary>
    public DateTimeOffset Now { get; set; } = TimeProvider.System.GetUtcNow();

    /// <summary>
    /// The waits between verification attempts, which return at once.
    /// </summary>
    public List<TimeSpan> Sleeps { get; } = [];

    /// <summary>
    /// The sources that the consumer check restores dependencies from, besides the release's own packages. It starts empty, so the check works offline. Add <c>https://api.nuget.org/v3/index.json</c> when the packages depend on other packages.
    /// </summary>
    public List<string> ConsumerSources { get; } = [];

    /// <summary>
    /// Creates an empty project.
    /// </summary>
    /// <param name="branch">The default branch.</param>
    /// <returns>The project, which deletes its directory when disposed.</returns>
    public static ReleaseTestProject Create(string branch = "master")
    {
        ArgumentException.ThrowIfNullOrEmpty(branch);
        return new ReleaseTestProject(branch);
    }

    /// <summary>
    /// Writes a file in the checkout.
    /// </summary>
    /// <param name="relative">The path, relative to the checkout.</param>
    /// <param name="contents">The contents.</param>
    /// <returns>The full path.</returns>
    public string Write(string relative, string contents)
    {
        var full = Inside(relative);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, contents);
        return full;
    }

    /// <summary>
    /// Reads a file in the checkout, with Unix line endings.
    /// </summary>
    /// <param name="relative">The path, relative to the checkout.</param>
    /// <returns>The contents.</returns>
    public string Read(string relative) => File.ReadAllText(Inside(relative)).ReplaceLineEndings("\n");

    /// <summary>
    /// Copies the project's real files into the checkout, so a test releases the same configuration as production.
    /// </summary>
    /// <param name="root">The directory to copy from, such as the project's repository.</param>
    /// <param name="paths">Files and directories relative to <paramref name="root"/>. Directories are copied recursively. With none, the whole directory is copied. <c>.git</c>, <c>bin</c>, and <c>obj</c> directories are always skipped.</param>
    public void CopyFiles(string root, params string[] paths)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(paths);
        var source = System.IO.Path.GetFullPath(root);
        var files = new List<string>();
        foreach (var path in paths.Length == 0 ? ["."] : paths)
        {
            var full = Within(source, path);
            if (File.Exists(full))
            {
                files.Add(full);
            }
            else if (System.IO.Directory.Exists(full))
            {
                files.AddRange(Files(full));
            }
            else
            {
                throw new ArgumentException($"{path} does not exist in {source}.", nameof(paths));
            }
        }

        foreach (var file in files.Distinct(StringComparer.Ordinal))
        {
            var target = Inside(System.IO.Path.GetRelativePath(source, file));
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>
    /// Runs Git in the checkout.
    /// </summary>
    /// <param name="arguments">The Git arguments.</param>
    /// <returns>The standard output.</returns>
    public string Git(params string[] arguments) => Runner.Check(["git", .. arguments], Path);

    /// <summary>
    /// Commits every change in the checkout and pushes it to the remote, so a release starts from a clean tree at the remote tip.
    /// </summary>
    /// <param name="message">The commit message.</param>
    public void Commit(string message = "Prepare the release.")
    {
        Git("add", "--all");
        Git("commit", "--quiet", "--allow-empty", "-m", message);
        Git("push", "--quiet", "origin", $"HEAD:refs/heads/{Branch}");
    }

    /// <summary>
    /// Reads a file at a revision of the remote, such as a tag or the default branch.
    /// </summary>
    /// <param name="revision">The revision.</param>
    /// <param name="relative">The path, relative to the repository.</param>
    /// <returns>The contents, with Unix line endings.</returns>
    /// <exception cref="ReleaseException">The remote has no such file.</exception>
    public string RemoteFile(string revision, string relative)
    {
        string[] command = ["git", "--git-dir", Remote, "show", $"{revision}:{relative}"];
        var result = Runner.Run(command, Directory);
        return result.Succeeded ? result.Output.ReplaceLineEndings("\n") : throw ProcessRunner.Failure(command, result);
    }

    /// <summary>
    /// A host that sends every request to <see cref="Services"/>, and never runs <c>gh</c>.
    /// </summary>
    /// <param name="hooks">The release hooks.</param>
    /// <returns>The host.</returns>
    public NprHost Host(LifecycleHooks? hooks = null) => new()
    {
        Environment = name => Environment.GetValueOrDefault(name),
        WorkingDirectory = Path,
        Runner = Runner,
        Http = http,
        NuGetSource = SimulatedRegistry.Source,
        NuGetFlatContainer = SimulatedRegistry.FlatContainer,
        GitHubApi = SimulatedReleaseHost.Api,
        GitHubUploads = SimulatedReleaseHost.Uploads,
        GhAuthToken = ["git", "npr-no-gh"],
        GhAttestationVerify = ["git", "npr-no-gh"],
        ConsumerSources = [.. ConsumerSources],
        Clock = new FixedClock(Now),
        Sleep = Sleeps.Add,
        Hooks = hooks ?? new LifecycleHooks(),
    };

    /// <summary>
    /// Runs npr in the checkout. A command gets a new artifact directory unless the arguments give one or ask for help.
    /// </summary>
    /// <param name="arguments">The npr arguments, such as <c>release</c>.</param>
    /// <returns>The outcome.</returns>
    public ReleaseRun Run(params string[] arguments) => Run(new LifecycleHooks(), arguments);

    /// <summary>
    /// Runs npr in the checkout with hooks. A command gets a new artifact directory unless the arguments give one or ask for help.
    /// </summary>
    /// <param name="hooks">The release hooks, as a project runner would pass them.</param>
    /// <param name="arguments">The npr arguments, such as <c>release</c>.</param>
    /// <returns>The outcome.</returns>
    public ReleaseRun Run(LifecycleHooks hooks, params string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(arguments);
        runs++;
        string[] args = arguments is [var command, ..] && !command.StartsWith('-') && !arguments.Contains("--artifact-directory") && !arguments.Contains("--help") ? [.. arguments, "--artifact-directory", Artifacts] : arguments;
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        var code = NprCli.Run(args, output, error, Host(hooks));
        return new ReleaseRun(code, output.ToString(), error.ToString());
    }

    /// <summary>
    /// Deletes the project's directory.
    /// </summary>
    public void Dispose()
    {
        http.Dispose();
        Services.Dispose();

        // Git writes object files as read-only, which Windows refuses to delete.
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        System.IO.Directory.Delete(Directory, recursive: true);
    }

    private string Inside(string relative) => Within(Path, relative);

    private static string Within(string root, string relative)
    {
        ArgumentException.ThrowIfNullOrEmpty(relative);
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
        var parent = System.IO.Path.TrimEndingDirectorySeparator(root) + System.IO.Path.DirectorySeparatorChar;
        if (System.IO.Path.IsPathRooted(relative) || (full != root && !full.StartsWith(parent, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"{relative} must be a relative path inside {root}.", nameof(relative));
        }

        return full;
    }

    private static IEnumerable<string> Files(string directory) =>
        System.IO.Directory.EnumerateFiles(directory)
            .Concat(System.IO.Directory.EnumerateDirectories(directory)
                .Where(child => !Skipped.Contains(System.IO.Path.GetFileName(child)))
                .SelectMany(Files));

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
