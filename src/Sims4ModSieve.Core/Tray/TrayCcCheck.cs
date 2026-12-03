using Sims4ModSieve.Core.Packages;

namespace Sims4ModSieve.Core.Tray;
public sealed record TrayModResource(uint Type, string PackagePath);
public sealed record TrayModIndex(IReadOnlyDictionary<ulong, IReadOnlyList<TrayModResource>> Resources, bool IsComplete);

public enum TrayReferenceSupply { Mod, Game, PossiblyMissing, Unknown, Unconfirmed }
public enum TrayGameInfo { Available, Unavailable, Incomplete, Disabled }

public sealed record TrayReferenceMatch(TrayReferenceSupply Supply, IReadOnlyList<string> ModPackages, bool OverridesGame);
public sealed record TrayCheckedReference(TrayReference Reference, TrayReferenceMatch Match);
public sealed record TrayCheckedEntry(TrayEntry Entry, IReadOnlyList<TrayCheckedReference> References)
{
    public int UnconfirmedCount => References.Count(reference => reference.Reference.UnconfirmedField);
}

public sealed record TrayCcReport(string TrayRoot, IReadOnlyList<TrayCheckedEntry> Entries, TrayGameInfo GameInfo,
    bool ModsComplete, TimeSpan Elapsed, bool FolderReadFailed = false)
{
    public int UnknownEntryCount => Entries.Count(entry => entry.References.Any(reference =>
        reference.Match.Supply == TrayReferenceSupply.Unknown));
    public int PossiblyMissingEntryCount => Entries.Count(entry => entry.References.Any(reference =>
        reference.Match.Supply == TrayReferenceSupply.PossiblyMissing));
}

public static class TrayCcCheck
{
    private static readonly uint?[] CasPart = [0x034AEECB];
    private static readonly uint?[] SkinTone = [0x0354796A];
    private static readonly uint?[] Object = [0xC0DB5AE7, 0x319E4F1D];
    private static readonly uint?[] AnyType = [null];

    public static HashSet<ResourceInstanceQuery> CollectQueries(IEnumerable<TrayEntry> entries, CancellationToken cancellationToken)
    {
        var queries = new HashSet<ResourceInstanceQuery>();
        foreach (var entry in entries)
            foreach (var reference in entry.References)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var type in Types(reference.Kind))
                    queries.Add(new(reference.Instance, type));
            }
        return queries;
    }

    public static TrayCcReport Compare(string trayRoot, IReadOnlyList<TrayEntry> entries, TrayModIndex? mods,
        IReadOnlySet<ResourceInstanceQuery> gameMatches, TrayGameInfo gameInfo,
        CancellationToken cancellationToken = default)
    {
        var modsComplete = mods?.IsComplete == true;
        var matches = new Dictionary<(TrayReferenceKind Kind, ulong Instance, bool Unconfirmed), TrayReferenceMatch>();
        var checkedEntries = new List<TrayCheckedEntry>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var references = new List<TrayCheckedReference>(entry.References.Count);
            foreach (var reference in entry.References)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (reference.Kind, reference.Instance, reference.UnconfirmedField);
                if (!matches.TryGetValue(key, out var match))
                {
                    var types = Types(reference.Kind);
                    var inGame = types.Any(type => gameMatches.Contains(new(reference.Instance, type)));
                    var packages = mods?.Resources.GetValueOrDefault(reference.Instance)?
                        .Where(resource => types.Contains(null) || types.Contains(resource.Type))
                        .Select(resource => resource.PackagePath)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
                    var supply = reference.UnconfirmedField ? TrayReferenceSupply.Unconfirmed
                        : packages.Length != 0 ? TrayReferenceSupply.Mod
                        : inGame ? TrayReferenceSupply.Game
                        : modsComplete && gameInfo == TrayGameInfo.Available ? TrayReferenceSupply.PossiblyMissing
                        : TrayReferenceSupply.Unknown;
                    matches[key] = match = new(supply, packages, packages.Length != 0 && inGame);
                }
                references.Add(new(reference, match));
            }
            checkedEntries.Add(new(entry, references));
        }
        return new(trayRoot, checkedEntries, gameInfo, modsComplete, TimeSpan.Zero);
    }

    private static uint?[] Types(TrayReferenceKind kind) => kind switch
    {
        TrayReferenceKind.Clothing or TrayReferenceKind.GeneticPart => CasPart,
        TrayReferenceKind.SkinTone => SkinTone,
        TrayReferenceKind.Object => Object,
        _ => AnyType,
    };
}
