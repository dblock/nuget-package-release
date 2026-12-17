using System.Diagnostics;
using System.Text;

namespace NuGetPackageRelease;

/// <summary>
/// The result of a finished process.
/// </summary>
/// <param name="ExitCode">The exit code.</param>
/// <param name="Output">The standard output.</param>
/// <param name="Error">The standard error.</param>
public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    /// <summary>
    /// Whether the process exited with zero.
    /// </summary>
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Runs commands as argument lists, never through a shell.
/// </summary>
/// <param name="environment">Environment variables to set, or to remove with a null value.</param>
public sealed class ProcessRunner(IReadOnlyDictionary<string, string?>? environment = null)
{
    /// <summary>
    /// The environment variables set for every command.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Environment { get; } = environment ?? new Dictionary<string, string?>();

    /// <summary>
    /// Runs a command and captures its output.
    /// </summary>
    /// <param name="command">The program and its arguments.</param>
    /// <param name="directory">The working directory.</param>
    /// <param name="environment">More environment variables for this command.</param>
    /// <param name="progress">Receives each line of error output as it arrives, when given.</param>
    /// <returns>The result, whatever the exit code.</returns>
    /// <exception cref="ReleaseException">The program could not be started.</exception>
    public ProcessResult Run(IReadOnlyList<string> command, string directory, IReadOnlyDictionary<string, string?>? environment = null, Action<string>? progress = null) =>
        Run(command, directory, environment, progress, outputEncoding: null);

    /// <summary>
    /// Runs a command and reads its output with an encoding, or with the platform's default when null.
    /// </summary>
    internal ProcessResult Run(IReadOnlyList<string> command, string directory, IReadOnlyDictionary<string, string?>? environment, Action<string>? progress, Encoding? outputEncoding)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Count == 0)
        {
            throw new ArgumentException("The command must name a program.", nameof(command));
        }

        var info = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = outputEncoding,
            UseShellExecute = false,
        };
        foreach (var argument in command.Skip(1))
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in Environment.Concat(environment ?? new Dictionary<string, string?>()))
        {
            if (value is null)
            {
                info.Environment.Remove(name);
            }
            else
            {
                info.Environment[name] = value;
            }
        }

        Process process;
        try
        {
            process = Process.Start(info)!;
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new ReleaseException($"Could not start {Display(command)}: {exception.Message}", exception);
        }

        using (process)
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = progress is null ? process.StandardError.ReadToEndAsync() : Forward(process.StandardError, progress);
            process.WaitForExit();
            return new ProcessResult(process.ExitCode, output.Result, error.Result);
        }
    }

    private static async Task<string> Forward(StreamReader reader, Action<string> progress)
    {
        var text = new StringBuilder();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            progress(line);
            text.Append(line).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// Runs a command and returns its trimmed output, or fails with its error output.
    /// </summary>
    /// <param name="command">The program and its arguments.</param>
    /// <param name="directory">The working directory.</param>
    /// <param name="environment">More environment variables for this command.</param>
    /// <returns>The standard output without surrounding white space.</returns>
    /// <exception cref="ReleaseException">The command failed.</exception>
    public string Check(IReadOnlyList<string> command, string directory, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var result = Run(command, directory, environment);
        return result.Succeeded ? result.Output.Trim() : throw Failure(command, result);
    }

    /// <summary>
    /// Describes a failed command with its exit code and output.
    /// </summary>
    /// <param name="command">The command.</param>
    /// <param name="result">The result.</param>
    /// <returns>The error.</returns>
    public static ReleaseException Failure(IReadOnlyList<string> command, ProcessResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var details = string.Join("\n", new[] { result.Error.Trim(), result.Output.Trim() }.Where(text => text.Length > 0));
        return new ReleaseException($"{Display(command)} failed with exit code {result.ExitCode}." + (details.Length > 0 ? $"\n{details}" : string.Empty));
    }

    /// <summary>
    /// Shows a command for messages, quoting arguments that need it.
    /// </summary>
    /// <param name="command">The command.</param>
    /// <returns>The command as text.</returns>
    public static string Display(IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return string.Join(' ', command.Select(argument => argument.Length > 0 && argument.All(c => char.IsAsciiLetterOrDigit(c) || "-_./:=@+,".Contains(c, StringComparison.Ordinal)) ? argument : $"'{argument.Replace("'", "'\\''", StringComparison.Ordinal)}'"));
    }
}
