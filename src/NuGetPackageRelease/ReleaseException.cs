namespace NuGetPackageRelease;

/// <summary>
/// A release error with a message meant for the person running the release.
/// </summary>
public class ReleaseException : Exception
{
    /// <summary>
    /// Creates an error without a message.
    /// </summary>
    public ReleaseException()
    {
    }

    /// <summary>
    /// Creates an error with a message.
    /// </summary>
    /// <param name="message">A full sentence describing the problem.</param>
    public ReleaseException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Creates an error with a message and the error that caused it.
    /// </summary>
    /// <param name="message">A full sentence describing the problem.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public ReleaseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
