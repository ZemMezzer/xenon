using System.Collections.Immutable;

namespace Xenon.Compiler.Libraries;

/// <summary>Validated library images pinned at capture time and imported on first semantic query.</summary>
public sealed class XelibMetadataReferences
{
    internal XelibMetadataReferences(string[] paths, string fingerprint,
        Func<ImmutableArray<LibraryCompilationReference>> load)
    {
        Paths = paths;
        Fingerprint = fingerprint;
        _references = new(load);
    }

    private readonly Lazy<ImmutableArray<LibraryCompilationReference>> _references;
    internal string[] Paths { get; }
    public string Fingerprint { get; }
    public ImmutableArray<LibraryCompilationReference> References => _references.Value;
}

public static class XelibReferenceLoader
{
    public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static ImmutableArray<LibraryCompilationReference> LoadFiles(IEnumerable<string> paths,
        bool metadataOnly = false) => Load(ReadImages(paths), metadataOnly);

    private sealed record Image(string Path, XelibContainer Container, XelibMetadata Metadata);

    public static XelibMetadataReferences CaptureMetadata(IEnumerable<string> paths,
        XelibMetadataReferences? previous = null)
    {
        Image[] images = ReadImages(paths);
        string[] orderedPaths = images.Select(image => image.Path).ToArray();
        string fingerprint = string.Join('|', images.Select(image => image.Metadata.Manifest.ContentIdentity));
        if (previous?.Fingerprint == fingerprint && previous.Paths.SequenceEqual(orderedPaths, PathComparer))
            return previous;
        return new XelibMetadataReferences(orderedPaths, fingerprint, () => Load(images, metadataOnly: true));
    }

    private static Image[] ReadImages(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.Select(Path.GetFullPath).Distinct(PathComparer).Select(path =>
        {
            XelibContainer container = XelibContainer.ReadFile(path);
            return new Image(path, container, XelibMetadataReader.Read(container, path));
        }).ToArray();
    }

    private static ImmutableArray<LibraryCompilationReference> Load(Image[] metadata, bool metadataOnly)
    {
        if (metadata.Length == 0) return [];
        string[] duplicateIdentities = metadata.GroupBy(item => item.Metadata.Manifest.ContentIdentity,
                StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
        if (duplicateIdentities.Length != 0)
            metadata = metadata.GroupBy(item => item.Metadata.Manifest.ContentIdentity, StringComparer.Ordinal)
                .Select(group => group.First()).ToArray();
        foreach (IGrouping<(string Name, string? Version), Image> group in
            metadata.GroupBy(item => (item.Metadata.Manifest.Name, item.Metadata.Manifest.Version)))
            if (group.Select(item => item.Metadata.Manifest.ContentIdentity).Distinct(StringComparer.Ordinal).Count() > 1)
                throw new XelibFormatException(XelibErrorCode.DuplicateLibraryIdentity,
                    $"multiple incompatible XELIB artifacts declare '{group.Key.Name}' version '{group.Key.Version}'");

        var byIdentity = metadata.ToDictionary(item => item.Metadata.Manifest.ContentIdentity,
            StringComparer.Ordinal);
        var loaded = new Dictionary<string, LibraryCompilationReference>(StringComparer.Ordinal);
        var visiting = new List<string>();
        LibraryCompilationReference Load(string identity)
        {
            if (loaded.TryGetValue(identity, out LibraryCompilationReference? existing)) return existing;
            int cycle = visiting.IndexOf(identity);
            if (cycle >= 0)
                throw new XelibFormatException(XelibErrorCode.DependencyCycle,
                    $"XELIB dependency cycle: {string.Join(" -> ", visiting.Skip(cycle).Append(identity))}");
            if (!byIdentity.TryGetValue(identity, out var item))
                throw new XelibFormatException(XelibErrorCode.DependencyMissing,
                    $"required XELIB dependency '{identity}' was not explicitly supplied");
            visiting.Add(identity);
            LibraryCompilationReference[] dependencies = item.Metadata.Dependencies
                .Select(dependency => Load(dependency.ContentIdentity)).ToArray();
            LibraryCompilationReference created = XelibReader.Read(item.Container, item.Metadata, item.Path,
                dependencies, metadataOnly);
            visiting.RemoveAt(visiting.Count - 1);
            loaded.Add(identity, created);
            return created;
        }
        return metadata.Select(item => Load(item.Metadata.Manifest.ContentIdentity)).Distinct().ToImmutableArray();
    }
}
