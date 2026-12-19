using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NuGetPackageRelease;

/// <summary>
/// Checks that every file of a package that is neither build output nor NuGet metadata has the bytes of a file in Git at the release commit, of a downloaded file, or is allowed by <c>content-audit-allow</c>.
/// </summary>
/// <remarks>
/// A package does not record where its files came from, so files are matched by their Git object ID, which Git computes from their bytes.
/// </remarks>
internal static class ContentAudit
{
    // NuGet puts compiled output in these folders, which Git does not have. Tools and MSBuild tasks keep their scripts there too, which npr does not audit.
    private static readonly string[] BuildFolders = ["lib/", "ref/", "runtimes/", "analyzers/", "tools/", "tasks/"];

    // Compiled files are build output in any folder, such as MSBuild tasks in build/ or native libraries in build/native/.
    private static readonly string[] BuildExtensions = [".dll", ".exe", ".so", ".dylib", ".lib", ".a", ".pdb", ".winmd"];

    /// <summary>
    /// Checks the packages, but not the symbol packages, which hold only build output.
    /// </summary>
    /// <param name="git">The repository.</param>
    /// <param name="commit">The release commit.</param>
    /// <param name="packages">The packages.</param>
    /// <param name="allow">Globs of package paths that may come from elsewhere.</param>
    /// <param name="downloaded">Directories of downloaded files, relative to the repository root.</param>
    /// <exception cref="ReleaseException">A package has a file that does not come from Git.</exception>
    public static void Verify(Git git, string commit, IEnumerable<PackageFile> packages, IReadOnlyList<string> allow, IEnumerable<string> downloaded)
    {
        var sha256 = git.ObjectFormat() == "sha256";

        // Git and the downloads are read only when a package has a file to audit.
        var known = new Lazy<HashSet<string>>(() =>
        {
            var ids = git.BlobIds(commit);
            foreach (var file in downloaded.Select(into => Path.Combine(git.Root, into)).Where(Directory.Exists).SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)))
            {
                ids.Add(FileObjectId(file, sha256));
            }

            return ids;
        });

        var globs = allow.Select(pattern => Glob.Parse(pattern, "content-audit-allow")).ToList();
        foreach (var package in packages)
        {
            using var archive = ZipFile.OpenRead(package.Path);
            var unknown = new List<string>();
            foreach (var entry in archive.Entries.Where(entry => !entry.FullName.EndsWith('/')))
            {
                var name = Uri.UnescapeDataString(entry.FullName);
                if (IsMetadata(name) || IsBuildOutput(name) || globs.Any(glob => glob.IsMatch(name)))
                {
                    continue;
                }

                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                var bytes = buffer.ToArray();
                if (!known.Value.Contains(ObjectId(bytes, sha256)) && !known.Value.Contains(ObjectId(WithoutCarriageReturns(bytes), sha256)))
                {
                    unknown.Add(name);
                }
            }

            if (unknown.Count > 0)
            {
                unknown.Sort(StringComparer.Ordinal);
                throw new ReleaseException($"{package.FileName} has files that are neither build output nor in Git at the release commit, nor downloaded. Commit them, or list generated files in \"content-audit-allow\" in {NprConfig.FileName}:\n{string.Join("\n", unknown)}");
            }
        }
    }

    // The nuspec, the OPC parts that NuGet writes, and the repository signature of nuget.org.
    private static bool IsMetadata(string name) =>
        name is "[Content_Types].xml" or PackageFile.SignatureEntry
        || name.StartsWith("_rels/", StringComparison.Ordinal)
        || name.StartsWith("package/services/metadata/", StringComparison.Ordinal)
        || (!name.Contains('/', StringComparison.Ordinal) && name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));

    private static bool IsBuildOutput(string name) =>
        BuildFolders.Any(folder => name.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) || BuildExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    // A downloaded file may be large, so it is hashed as a stream.
    private static string FileObjectId(string path, bool sha256)
    {
        using var stream = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(sha256 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes($"blob {stream.Length}\0"));
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            hash.AppendData(buffer.AsSpan(0, read));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // Git hashes a blob as "blob <size>\0" followed by its bytes.
    internal static string ObjectId(byte[] bytes, bool sha256)
    {
        var header = Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");
        byte[] blob = [.. header, .. bytes];
        return Convert.ToHexStringLower(sha256 ? SHA256.HashData(blob) : SHA1.HashData(blob));
    }

    // A checkout with core.autocrlf writes text files with CRLF line endings, while Git keeps LF.
    private static byte[] WithoutCarriageReturns(byte[] bytes)
    {
        var result = new List<byte>(bytes.Length);
        for (var index = 0; index < bytes.Length; index++)
        {
            if (bytes[index] != '\r' || index + 1 >= bytes.Length || bytes[index + 1] != '\n')
            {
                result.Add(bytes[index]);
            }
        }

        return [.. result];
    }
}
