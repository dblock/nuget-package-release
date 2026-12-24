namespace NuGetPackageRelease.Tests;

/// <summary>
/// A registry repository in memory, which logs each write.
/// </summary>
internal sealed class FakeContainerRegistry : IContainerRegistry
{
    public HashSet<string> Blobs { get; } = [];

    /// <summary>
    /// The digest under each tag and each digest.
    /// </summary>
    public Dictionary<string, string> Manifests { get; } = [];

    /// <summary>
    /// The bytes under each tag and each digest that a release wrote.
    /// </summary>
    public Dictionary<string, byte[]> Contents { get; } = [];

    public HashSet<string> Published { get; } = [];

    public List<string> Writes { get; } = [];

    public int Reads { get; private set; }

    /// <summary>
    /// Runs before a write, such as to fail it or to publish another release.
    /// </summary>
    public Action<string> BeforeWrite { get; set; } = _ => { };

    public bool DropTags { get; set; }

    /// <summary>
    /// Runs before a manifest lookup, such as to publish another release.
    /// </summary>
    public Action<string> BeforeLookup { get; set; } = _ => { };

    public Exception? Unreachable { get; set; }

    public void Tag(string tag, string digest)
    {
        Published.Add(tag);
        Manifests[tag] = digest;
    }

    public IReadOnlyList<string> Tags()
    {
        Read();
        return [.. Published];
    }

    public bool HasBlob(string digest)
    {
        Read();
        return Blobs.Contains(digest);
    }

    public void PutBlob(ContainerContent blob)
    {
        Write($"blob {blob.Digest}");
        Blobs.Add(blob.Digest);
    }

    public string? ManifestDigest(string reference)
    {
        Read();
        BeforeLookup(reference);
        return Manifests.GetValueOrDefault(reference);
    }

    public byte[]? Manifest(string reference)
    {
        Read();
        return Contents.GetValueOrDefault(reference);
    }

    public void PutManifest(string reference, ContainerContent manifest)
    {
        Write($"manifest {reference}");
        Contents[reference] = manifest.Bytes;
        if (reference.StartsWith("sha256:", StringComparison.Ordinal))
        {
            Manifests[reference] = manifest.Digest;
        }
        else if (!DropTags)
        {
            Tag(reference, manifest.Digest);
        }
    }

    private void Read()
    {
        Reads++;
        if (Unreachable is not null)
        {
            throw Unreachable;
        }
    }

    private void Write(string operation)
    {
        BeforeWrite(operation);
        Writes.Add(operation);
    }
}
