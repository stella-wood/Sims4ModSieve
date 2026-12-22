using System.IO;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Reporting;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed partial class ConflictResultSession
{


    private static (ConflictPairPriority Priority, string Type, string Title) ScriptCardMeta(
        IReadOnlyList<ScriptModuleCollision> modules)
    {
        var priority = ConflictResultGrouping.GetScriptVerdict(modules) switch
        {
            ScriptModuleVerdict.Different => ConflictPairPriority.NeedsReview,
            ScriptModuleVerdict.Incomplete => ConflictPairPriority.Incomplete,
            _ => ConflictPairPriority.CanOrganize,
        };
        var duplicate = priority == ConflictPairPriority.CanOrganize;
        return (priority, duplicate ? "script-duplicate" : "script-conflict", duplicate ? UiText.Conflict_TypeScriptDuplicate : UiText.Conflict_TypeScriptConflict);
    }

    private static string ScriptExplanation(IReadOnlyList<ScriptModuleCollision> modules, bool showComparisonCounts = false)
    {
        var different = modules.Count(module => module.HasConfirmedDifference);
        var incomplete = modules.Count(module => !module.IsComplete || module.ContentGroups.Count == 0);
        return string.Format(UiText.Conflict_ScriptModulesShared, modules[0].TopLevelName, modules.Count)
            + (!showComparisonCounts && different == 0 && incomplete == 0 ? UiText.Conflict_ScriptAllIdentical
                : string.Format(UiText.Conflict_ScriptComparisonCounts, different, incomplete));
    }

    private static int CountDifferentResources(IEnumerable<PackageConflictPairSummary> pairs) => pairs.SelectMany(pair => pair.Resources)
        .Where(match => match.HasConfirmedDifference).Select(match => match.Key).Distinct().Count();

    private string PackageExplanation(PackageConflictGroup group, IEnumerable<PackageConflictPairSummary> pairs)
    {
        if (group.Kind == PackageConflictRelationKind.BundleContainment)
        {
            var contained = group.Members.Where(member => member.ContainedContentIdentical.HasValue).ToArray();
            int CountFiles(IEnumerable<PackageConflictGroupMember> members) => members
                .Select(member => packageRepresentatives.GetValueOrDefault(member.Path, member.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count();
            return string.Format(UiText.Conflict_CollectionExplanation, CountFiles(contained),
                CountFiles(contained.Where(member => member.ContainedContentIdentical == true)),
                CountFiles(contained.Where(member => member.ContainedContentIdentical == false)), group.BundleUniqueResourceCount ?? 0);
        }

        var counts = string.Format(UiText.Conflict_SharedResourceCounts, group.ResourceKeys.Count, CountDifferentResources(pairs));
        return counts + (group.Kind == PackageConflictRelationKind.OverrideConflict
            ? UiText.Conflict_OverrideNote : UiText.Conflict_SuspectedNote);
    }

    private (string Text, string Tooltip) ScriptFileAnnotation(ConflictCard card, ConflictFile file)
    {
        var shared = 0;
        var identical = 0;
        var incomplete = 0;
        foreach (var module in card.Modules!)
        {
            if (module.ArchiveCount < 2 || !module.Occurrences.Any(item => StringComparer.OrdinalIgnoreCase.Equals(item.ArchivePath, file.Path))) continue;
            shared++;
            var ownVersion = module.ContentGroups.FirstOrDefault(group => group.Occurrences.Any(item => StringComparer.OrdinalIgnoreCase.Equals(item.ArchivePath, file.Path)));
            if (ownVersion is not null && module.IsComplete && module.ContentGroups.Count == 1) identical++;
            if (!module.IsComplete || ownVersion is null) incomplete++;
        }
        var inventories = card.Files.Select(member => (File: member, Inventory: scriptInventoriesByPath.GetValueOrDefault(member.Path))).ToArray();
        int? unique = null;
        if (inventories.All(item => item.Inventory is not null && item.Inventory.ScannedStamp == item.File.Stamp))
        {
            var own = inventories.Single(item => StringComparer.OrdinalIgnoreCase.Equals(item.File.Path, file.Path)).Inventory!;
            var others = inventories.Where(item => !StringComparer.OrdinalIgnoreCase.Equals(item.File.Path, file.Path))
                .SelectMany(item => item.Inventory!.ModuleNames).ToHashSet(StringComparer.Ordinal);
            unique = own.ModuleNames.Count(name => !others.Contains(name));
        }
        return (string.Format(UiText.Conflict_OverlapPrefix, shared) + (unique is { } count ? string.Format(UiText.Conflict_UniqueCount, count) : UiText.Conflict_UniqueCountUnknown),
            string.Format(UiText.Conflict_ModuleOverlapDetail, shared, identical, incomplete)
            + (unique is { } known ? string.Format(UiText.Conflict_UniqueModuleCount, known) : UiText.Conflict_ModuleListIncomplete));
    }
    private PackageConflictGroupingInput? groupingInput;
    private DuplicateReport? duplicateReport;
    private IReadOnlyDictionary<string, string> packageRepresentatives = new Dictionary<string, string>();
    private IReadOnlySet<string> hashChangedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<ResourceKey, ResourceContentComparison> comparisonsByKey = new Dictionary<ResourceKey, ResourceContentComparison>();
    private IReadOnlyDictionary<string, ScriptArchiveInventory> scriptInventoriesByPath = new Dictionary<string, ScriptArchiveInventory>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ConflictProblemRow> originalProblems = [];
    private Lazy<IReadOnlyList<PackageConflictPairSummary>>? originalResources;
    private Lazy<IReadOnlyList<ScriptConflictPairSummary>>? originalScripts;
    private IReadOnlyList<ConflictCard> originalCards = [];
    private Dictionary<string, ConflictCard> duplicateCardsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> expiredCardKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> removedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> ignoredGroups = new(StringComparer.Ordinal);
    private readonly HashSet<string> ignoredFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> groupNumbers = new(StringComparer.Ordinal);
    public IReadOnlyList<ConflictCard> Cards { get; private set; } = [];
    public PackageConflictGroupingResult? Grouping { get; private set; }
    public int DuplicateGroupCount => Cards.Count(card => card.Duplicate is { Files.Count: > 1 });

    private void ResetGroups()
    {
        groupingInput = null;
        duplicateReport = null;
        packageRepresentatives = new Dictionary<string, string>();
        hashChangedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        comparisonsByKey = new Dictionary<ResourceKey, ResourceContentComparison>();
        scriptInventoriesByPath = new Dictionary<string, ScriptArchiveInventory>(StringComparer.OrdinalIgnoreCase);
        originalProblems = [];
        originalResources = null;
        originalScripts = null;
        originalCards = [];
        Grouping = null;
        Cards = [];
        duplicateCardsByPath = new(StringComparer.OrdinalIgnoreCase);
        removedPaths.Clear();
        expiredCardKeys.Clear();
        ignoredGroups.Clear();
        groupNumbers.Clear();
    }

    private void InitializeGroups(PackageConflictGroupingInput input, PackageConflictGroupingResult result,
        DuplicateReport? duplicates, IReadOnlySet<string> changedPaths, CancellationToken token)
    {
        groupingInput = input;
        duplicateReport = duplicates;
        hashChangedPaths = changedPaths;
        comparisonsByKey = ContentReport!.Comparisons.GroupBy(comparison => comparison.Key).ToDictionary(group => group.Key, group => group.First());
        scriptInventoriesByPath = ScriptReport!.ArchiveInventories.ToDictionary(inventory => inventory.Path, StringComparer.OrdinalIgnoreCase);
        originalProblems = Problems;
        originalResources = resourcePairs;
        originalScripts = scriptPairs;
        RebuildCards(result, token);
        originalCards = Cards;
    }

    public void ToggleIgnored(ConflictResultRow row)
    {
        var ignoreWholeCard = row.File is null;
        var set = ignoreWholeCard ? ignoredGroups : ignoredFiles;
        var groupKey = row.IsCardStart ? row.Key : row.OwnerKey;
        var key = ignoreWholeCard ? groupKey : Path.GetFullPath(row.File!.Path);
        if (!set.Remove(key)) set.Add(key);
    }

    public void SetIgnoredFiles(IEnumerable<string> paths)
    {
        ignoredFiles.Clear();
        ignoredFiles.UnionWith(paths.Select(Path.GetFullPath));
    }

    public bool IsFileIgnored(string path) => ignoredFiles.Contains(Path.GetFullPath(path));

    public bool IsGroupIgnored(string key) => ignoredGroups.Contains(key);

    // 后台投影只读此快照；UI 的忽略、展开或删除不会修改正在读取的集合。
    public ConflictResultSession ProjectionSnapshot()
    {
        var snapshot = new ConflictResultSession
        {
            resourcePairs = resourcePairs, scriptPairs = scriptPairs, Problems = Problems, RangeProblems = RangeProblems,
            PackageReport = PackageReport, ContentReport = ContentReport, ScriptReport = ScriptReport,
            Cards = Cards, Grouping = Grouping,
            duplicateCardsByPath = duplicateCardsByPath,
            comparisonsByKey = comparisonsByKey,
            scriptInventoriesByPath = scriptInventoriesByPath,
            groupingInput = groupingInput, duplicateReport = duplicateReport,
            packageRepresentatives = packageRepresentatives,
            hashChangedPaths = hashChangedPaths,
            originalProblems = originalProblems, originalResources = originalResources, originalScripts = originalScripts,
            originalCards = originalCards,
        };
        snapshot.ignoredGroups.UnionWith(ignoredGroups);
        snapshot.ignoredFiles.UnionWith(ignoredFiles);
        snapshot.removedPaths.UnionWith(removedPaths);
        snapshot.expiredCardKeys.UnionWith(expiredCardKeys);
        foreach (var entry in groupNumbers) snapshot.groupNumbers.Add(entry.Key, entry.Value);
        return snapshot;
    }

    public bool MatchesOriginalFile(string path, long size, DateTime? lastWriteUtc) => lastWriteUtc is not null
        && (originalCards.SelectMany(card => card.Files).Any(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, path)
            && file.Stamp is { } stamp && stamp.Length == size && stamp.LastWriteTimeUtc == lastWriteUtc)
            || PackageReport?.ResourceInventories.Any(item => StringComparer.OrdinalIgnoreCase.Equals(item.Path, path)
                && item.ScannedStamp.Length == size && item.ScannedStamp.LastWriteTimeUtc == lastWriteUtc) == true
            || originalProblems.Any(problem => StringComparer.OrdinalIgnoreCase.Equals(problem.Path, path)
                && problem.Stamp is { } stamp && stamp.Length == size && stamp.LastWriteTimeUtc == lastWriteUtc));

    public void ApplyDeletedPaths(IEnumerable<string> paths)
    {
        removedPaths.UnionWith(paths);
        RebuildActiveGroups();
    }

    public void ApplyMissingPaths(IEnumerable<string> paths)
    {
        var missing = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        removedPaths.UnionWith(missing);
        expiredCardKeys.UnionWith(originalCards.Where(card => card.Files.Any(file => missing.Contains(file.Path))
            && card.Files.Count(file => !removedPaths.Contains(file.Path)) < 2).Select(card => card.Key));
        RebuildActiveGroups();
    }

    public void ApplyRestoredPaths(IEnumerable<string> paths)
    {
        removedPaths.ExceptWith(paths);
        RebuildActiveGroups();
    }

    public void AcceptFileChanges(ConflictResultSession prepared)
    {
        expiredCardKeys.Clear();
        expiredCardKeys.UnionWith(prepared.expiredCardKeys);
        removedPaths.Clear();
        removedPaths.UnionWith(prepared.removedPaths);
        foreach (var entry in prepared.groupNumbers) groupNumbers[entry.Key] = entry.Value;
        Cards = prepared.Cards;
        duplicateCardsByPath = prepared.duplicateCardsByPath;
        Grouping = prepared.Grouping;
        Problems = prepared.Problems;
        resourcePairs = prepared.resourcePairs;
        scriptPairs = prepared.scriptPairs;
    }

    private void FilterPairSummaries()
    {
        // 后续删除或撤回会修改 removedPaths，既有快照仍需使用当时的路径集合。
        var removed = new HashSet<string>(removedPaths, StringComparer.OrdinalIgnoreCase);
        var resources = originalResources!;
        var scripts = originalScripts!;
        resourcePairs = new(() => resources.Value.Where(pair => !removed.Contains(pair.FirstPath) && !removed.Contains(pair.SecondPath)).ToArray());
        scriptPairs = new(() => scripts.Value.Where(pair => !removed.Contains(pair.FirstPath) && !removed.Contains(pair.SecondPath)).ToArray());
    }

    private void RebuildActiveGroups()
    {
        if (groupingInput is null) return;
        Problems = originalProblems.Where(problem => !removedPaths.Contains(problem.Path)).ToArray();
        FilterPairSummaries();
        var active = groupingInput with
        {
            Files = groupingInput.Files.Where(file => !removedPaths.Contains(file.Path)).ToArray(),
            Pairs = groupingInput.Pairs.Where(pair => !removedPaths.Contains(pair.FirstPath) && !removedPaths.Contains(pair.SecondPath)).ToArray(),
        };
        var (relations, updates) = PackageConflictGroupingBuilder.RecalculateActiveGroups(active,
            originalCards.Select(card => card.Package).OfType<PackageConflictGroup>());
        // 成功删除保留当前排查卡；缺失刷新时不足两份的卡由 expiredCardKeys 排除。
        Cards = originalCards.Select(card =>
        {
            var files = card.Files.Where(file => !removedPaths.Contains(file.Path)).ToArray();
            if (files.Length == card.Files.Count) return card;
            var package = card.Package;
            var explanation = card.Explanation;
            if (package is not null)
            {
                var update = updates[package];
                package = update.Group;
                explanation = PackageExplanation(package, update.DisplayPairs);
            }
            var duplicate = card.Duplicate;
            if (duplicate is not null && files.Length > 0)
            {
                var copies = duplicate.Files.Where(file => !removedPaths.Contains(file.Path)).ToArray();
                var selection = copies.Length > 1 ? new DuplicateSelectionService().Select(copies)
                    : (KeepPath: copies[0].Path, DeletePaths: (IReadOnlyList<string>)Array.Empty<string>());
                duplicate = duplicate with { Files = copies, SuggestedKeepPath = selection.KeepPath, SuggestedDeletePaths = selection.DeletePaths };
            }
            var modules = card.Modules?.Select(originalModule => originalModule with
            {
                ContentGroups = originalModule.ContentGroups.Select(group => group with
                {
                    Occurrences = group.Occurrences.Where(item => !removedPaths.Contains(item.ArchivePath)).ToArray(),
                }).Where(group => group.Occurrences.Count > 0).ToArray(),
                Uncompared = originalModule.Uncompared.Where(item => !removedPaths.Contains(item.ArchivePath)).ToArray(),
            }).ToArray();
            var (priority, type, title) = modules is null ? (card.Priority, card.Type, card.Title) : ScriptCardMeta(modules);
            return card with
            {
                Files = files, Package = package, Duplicate = duplicate, Modules = modules, HasRemovedFiles = true,
                Priority = priority, Type = type, Title = title,
                Explanation = modules is null ? explanation : ScriptExplanation(modules, card.Type == "script-conflict"),
            };
        }).Where(card => card.Files.Count > 0
            && (card.Files.Count > 1 || !expiredCardKeys.Contains(card.Key))).ToArray();
        var detailedScriptCards = originalCards.Where(card => card.Type == "script-conflict").Select(card => card.Key).ToHashSet(StringComparer.Ordinal);
        Cards = Cards.Where(card => card.Modules is null).Concat(Cards.Where(card => card.Modules is not null)
            .GroupBy(card => ConflictResultGrouping.ScriptGroupIdentity(card.Modules![0].TopLevelName, card.Files.Select(file => file.Path)), StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.OrderBy(card => ignoredGroups.Contains(card.Key)).ThenBy(card => card.GroupIndex).First();
                if (group.Count() == 1) return first;
                var modules = group.SelectMany(card => card.Modules!).DistinctBy(module => module.ModuleName, StringComparer.Ordinal)
                    .OrderBy(module => module.ModuleName, StringComparer.Ordinal).ToArray();
                var (priority, type, title) = ScriptCardMeta(modules);
                return first with
                {
                    Modules = modules, Priority = priority, HasRemovedFiles = true,
                    Type = type, Title = title,
                    Explanation = ScriptExplanation(modules, detailedScriptCards.Contains(first.Key)),
                };
            })).OrderBy(card => card.GroupIndex).ToArray();
        IndexDuplicateCards();
        var groups = Cards.Where(card => card.Package is not null).Select(card => card.Package!).ToArray();
        Grouping = Grouping! with
        {
            Relations = relations,
            Groups = groups,
            GroupsByFile = PackageConflictGroupingBuilder.BuildGroupsByFile(groups),
        };
    }

    private void RebuildCards(PackageConflictGroupingResult result, CancellationToken token)
    {
        var (merged, representatives) = ConflictResultGrouping.MergeDuplicatePackageGroups(groupingInput!, result,
            duplicateReport, hashChangedPaths);
        packageRepresentatives = representatives;
        Grouping = merged;
        var cards = new List<ConflictCard>();
        foreach (var group in merged.Groups)
        {
            token.ThrowIfCancellationRequested();
            var (type, title) = group.Kind switch
            {
                PackageConflictRelationKind.OverrideConflict => ("override", UiText.Conflict_TypeResourceOverride),
                PackageConflictRelationKind.BundleContainment => ("collection", UiText.Conflict_TypeCollection),
                _ => ("suspected", UiText.Conflict_TypeSuspectedSameMod),
            };
            var files = group.Members.OrderByDescending(member => member.IsBundle)
                .ThenByDescending(member => type == "suspected" ? member.ScannedStamp.LastWriteTimeUtc : DateTime.MinValue)
                .ThenBy(member => member.Path, StringComparer.OrdinalIgnoreCase).Select(member => new ConflictFile(member.Path, member.ScannedStamp)).ToArray();
            var key = type + "/" + ConflictIgnoreKeyBuilder.Build(files.Select(file => RelativeIdentity(file.Path)), group.ResourceKeys);
            var explanation = PackageExplanation(group, group.Relations.Select(relation => relation.Pair));
            cards.Add(new(key, type, title, type == "override" ? ConflictPairPriority.NeedsReview : ConflictPairPriority.CanOrganize,
                files, explanation, Package: group));
        }
        foreach (var group in ConflictResultGrouping.GroupScripts(ScriptReport?.Collisions ?? [],
            path => removedPaths.Contains(path) || hashChangedPaths.Contains(path)))
        {
            token.ThrowIfCancellationRequested();
            var collisions = group.OrderBy(module => module.ModuleName, StringComparer.Ordinal).ToArray();
            var files = collisions[0].Occurrences.DistinctBy(item => item.ArchivePath, StringComparer.OrdinalIgnoreCase)
                .OrderBy(item => item.ArchivePath, StringComparer.OrdinalIgnoreCase)
                .Select(item => new ConflictFile(item.ArchivePath, item.ArchiveStamp)).ToArray();
            var (priority, type, title) = ScriptCardMeta(collisions);
            cards.Add(new("script/" + Identity(group.Key), type, title, priority, files,
                ScriptExplanation(collisions), Modules: collisions));
        }
        foreach (var source in duplicateReport?.Groups ?? [])
        {
            token.ThrowIfCancellationRequested();
            var files = source.Files.Where(file => !removedPaths.Contains(file.Path) && !hashChangedPaths.Contains(file.Path)
                && !Problems.Any(problem => StringComparer.OrdinalIgnoreCase.Equals(problem.Path, file.Path))).ToArray();
            if (files.Length < 2) continue;
            var selection = new DuplicateSelectionService().Select(files);
            var duplicate = source with { Files = files, SuggestedKeepPath = selection.KeepPath, SuggestedDeletePaths = selection.DeletePaths };
            cards.Add(new("duplicate/" + source.FileSize + "/" + source.Sha256, "duplicates", UiText.Conflict_TypeDuplicateFiles, ConflictPairPriority.CanOrganize,
                files.OrderByDescending(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, selection.KeepPath)).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(file => new ConflictFile(file.Path, new(file.Size, file.LastWriteTimeUtc, file.Identity))).ToArray(), "", Duplicate: duplicate));
        }
        var duplicateCards = cards.Where(card => card.Duplicate is not null).ToArray();
        cards.RemoveAll(card => card.Package?.Kind == PackageConflictRelationKind.SuspectedSameMod
            && duplicateCards.Any(duplicate => card.Files.All(file => duplicate.Files.Any(copy =>
                StringComparer.OrdinalIgnoreCase.Equals(copy.Path, file.Path)))));
        var ordered = cards.OrderBy(card => card.Priority).ThenBy(card => card.Type == "duplicates" ? 0 : 1)
            .ThenByDescending(card => card.Files.Count).ThenBy(card => card.Key, StringComparer.Ordinal).ToArray();
        foreach (var card in ordered)
            if (!groupNumbers.ContainsKey(card.Key)) groupNumbers.Add(card.Key, groupNumbers.Count + 1);
        Cards = ordered.Select(card => card with { GroupIndex = groupNumbers[card.Key] }).ToArray();
        IndexDuplicateCards();
        foreach (var key in Problems.Select(problem => "problem" + Identity(problem.Path.ToUpperInvariant()))
            .Concat(RangeProblems.Select((problem, index) => "range" + Identity(problem.Path.ToUpperInvariant()) + index)))
            if (!groupNumbers.ContainsKey(key)) groupNumbers.Add(key, groupNumbers.Count + 1);
    }

    private IEnumerable<ConflictFile> VisibleCardFiles(ConflictCard card, bool showIgnored, CancellationToken token)
    {
        var isDuplicateGroup = card.Duplicate is not null || card.Type == "script-duplicate";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in card.Files)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(file.Path)) continue;
            var duplicate = isDuplicateGroup ? null : DuplicateFor(file.Path);
            var siblings = duplicate?.Files.Where(copy => card.Files.Any(member => StringComparer.OrdinalIgnoreCase.Equals(member.Path, copy.Path))).ToArray() ?? [];
            var visibleSiblings = siblings.Where(copy => !IsFileIgnored(copy.Path)).ToArray();
            var representative = visibleSiblings.FirstOrDefault(copy => StringComparer.OrdinalIgnoreCase.Equals(copy.Path, duplicate!.Duplicate!.SuggestedKeepPath))
                ?? visibleSiblings.FirstOrDefault()
                ?? siblings.FirstOrDefault(copy => StringComparer.OrdinalIgnoreCase.Equals(copy.Path, duplicate!.Duplicate!.SuggestedKeepPath))
                ?? siblings.FirstOrDefault() ?? file;
            seen.UnionWith(siblings.Select(copy => copy.Path));
            if (showIgnored || !IsFileIgnored(representative.Path)) yield return representative;
        }
    }

    private void AddGroupCards(List<(ConflictPairPriority Priority, string Key, bool Included, int Rank, Action Build)> cards,
        Func<ConflictResultRow, bool> add, string view, IReadOnlySet<string> expanded, bool showIgnored,
        IReadOnlySet<string>? types, PathSearch search, CancellationToken token)
    {
        foreach (var card in Cards)
        {
            token.ThrowIfCancellationRequested();
            var ignored = ignoredGroups.Contains(card.Key);
            var included = (showIgnored || !ignored) && (types is null || types.Contains(card.Type))
                && (view == "all" || view == "resources" && card.Package is not null
                    || view == "scripts" && card.Modules is not null || view == "duplicates" && card.Duplicate is not null);
            var rank = included ? search.Rank(card.Files.Where(file => showIgnored || !IsFileIgnored(file.Path)).Select(file => file.Path)) : -1;
            cards.Add((card.Priority, card.Key, included, rank,
                () => AddGroupRows(card, ignored, showIgnored, add, token)));
        }
    }

    private void AddGroupRows(ConflictCard card, bool ignored, bool showIgnored, Func<ConflictResultRow, bool> add, CancellationToken token)
    {
        var ignoredCount = card.Files.Count(file => IsFileIgnored(file.Path));
        var isDuplicateGroup = card.Duplicate is not null || card.Type == "script-duplicate";
        var copyCount = isDuplicateGroup ? 0
            : card.Files.Select(file => DuplicateFor(file.Path)).OfType<ConflictCard>()
                .GroupBy(duplicate => duplicate.Key).Sum(group => group.Count() - 1);
        var counts = new List<string>();
        if (copyCount > 0) counts.Add(string.Format(UiText.Conflict_CopyCount, copyCount));
        if (ignoredCount > 0) counts.Add(string.Format(UiText.Conflict_IgnoredCount, ignoredCount));
        var summary = string.Format(UiText.Conflict_TheseFiles, card.Files.Count) + (counts.Count > 0 ? string.Format(UiText.Conflict_IncludingCounts, string.Join(UiText.Conflict_ListSeparator, counts)) : "");
        var kind = card.Package is not null ? ConflictRowKind.Resource : card.Modules is not null ? ConflictRowKind.Module : ConflictRowKind.Duplicate;
        var visibleFiles = VisibleCardFiles(card, showIgnored, token).ToArray();
        if (!add(new ConflictResultRow(card.Key, kind, 0, card.Title, Priority: card.Priority, IsExpandable: true,
            FileCountText: string.Format(UiText.Conflict_FileCount, card.Files.Count) + (ignoredCount > 0 ? string.Format(UiText.Conflict_IgnoredCountSuffix, ignoredCount) : ""), IsIgnored: ignored, OwnerKey: card.Key)
        {
            // 收起仅隐藏文件行，组勾选仍按相同的筛选和副本折叠结果计算。
            SelectionFiles = visibleFiles.Where(file => file.HasStamp).ToArray(),
        })) return;
        var duplicateLink = card.Duplicate is not null && !card.HasRemovedFiles ? Link(card) : null;
        var explanation = card.Type == "collection" ? card.Explanation
            : card.Duplicate is not null ? string.Format(UiText.Conflict_DuplicateGroupCount, DuplicateGroupCount) + (duplicateLink is null ? "" : UiText.Conflict_ClauseSeparator)
            : summary + (counts.Count > 0 ? " " : "") + card.Explanation;
        add(new(card.Key + "/explanation", ConflictRowKind.Explanation, 1,
            explanation.TrimEnd('。'), OwnerKey: card.Key, IsIgnored: ignored, DuplicateLink: duplicateLink));
        AddGroupFileRows(card, visibleFiles, isDuplicateGroup, ignored, add, token);
        AddGroupTechnicalRows(card, ignored, add, token);
    }

    private void AddGroupFileRows(ConflictCard card, IReadOnlyList<ConflictFile> visibleFiles, bool isDuplicateGroup,
        bool ignored, Func<ConflictResultRow, bool> add, CancellationToken token)
    {
        var activeFiles = card.Files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var annotationPairs = card.Package is null ? null : card.HasRemovedFiles && card.Package.Kind != PackageConflictRelationKind.OverrideConflict
            ? groupingInput!.Pairs.Where(pair => activeFiles.Contains(pair.FirstPath) && activeFiles.Contains(pair.SecondPath)).ToArray()
            : card.Package.Relations.Select(relation => relation.Pair).ToArray();
        var visibleIndex = 0;
        foreach (var representative in visibleFiles)
        {
            token.ThrowIfCancellationRequested();
            var duplicate = isDuplicateGroup ? null : DuplicateFor(representative.Path);
            var key = FileKey(card.Key, representative.Path);
            var fileIgnored = IsFileIgnored(representative.Path);
            var member = card.Package?.Members.First(item => StringComparer.OrdinalIgnoreCase.Equals(item.Path, representative.Path));
            var sharedResources = annotationPairs?.Where(pair =>
                    StringComparer.OrdinalIgnoreCase.Equals(pair.FirstPath, representative.Path)
                    || StringComparer.OrdinalIgnoreCase.Equals(pair.SecondPath, representative.Path))
                .SelectMany(pair => pair.Resources).GroupBy(match => match.Key).ToArray();
            var differentCount = sharedResources?.Count(matches => matches.Any(match => match.HasConfirmedDifference)) ?? 0;
            var annotation = member is null ? card.Duplicate is not null && visibleIndex > 0 ? "内容完全相同" : ""
                : member.IsBundle ? string.Format(UiText.Conflict_UniqueCount, member.UniqueResourceCount)
                : member.ContainedContentIdentical is { } identical ? identical ? "已被包含" : "存在不同"
                : string.Format(UiText.Conflict_OverlapAndUniqueCount, differentCount, member.UniqueResourceCount);
            var annotationTooltip = member is not null && !member.IsBundle && member.ContainedContentIdentical is null
                ? string.Format(UiText.Conflict_ResourceOverlapDetail, sharedResources!.Length,
                    sharedResources.Count(matches => matches.All(match => match.HasConfirmedIdentical && !match.HasConfirmedDifference)), member.UniqueResourceCount)
                : null;
            if (card.Modules is not null) (annotation, annotationTooltip) = ScriptFileAnnotation(card, representative);
            var tag = member?.IsBundle == true ? UiText.Conflict_TagCollection
                : card.Type == "suspected" && representative.Stamp?.LastWriteTimeUtc == card.Files.Max(item => item.Stamp?.LastWriteTimeUtc) ? UiText.Conflict_TagLatest
                : "";
            add(new(key, ConflictRowKind.File, 1, representative.Name, representative.Path + "\n" + representative.Metadata,
                Tooltip: representative.Path, OwnerKey: card.Key, File: representative, Annotation: annotation, Tag: tag,
                IsIgnored: ignored || fileIgnored, IsBundle: member?.IsBundle == true,
                DuplicateLink: duplicate is null ? null : Link(duplicate), CopyCount: duplicate is null ? 0 : duplicate.Files.Count - 1,
                AnnotationTooltip: annotationTooltip));
            visibleIndex++;
        }
    }

    private void AddGroupTechnicalRows(ConflictCard card, bool ignored, Func<ConflictResultRow, bool> add, CancellationToken token)
    {
        if (card.Duplicate is not null) return;
        if (card.Files.Count < 2 || card.Package is { ResourceKeys.Count: 0 }) return;
        var technicalKey = card.Key + "/technical";
        if (!add(new(technicalKey, ConflictRowKind.Technical, 1, TechnicalDetailTitle, IsExpandable: true,
            OwnerKey: card.Key, IsIgnored: ignored))) return;
        var (references, relatedByTgi) = FindRelatedGroups(card, token);
        var entries = TechnicalEntries(card).Select(entry => entry with
        {
            RelatedGroups = relatedByTgi.TryGetValue(entry.Identifier, out var links) ? links.ToArray() : []
        }).OrderByDescending(entry => entry.HasDifferentVersions).ToArray();
        var copyText = string.Format(UiText.Conflict_CopyDetailsHeading, card.Title, card.GroupIndex) + string.Join("\n\n", entries.Select(entry => entry.CopyText))
            + string.Concat(references.Select(other => string.Format(UiText.Conflict_RelatedGroupLine, other.GroupIndex)));
        var index = 0;
        if (entries.Length <= 5 && card.Files.Count >= 15)
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                add(new(technicalKey + "/listheader" + index++, ConflictRowKind.TechnicalListHeader, 1, entry.Identifier,
                    OwnerKey: card.Key, TechnicalEntry: entry, IsIgnored: ignored));
                foreach (var cell in entry.Cells)
                {
                    token.ThrowIfCancellationRequested();
                    add(new(technicalKey + "/listfile" + index++, ConflictRowKind.TechnicalListFile, 1, cell.FileName,
                        OwnerKey: card.Key, TechnicalEntry: entry with { Cells = [cell] }, IsIgnored: ignored));
                }
            }
        }
        else
        {
            var table = new ConflictTechnicalTableState(card.Files.Count, entries.Any(entry => entry.RelatedGroups.Count > 0));
            ConflictTechnicalCell[] headers = [new(UiText.Conflict_ColumnType, "", "", table) { IsType = true, IsHeader = true },
                .. card.Files.Select(file => new ConflictTechnicalCell(file.Name, "", file.Path, table) { IsHeader = true }),
                .. table.HasRelatedGroups ? new ConflictTechnicalCell[] { new(UiText.Conflict_RelatedGroups, "", "", table) { IsRelated = true, IsHeader = true } } : []];
            var headerRow = new ConflictResultRow(technicalKey + "/header", ConflictRowKind.TechnicalHeader, 1, UiText.Conflict_IdentifierHeader, OwnerKey: card.Key,
                IsIgnored: ignored, TechnicalEntry: new(UiText.Conflict_IdentifierHeader, UiText.Conflict_ColumnType, headers), TechnicalTable: table);
            table.HeaderRow = headerRow;
            add(headerRow);
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                add(new(technicalKey + "/value" + index++, ConflictRowKind.Technical, 1, entry.Identifier,
                    OwnerKey: card.Key, TechnicalEntry: entry with { Cells = [new("", entry.VisibleTypeLabel, entry.TypeTooltip ?? "", table) { IsType = true },
                        .. entry.Cells.Select(cell => cell with { FileName = "", Table = table }),
                        .. table.HasRelatedGroups ? new ConflictTechnicalCell[] { new("", "", "", table) { IsRelated = true, RelatedGroups = entry.RelatedGroups } } : []] },
                    IsIgnored: ignored, TechnicalTable: table));
            }
            add(new(technicalKey + "/scroll", ConflictRowKind.TechnicalScroll, 1, UiText.Conflict_ScrollTechnicalDetails,
                OwnerKey: card.Key, IsIgnored: ignored, TechnicalTable: table));
        }
        add(new(technicalKey + "/copy", ConflictRowKind.CopyDetails, 1, UiText.Conflict_CopyDetails, OwnerKey: card.Key,
            CopyText: copyText, IsIgnored: ignored));
    }

    private (ConflictCard[] References, Dictionary<string, List<ConflictGroupLink>> RelatedByTgi)
        FindRelatedGroups(ConflictCard card, CancellationToken token)
    {
        var references = Cards.Where(other => other.Key != card.Key && other.ResourceKeys.Intersect(card.ResourceKeys).Any()).OrderBy(other => other.GroupIndex).ToArray();
        var cardKeys = card.ResourceKeys.ToHashSet();
        var relatedByTgi = new Dictionary<string, List<ConflictGroupLink>>(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            token.ThrowIfCancellationRequested();
            foreach (var key in reference.ResourceKeys.Where(cardKeys.Contains))
            {
                if (!relatedByTgi.TryGetValue(key.Tgi, out var links)) relatedByTgi.Add(key.Tgi, links = []);
                links.Add(Link(reference));
            }
        }
        return (references, relatedByTgi);
    }



    // 会话内路径身份包含卷名，避免不同来源下同名相对路径碰撞。
    private static string RelativeIdentity(string path) => path.Replace(':', '_').TrimStart('\\', '/');
    private static string FileKey(string owner, string path) => owner + "/file" + Identity(path.ToUpperInvariant());
    private void IndexDuplicateCards()
    {
        // 快照仍可能在读取上一版索引。
        var index = new Dictionary<string, ConflictCard>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in Cards)
            if (card.Duplicate is not null)
                foreach (var file in card.Files)
                    index.TryAdd(file.Path, card);
        duplicateCardsByPath = index;
    }

    private ConflictCard? DuplicateFor(string path) => duplicateCardsByPath.GetValueOrDefault(path);
    private static ConflictGroupLink Link(ConflictCard card) => new(card.Key, card.GroupIndex);

    public IReadOnlyList<ConflictTechnicalEntry> TechnicalEntries(ConflictCard card)
    {
        if (card.Package is { } package)
        {
            return package.ResourceKeys.Select(key =>
            {
                var comparison = comparisonsByKey[key];
                var versionByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < comparison.ContentGroups.Count; i++)
                    foreach (var item in comparison.ContentGroups[i].Occurrences)
                        versionByPath.TryAdd(item.PackagePath, i);
                var failureByPath = new Dictionary<string, ResourceContentOccurrence>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in comparison.Uncompared)
                    failureByPath.TryAdd(item.PackagePath, item);
                var versions = new HashSet<int>();
                var comparedFiles = 0;
                var incomplete = false;
                var cells = card.Files.Select(file =>
                {
                    var group = versionByPath.TryGetValue(file.Path, out var index) ? comparison.ContentGroups[index] : null;
                    var failed = failureByPath.GetValueOrDefault(file.Path);
                    if (group is not null) { versions.Add(index); comparedFiles++; }
                    if (failed is not null) incomplete = true;
                    var version = group is not null ? string.Format(UiText.Conflict_VersionNumber, index + 1) : failed is not null ? string.Format(UiText.Conflict_IncompleteReason, failed.Issue!.Message) : "—";
                    var evidence = file.Path + "\n" + file.TechnicalMetadata;
                    if (group is not null) evidence += string.Format(UiText.Conflict_ResourceHashLine, group.Sha256, group.DecompressedLength);
                    if (failed is not null) evidence += $"\n{failed.Issue!.Code} · {failed.Issue.Stage} · {failed.Issue.Detail ?? failed.Issue.Message}";
                    return new ConflictTechnicalCell(file.Name, version, evidence);
                }).ToArray();
                var identical = versions.Count == 1 && comparedFiles >= 2 && !incomplete;
                var (typeLabel, typeTooltip) = LlamaLogicPackageIndexReader.GetResourceTypeLabel(key.Type);
                return new ConflictTechnicalEntry(key.Tgi, LlamaLogicPackageIndexReader.GetResourceTypeDisplayName(key.Type),
                    cells.Select(cell => cell with { IsIdenticalVersion = identical }).ToArray())
                    {
                        ShortTypeName = typeLabel, TypeTooltip = typeTooltip,
                        HasDifferentVersions = versions.Count > 1, HasIdenticalVersions = identical,
                    };
            }).ToArray();
        }
        if (card.Modules is { } modules)
            return modules.Select(module =>
            {
                var byPath = new Dictionary<string, (int Index, ScriptModuleOccurrence Occurrence)>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < module.ContentGroups.Count; i++)
                    foreach (var item in module.ContentGroups[i].Occurrences)
                        byPath.TryAdd(item.ArchivePath, (i, item));
                foreach (var item in module.Uncompared)
                    byPath.TryAdd(item.ArchivePath, (-1, item));
                var cells = card.Files.Select(file =>
                {
                    var (index, occurrence) = byPath[file.Path];
                    var version = index >= 0 ? string.Format(UiText.Conflict_VersionNumber, index + 1) : occurrence.Issue is { } failure ? string.Format(UiText.Conflict_IncompleteReason, failure.Message) : UiText.Conflict_Incomplete;
                    var evidence = file.Path + "\n" + file.TechnicalMetadata + "\n" + occurrence.EntryName;
                    if (occurrence.IsSuccess) evidence += string.Format(UiText.Conflict_ModuleHashLine, occurrence.Sha256, occurrence.ContentLength);
                    if (occurrence.Issue is { } issue) evidence += $"\n{issue.Code} · {issue.Stage} · {issue.Detail ?? issue.Message}";
                    return new ConflictTechnicalCell(file.Name, version, evidence);
                }).ToArray();
                return new ConflictTechnicalEntry(module.ModuleName, UiText.Conflict_ScriptModule, cells)
                {
                    Conclusion = module.Verdict switch { ScriptModuleVerdict.Different => UiText.Conflict_ContentDifferent, ScriptModuleVerdict.Identical => UiText.Conflict_ContentIdentical, _ => UiText.Conflict_StateNotAnalyzed },
                    HasDifferentVersions = module.HasConfirmedDifference, HasIdenticalVersions = module.Verdict == ScriptModuleVerdict.Identical,
                };
            }).ToArray();
        return [];
    }

    private static string ResourceTypeName(uint type)
    {
        var name = GetResourceTypeDisplayName(type);
        return name == UiText.Conflict_UnknownResource ? $"0x{type:X8}" : name;
    }

    public ConflictRelationshipsViewModel? Relationships(string path)
    {
        var own = Cards.Where(card => card.Files.Any(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, path))).ToArray();
        var main = own.SelectMany(card => card.Files).FirstOrDefault(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, path));
        if (main is null && Problems.FirstOrDefault(problem => StringComparer.OrdinalIgnoreCase.Equals(problem.Path, path)) is { } problem)
            main = new(path, problem.Stamp);
        if (main is null) return null;
        var related = new Dictionary<string, List<ConflictRelationship>>(StringComparer.OrdinalIgnoreCase);
        void Add(string partner, ConflictRelationship relationship)
        {
            if (!related.TryGetValue(partner, out var values)) related.Add(partner, values = []);
            if (!values.Contains(relationship)) values.Add(relationship);
        }
        // GroupsByFile 找卡，Relations 找直接文件对；同卡不代表逐对相关。
        var packageGroups = Grouping?.GroupsByFile.GetValueOrDefault(path) ?? [];
        foreach (var card in own.Where(card => card.Package is not null && packageGroups.Contains(card.Package)))
            foreach (var relation in card.Package!.Relations.Where(relation =>
                StringComparer.OrdinalIgnoreCase.Equals(relation.Pair.FirstPath, path) || StringComparer.OrdinalIgnoreCase.Equals(relation.Pair.SecondPath, path)))
            {
                var partner = StringComparer.OrdinalIgnoreCase.Equals(relation.Pair.FirstPath, path) ? relation.Pair.SecondPath : relation.Pair.FirstPath;
                Add(partner, new(card.Title, string.Format(UiText.Conflict_SharedResourceTypes,
                    string.Join(UiText.Conflict_ListSeparator, relation.Pair.Resources.Select(match => ResourceTypeName(match.Key.Type)).Distinct()), relation.SharedResourceCount), Link(card),
                    ContainsMain: StringComparer.OrdinalIgnoreCase.Equals(relation.ContainedPath, path),
                    ContainedByMain: StringComparer.OrdinalIgnoreCase.Equals(relation.BundlePath, path)));
            }
        foreach (var card in own.Where(card => card.Modules is not null))
            foreach (var partner in card.Files.Where(file => !StringComparer.OrdinalIgnoreCase.Equals(file.Path, path)))
                Add(partner.Path,
                    new(card.Title, string.Join(UiText.Conflict_ListSeparator, card.Modules!.Select(module => module.ModuleName)), Link(card)));
        var duplicate = DuplicateFor(path);
        foreach (var file in duplicate?.Files ?? []) related.Remove(file.Path);
        var rows = new List<ConflictRelationshipRow>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var partner in related.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!visited.Add(partner)) continue;
            var copiesCard = DuplicateFor(partner);
            var siblings = copiesCard?.Files.Where(file => related.ContainsKey(file.Path)).ToArray() ?? [];
            var representative = siblings.FirstOrDefault(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, copiesCard!.Duplicate!.SuggestedKeepPath))
                ?? siblings.FirstOrDefault() ?? own.SelectMany(card => card.Files).First(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, partner));
            visited.UnionWith(siblings.Select(file => file.Path));
            var relations = (siblings.Length > 0 ? siblings.SelectMany(file => related[file.Path]) : related[partner]).Distinct().ToArray();
            var priority = relations.Any(item => Cards.Any(card => card.Key == item.Link.Key && card.Priority == ConflictPairPriority.NeedsReview))
                ? ConflictPairPriority.NeedsReview : ConflictPairPriority.CanOrganize;
            rows.Add(new(representative, priority, relations,
                copiesCard?.Files.Where(file => !StringComparer.OrdinalIgnoreCase.Equals(file.Path, representative.Path)).ToArray() ?? [], copiesCard is null ? null : Link(copiesCard)));
        }
        return new(main, own.Length, related.Values.SelectMany(value => value).Any(item => item.IsContainment),
            rows.OrderBy(row => row.Priority).ThenBy(row => row.File.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            duplicate?.Files.Where(file => !StringComparer.OrdinalIgnoreCase.Equals(file.Path, path)).ToArray() ?? [], duplicate is null ? null : Link(duplicate));
    }
}
