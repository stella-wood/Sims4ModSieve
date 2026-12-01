using Sims4ModSieve.Core.Duplicates;

namespace Sims4ModSieve.Core.Health;

internal sealed class HealthDiscoveryCollector(string applicationDirectory)
{
    private readonly Dictionary<string, HealthFile> files = new(PathRules.Comparer);
    private readonly Dictionary<string, HealthDirectory> directories = new(PathRules.Comparer);
    private readonly HashSet<string> skipped = new(PathRules.Comparer);

    public void ObserveFile(string path, FileStamp? stamp = null) => files[path] = new(path, stamp);

    public void ObserveDirectory(string path, IReadOnlyList<string> entries, FileIdentity? identity) =>
        directories[path] = new(path, Array.AsReadOnly(entries.ToArray()), identity);

    public void Skip(string path) => skipped.Add(path);

    public HealthDiscoverySnapshot Snapshot() => new(
        Array.AsReadOnly(files.Values.OrderBy(file => file.Path, PathRules.Comparer).ToArray()),
        Array.AsReadOnly(directories.Values.OrderBy(directory => directory.Path, PathRules.Comparer).ToArray()),
        Array.AsReadOnly(skipped.Order(PathRules.Comparer).ToArray()), applicationDirectory);
}
