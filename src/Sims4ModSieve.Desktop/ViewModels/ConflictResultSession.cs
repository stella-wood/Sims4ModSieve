using System.ComponentModel;
using System.IO;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Reporting;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Desktop.ViewModels;

public enum ConflictRowKind { Resource, Module, Content, File, Technical, Explanation, Problem, RangeProblem, TechnicalHeader, CopyDetails, Duplicate, GroupReference, TechnicalListHeader, TechnicalListFile, TechnicalScroll }

public sealed class ConflictSelectionCell : INotifyPropertyChanged
{
    private bool? isSelected;
    public event PropertyChangedEventHandler? PropertyChanged;

    // 组行用 null 表示只勾选了一部分；文件行只会是 true/false。
    public bool? IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value) return;
            isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
}

public sealed record ConflictResultRow(
    string Key, ConflictRowKind Kind, int Depth, string Title,
    string Detail = "", string Tooltip = "", string SecondTitle = "", string SecondTooltip = "",
    ConflictPairPriority? Priority = null, bool IsExpandable = false, bool IsExpanded = false, bool IsCardEnd = false,
    int GroupIndex = 0, string OwnerKey = "", ConflictFile? File = null,
    string Annotation = "", string Tag = "", string FileCountText = "",
    bool IsIgnored = false, bool IsBundle = false,
    ConflictGroupLink? DuplicateLink = null, int CopyCount = 0,
    ConflictTechnicalEntry? TechnicalEntry = null, string CopyText = "", ConflictGroupLink? RelatedLink = null,
    string? AnnotationTooltip = null, ConflictTechnicalTableState? TechnicalTable = null)
{
    public string? LinkTarget { get; init; }
    public bool ShowScanLinkTarget { get; init; }
    // 勾选状态独立于行记录：记录本身保持不可变，避免绑定订阅改变行的相等值。
    public ConflictSelectionCell Selection { get; init; } = new();
    public IReadOnlyList<ConflictFile> SelectionFiles { get; init; } = [];
    public bool IsSelectableFile => Kind == ConflictRowKind.File && File is { Stamp: not null };
    public bool IsDisabled { get; init; }
    public bool IsFileIgnored { get; init; }
    public string FilePath => File is null ? "" : File.Path + (IsDisabled ? ".off" : "");
    public string DisableMenuText => IsDisabled ? UiText.Conflict_Enable : UiText.Conflict_Disable;
    public string IgnoreMenuText => IsFileIgnored ? UiText.Settings_StopIgnoring : UiText.Conflict_IgnoreFile;
    public string DeleteMenuText => UiText.Common_Delete;
    public string DeleteTooltip => UiText.Conflict_MoveToRecycleBin;
    public string StateText => Priority switch
    {
        ConflictPairPriority.NeedsReview => UiText.Conflict_StateAbnormal,
        ConflictPairPriority.CanOrganize => UiText.Conflict_StateRisk,
        ConflictPairPriority.Incomplete => UiText.Conflict_StateNotAnalyzed,
        _ => string.Empty,
    };
    public bool HasState => Priority is not null;
    public bool IsCardStart => Depth == 0;
    public bool IsProblemFileContent => OwnerKey.StartsWith("problem/", StringComparison.Ordinal)
        && Kind is ConflictRowKind.Problem or ConflictRowKind.Explanation or ConflictRowKind.File;
    public bool IsTechnicalToggle => Kind == ConflictRowKind.Technical && IsExpandable;
    public bool HasAnnotation => Annotation.Length > 0;
    public bool HasTag => Tag.Length > 0;
    public bool HasCopies => CopyCount > 0;
    public string CopiesLabel => string.Format(UiText.Conflict_OtherDuplicates, CopyCount);
    public bool IsDuplicateExplanation => Kind == ConflictRowKind.Explanation && DuplicateLink is not null;
    public string GroupLabel => GroupIndex > 0 ? string.Format(UiText.Conflict_GroupNumber, GroupIndex) : string.Empty;
    public string ExpandName => (IsExpanded ? UiText.Conflict_CollapsePrefix : UiText.Conflict_ExpandPrefix) + Title;
}

// 顺序也用于主要原因影响条目数相同时的稳定选择。
public enum ConflictProblemCategory { Corrupt, Unsupported, EntryTooLarge, Changed, Access, FileTooLarge, Budget, Unknown, Placeholder }

// ResourceType 只由收集失败资源时传入，不从错误文字推断。
public sealed record ConflictProblemReason(string Code, string? EntryName, string? Detail, ConflictProblemCategory Category,
    uint? ResourceType = null);

public sealed record ConflictProblemRow(
    string Path, bool IsWholeFile, int? IncompleteCount, string Summary, IReadOnlyList<ConflictProblemReason> Reasons,
    IReadOnlyList<string> EntryNames, bool WholeFileNeedsAttention)
{
    public FileStamp? Stamp { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string CountText => IncompleteCount is { } count ? string.Format(UiText.Conflict_IncompleteCount, count) : UiText.Conflict_CountUnknown;
    public string EntryNamesText => EntryNames.Count <= 3
        ? string.Join(UiText.Conflict_ListSeparator, EntryNames)
        : string.Format(UiText.Conflict_EntryNamesAndMore, string.Join(UiText.Conflict_ListSeparator, EntryNames.Take(3)), EntryNames.Count);
    // 整个文件未分析也由已读取的条目触发时，数量未知仍要给出条目名。
    public string DetailText => IsWholeFile && WholeFileNeedsAttention
        ? string.Format(UiText.Conflict_WholeFileNotAnalyzedEntries, EntryNamesText) : CountText + (EntryNamesText.Length > 0 ? " · " + EntryNamesText : "");
}

public sealed record ConflictRangeProblem(string Path, string Summary, string Code, string? Detail, bool IsScript = false)
{
    public string? LinkTarget { get; init; }
    public bool IsLink => Code is "source-is-reparse-point" or "reparse-point-skipped";
}

public sealed partial class ConflictResultSession
{
    internal static readonly string[] AllConflictTypes =
        ["override", "collection", "suspected", "duplicates", "script-conflict", "script-duplicate"];
    private static string TechnicalDetailTitle => UiText.Conflict_TechnicalDetails;
    private readonly HashSet<string> expandedKeys = new(StringComparer.Ordinal);
    private Lazy<IReadOnlyList<PackageConflictPairSummary>>? resourcePairs;
    private Lazy<IReadOnlyList<ScriptConflictPairSummary>>? scriptPairs;
    public IReadOnlyList<PackageConflictPairSummary> Resources => resourcePairs?.Value ?? [];
    public IReadOnlyList<ScriptConflictPairSummary> Scripts => scriptPairs?.Value ?? [];
    public IReadOnlyList<ConflictProblemRow> Problems { get; private set; } = [];
    public IReadOnlyList<ConflictRangeProblem> RangeProblems { get; private set; } = [];
    public PackageConflictScanReport? PackageReport { get; private set; }
    public ResourceContentComparisonReport? ContentReport { get; private set; }
    public ScriptModuleScanReport? ScriptReport { get; private set; }

    public void Reset()
    {
        resourcePairs = null;
        scriptPairs = null;
        Problems = [];
        RangeProblems = [];
        PackageReport = null;
        ContentReport = null;
        ScriptReport = null;
        expandedKeys.Clear();
        ResetGroups();
    }

    public void ToggleExpanded(string key)
    {
        if (!expandedKeys.Remove(key)) expandedKeys.Add(key);
    }

    public void ToggleAllGroups(IEnumerable<ConflictResultRow> visibleRows)
    {
        var keys = visibleRows.Where(row => row.IsCardStart && row.IsExpandable).Select(row => row.Key).ToArray();
        var expand = !keys.All(expandedKeys.Contains);
        foreach (var key in keys)
            if (expand) expandedKeys.Add(key); else expandedKeys.Remove(key);
    }

    public IReadOnlySet<string> GetExpandedKeysSnapshot() => new HashSet<string>(expandedKeys, StringComparer.Ordinal);

    public void Replace(PackageConflictScanReport packages, ResourceContentComparisonReport contents,
        ScriptModuleScanReport scripts, CancellationToken cancellationToken = default,
        DuplicateReport? duplicates = null,
        long? memoryBudgetBytes = null)
    {
        var (prepared, grouping, changedPaths, stampMismatches) =
            ConflictResultGrouping.BuildPackages(packages, contents, scripts, duplicates, cancellationToken, memoryBudgetBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var problems = new Dictionary<string, (bool Whole, HashSet<string> Entries, HashSet<ConflictProblemReason> Reasons)>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, bool whole, string? identity, ConflictProblemReason reason)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!problems.TryGetValue(path, out var entry)) entry = (false, new(StringComparer.Ordinal), []);
            entry.Whole |= whole;
            if (identity is not null) entry.Entries.Add(identity);
            entry.Reasons.Add(reason);
            problems[path] = entry;
        }

        foreach (var path in packages.IncompletePackagePaths)
            Add(path, true, null, new("package-index-incomplete", null, null, ConflictProblemCategory.Placeholder));
        foreach (var comparison in contents.Comparisons)
            foreach (var occurrence in comparison.Uncompared)
            {
                var issue = occurrence.Issue;
                Add(occurrence.PackagePath, false, "resource:" + comparison.Key.Tgi,
                    new(issue?.Code ?? "resource-read-unknown", comparison.Key.Tgi, issue?.Detail,
                        Classify(issue?.Code, resourceStage: issue?.Stage), comparison.Key.Type));
            }
        foreach (var path in scripts.IncompleteArchivePaths)
            Add(path, true, null, new("script-archive-incomplete", null, null, ConflictProblemCategory.Placeholder));
        foreach (var collision in scripts.Collisions)
            foreach (var occurrence in collision.Uncompared)
            {
                var issue = occurrence.Issue;
                Add(occurrence.ArchivePath, false, "script:" + occurrence.EntryName,
                    new(issue?.Code ?? "script-read-unknown", occurrence.EntryName, issue?.Detail,
                        Classify(issue?.Code, scriptStage: issue?.Stage)));
            }

        var ranges = new List<ConflictRangeProblem>();
        foreach (var excluded in grouping.ExcludedFiles)
        {
            foreach (var issue in excluded.InputIssues)
                Add(excluded.Path, excluded.FailedResources.Count == 0, null, new(issue.Code, issue.Key?.Tgi, issue.Message, ConflictProblemCategory.Unknown, issue.Key?.Type));
            foreach (var version in excluded.InvalidVersions)
                Add(excluded.Path, true, null, new("grouping-version-unstable", null, null, ConflictProblemCategory.Changed));
        }
        foreach (var issue in packages.Issues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var category = Classify(issue.Code, packageStage: issue.ReadStage);
            if (issue.Stage is PackageConflictScanIssueStage.SourceValidation or PackageConflictScanIssueStage.Discovery
                || issue.Code is "entry-metadata-failed" or "source-metadata-failed")
                ranges.Add(new(issue.Path, RangeSummary(issue.Code), issue.Code, issue.Detail ?? issue.Message) { LinkTarget = issue.LinkTarget });
            else Add(issue.Path, true, null, new(issue.Code, null, issue.Detail ?? issue.Message, category));
        }
        foreach (var issue in scripts.Issues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var category = Classify(issue.Code, scriptStage: issue.Stage);
            if (issue.Stage is ScriptArchiveIssueStage.SourceValidation or ScriptArchiveIssueStage.Discovery
                || issue.Code is "entry-metadata-failed" or "source-metadata-failed")
                ranges.Add(new(issue.Path, RangeSummary(issue.Code), issue.Code, issue.Detail ?? issue.Message, IsScript: true) { LinkTarget = issue.LinkTarget });
            else Add(issue.Path, issue.EntryName is null, issue.EntryName is null ? null : "script:" + issue.EntryName,
                new(issue.Code, issue.EntryName, issue.Detail ?? issue.Message, category));
        }

        foreach (var issue in duplicates?.Issues ?? [])
        {
            if (issue.Stage is ScanIssueStage.SourceValidation or ScanIssueStage.Discovery)
            {
                if (!ranges.Any(problem => StringComparer.OrdinalIgnoreCase.Equals(problem.Path, issue.Path) && problem.Code == issue.Code))
                    ranges.Add(new(issue.Path, RangeSummary(issue.Code), issue.Code, issue.Message) { LinkTarget = issue.LinkTarget });
            }
            else Add(issue.Path, true, null, new(issue.Code, null, issue.Message,
                issue.Code == "file-changed-during-hash" ? ConflictProblemCategory.Changed : ConflictProblemCategory.Access));
        }
        foreach (var file in stampMismatches)
            Add(file.Path, true, null, new("hash-scan-stamp-mismatch", null,
                string.Format(UiText.Conflict_HashStampMismatch, file.Size, file.LastWriteTimeUtc),
                ConflictProblemCategory.Changed));

        var mappedProblems = new List<ConflictProblemRow>(problems.Count);
        foreach (var (path, entry) in problems.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reasons = entry.Reasons.OrderBy(reason => reason.Category)
                .ThenBy(reason => reason.EntryName, StringComparer.Ordinal).ThenBy(reason => reason.Code, StringComparer.Ordinal).ToArray();
            var category = reasons.Where(reason => reason.Category != ConflictProblemCategory.Placeholder)
                .GroupBy(reason => reason.Category)
                .OrderByDescending(group => group.Select(reason => reason.EntryName ?? string.Empty).Distinct(StringComparer.Ordinal).Count())
                .ThenBy(group => group.Key).Select(group => group.Key).FirstOrDefault(ConflictProblemCategory.Unknown);
            var entryNames = reasons.Select(reason => reason.EntryName).Where(name => name is not null).Distinct(StringComparer.Ordinal).ToArray();
            var stamp = packages.ResourceInventories.FirstOrDefault(item => StringComparer.OrdinalIgnoreCase.Equals(item.Path, path))?.ScannedStamp
                ?? scripts.Collisions.SelectMany(collision => collision.ContentGroups.SelectMany(group => group.Occurrences).Concat(collision.Uncompared))
                    .FirstOrDefault(item => StringComparer.OrdinalIgnoreCase.Equals(item.ArchivePath, path))?.ArchiveStamp;
            if (stamp is null)
            {
                // 解析失败不代表文件信息不可读；固定在会话中，删除前仍按这份快照核对。
                try { stamp = new PhysicalFileSystemAccess().GetFileStamp(path); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
            mappedProblems.Add(new(path, entry.Whole, entry.Whole ? null : entry.Entries.Count, GetProblemSummary(category), reasons,
                entryNames!, entryNames!.Length > 0) { Stamp = stamp });
        }
        cancellationToken.ThrowIfCancellationRequested();
        Reset();
        PackageReport = packages;
        ContentReport = contents;
        ScriptReport = scripts;
        PreparePairSummaries(packages, contents, scripts, changedPaths);
        Problems = mappedProblems.AsReadOnly();
        RangeProblems = ranges.DistinctBy(problem => problem.IsLink
            ? problem with { Path = problem.Path.ToUpperInvariant(), IsScript = false } : problem).ToArray();
        InitializeGroups(prepared, grouping, duplicates, changedPaths, cancellationToken);
    }

    private void PreparePairSummaries(PackageConflictScanReport packages, ResourceContentComparisonReport contents,
        ScriptModuleScanReport scripts, IReadOnlySet<string> changedPaths)
    {
        // 旧接口的文件对规则与卡片分组不同。发布后的快照不能依赖扫描令牌或当前会话。
        resourcePairs = new(() => new ConflictPairSummaryBuilder().BuildPackagePairs(packages, contents)
            .Where(pair => !changedPaths.Contains(pair.FirstPath) && !changedPaths.Contains(pair.SecondPath)).ToArray());
        scriptPairs = new(() => new ConflictPairSummaryBuilder().BuildScriptPairs(scripts)
            .Where(pair => !changedPaths.Contains(pair.FirstPath) && !changedPaths.Contains(pair.SecondPath)).ToArray());
    }

    public IReadOnlyList<ConflictResultRow> BuildVisibleRows(string view, string filter,
        IReadOnlySet<string> expanded, CancellationToken cancellationToken = default,
        bool showIgnored = false, IReadOnlySet<string>? types = null, IReadOnlySet<string>? selectedPaths = null,
        PathSearch? search = null)
    {
        search ??= PathSearch.Empty;
        var rows = new List<ConflictResultRow>();
        var matchingGroups = new List<(int Rank, int Start, int Count)>();
        var includeUngroupedProblems = types is null || AllConflictTypes.All(types.Contains);
        var cards = new List<(ConflictPairPriority Priority, string Key, bool Included, int Rank, Action Build)>();
        var currentOwnerKey = string.Empty;
        var ignoredProblemKeys = Problems.Where(problem => IsFileIgnored(problem.Path))
            .Select(problem => "problem" + Identity(problem.Path.ToUpperInvariant())).ToHashSet(StringComparer.Ordinal);
        bool Add(ConflictResultRow row)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owner = row.OwnerKey.Length > 0 ? row.OwnerKey : currentOwnerKey;
            var fileIgnored = row.File is not null && IsFileIgnored(row.File.Path);
            if (fileIgnored && !showIgnored) return false;
            var open = row.IsExpandable && expanded.Contains(row.Key);
            rows.Add(row with { IsExpanded = open, Title = row.IsTechnicalToggle && open ? UiText.Conflict_Collapse : row.Title,
                OwnerKey = owner, IsFileIgnored = fileIgnored, IsIgnored = row.IsIgnored || fileIgnored || ignoredGroups.Contains(owner) || ignoredProblemKeys.Contains(owner) });
            return open;
        }
        void Technical(string key, string text) =>
            Add(new(key, ConflictRowKind.Technical, 1, text, Tooltip: text));
        void Detail(string key, Func<IEnumerable<string>> values)
        {
            if (!Add(new(key + "/technical", ConflictRowKind.Technical, 1, TechnicalDetailTitle, IsExpandable: true))) return;
            var index = 0;
            foreach (var value in values()) Technical(key + "/technical" + index++, value);
        }
        void Explanation(string owner, string text) => Add(new(owner + "/explanation", ConflictRowKind.Explanation, 1, text));
        void Card(ConflictPairPriority priority, string key, bool included, int rank, Action build) =>
            cards.Add((priority, key, included, rank, build));

        AddGroupCards(cards, Add, view, expanded, showIgnored, types, search, cancellationToken);
        var moduleGroups = Cards.SelectMany(card => card.Modules ?? []).GroupBy(module => module.ModuleName, StringComparer.Ordinal).ToArray();
        // 已出现在资源／模块卡里的失败条目，不再复制为未完成文件卡；未碰撞的失败仍保留。
        var represented = new Dictionary<string, HashSet<(string Entry, string Code)>>(StringComparer.OrdinalIgnoreCase);
        void Represent(string path, string entry, string code)
        {
            if (!represented.TryGetValue(path, out var entries)) represented[path] = entries = [];
            entries.Add((entry, code));
        }
        foreach (var matches in moduleGroups)
            foreach (var occurrence in matches.First().Uncompared) Represent(occurrence.ArchivePath, occurrence.EntryName, occurrence.Issue?.Code ?? "script-read-unknown");
        foreach (var problem in Problems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (removedPaths.Contains(problem.Path)) continue;
            var isScript = Path.GetExtension(problem.Path).Equals(".ts4script", StringComparison.OrdinalIgnoreCase);
            var reasons = problem.Reasons.Where(reason => reason.EntryName is null
                || !represented.TryGetValue(problem.Path, out var entries) || !entries.Contains((reason.EntryName, reason.Code))).ToArray();
            if (reasons.Length == 0) continue;
            var key = "problem" + Identity(problem.Path.ToUpperInvariant());
            Card(ConflictPairPriority.Incomplete, key, (view is "all" or "problems" || view == (isScript ? "scripts" : "resources"))
                && includeUngroupedProblems
                && (showIgnored || !IsFileIgnored(problem.Path)), search.Rank([problem.Path]), () =>
            {
                var file = new ConflictFile(problem.Path, problem.Stamp);
                var reasonTexts = reasons.Where(reason => reason.Category != ConflictProblemCategory.Placeholder)
                    .Select(reason => ProblemEntryText(reason.Category,
                        reason.ResourceType is { } type ? GetResourceTypeDisplayName(type) : reason.EntryName))
                    .Distinct(StringComparer.Ordinal).DefaultIfEmpty(problem.Summary).ToArray();
                Add(new(key, ConflictRowKind.Problem, 0, problem.Name, Tooltip: problem.Path,
                    Priority: ConflictPairPriority.Incomplete, Annotation: reasonTexts[0], IsIgnored: IsFileIgnored(problem.Path)));
                foreach (var (text, index) in reasonTexts.Select((text, index) => (text, index)).Skip(1))
                {
                    Add(new(key + "/reason" + index, ConflictRowKind.Explanation, 1, text));
                }
                Add(new(key + "/file" + Identity(problem.Path.ToUpperInvariant()), ConflictRowKind.File, 1, problem.Name,
                    problem.Path + "\n" + file.Metadata, Tooltip: problem.Path, File: file));
                Detail(key, () => new[] { problem.Path }.Concat(reasons.Select(reason =>
                    ProblemReasonText(reason.Code, reason.Detail, reason.Category, reason.ResourceType, reason.EntryName))));
            });
        }
        for (var index = 0; index < RangeProblems.Count; index++)
        {
            var problem = RangeProblems[index];
            if (removedPaths.Contains(problem.Path)) continue;
            var key = "range" + Identity(problem.Path.ToUpperInvariant()) + index;
            Card(ConflictPairPriority.Incomplete, key, (view is "all" or "problems" || view == (problem.IsScript ? "scripts" : "resources")
                || problem.IsLink && view is "resources" or "scripts")
                && includeUngroupedProblems && !search.IsActive, 0, () =>
            {
                if (!Add(new(key, ConflictRowKind.RangeProblem, 0, UiText.Conflict_RangeProblem, Tooltip: problem.Path,
                    Priority: ConflictPairPriority.Incomplete, IsExpandable: true))) return;
                Explanation(key, problem.Summary);
                if (problem.LinkTarget is { } target)
                    Add(new(key + "/target", ConflictRowKind.Explanation, 1, string.Format(UiText.Conflict_RealLocation, target), Tooltip: target)
                    { LinkTarget = target });
                Detail(key, () => [problem.Path, problem.Code + " · " + problem.Detail]);
            });
        }
        var groupIndex = 0;
        foreach (var card in cards.OrderBy(card => card.Priority).ThenBy(card => groupNumbers.GetValueOrDefault(card.Key, int.MaxValue)).ThenBy(card => card.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            groupIndex++;
            if (!card.Included || card.Rank < 0 || !Matches(filter, card.Priority) || !showIgnored && ignoredGroups.Contains(card.Key)) continue;
            var firstRow = rows.Count;
            currentOwnerKey = card.Key;
            card.Build();
            if (selectedPaths is not null && !rows.Skip(firstRow).Any(row =>
                row.SelectionFiles.Any(file => selectedPaths.Contains(file.Path))
                || row.IsSelectableFile && selectedPaths.Contains(row.File!.Path)))
            {
                rows.RemoveRange(firstRow, rows.Count - firstRow);
                continue;
            }
            rows[firstRow] = rows[firstRow] with { GroupIndex = groupNumbers.GetValueOrDefault(card.Key, groupIndex) };
            rows[^1] = rows[^1] with { IsCardEnd = true };
            if (search.IsActive) matchingGroups.Add((card.Rank, firstRow, rows.Count - firstRow));
        }
        return search.IsActive ? matchingGroups.OrderByDescending(group => group.Rank)
            .SelectMany(group => rows.Skip(group.Start).Take(group.Count)).ToArray() : rows.AsReadOnly();
    }

    private static bool Matches(string filter, ConflictPairPriority priority) => filter == "all"
        || filter.Split(',').Contains(priority switch
        {
            ConflictPairPriority.NeedsReview => "different",
            ConflictPairPriority.CanOrganize => "same",
            _ => "incomplete",
        }, StringComparer.Ordinal);
    private static string Identity(string text) => $"/{text.Length}:{text}";
    private static string ProblemTechnical(string? code, string? detail, ConflictProblemCategory category) =>
        GetProblemSummary(category) + " · " + code + (detail is null ? "" : " · " + detail);

    private static string ProblemEntryText(ConflictProblemCategory category, string? subject) =>
        (string.IsNullOrEmpty(subject) ? "" : subject + " · ") + GetProblemSummary(category);

    private static string ProblemReasonText(string? code, string? detail, ConflictProblemCategory category,
        uint? resourceType, string? entryName) =>
        (entryName is null ? "" : (resourceType is { } type
            ? LlamaLogicPackageIndexReader.GetResourceTypeDisplayName(type) + " · " + entryName : entryName) + " · ")
        + ProblemTechnical(code, detail, category);

    // 链接是故意不跟进去的，不是权限问题，单独说明，免得玩家以为文件夹坏了。
    private static string RangeSummary(string code) =>
        code is "source-is-reparse-point" or "reparse-point-skipped" ? UiText.Conflict_LinkNotFollowed : UiText.Conflict_RangeUnavailable;

    public static string GetProblemSummary(ConflictProblemCategory category) => category switch
    {
        ConflictProblemCategory.Corrupt => UiText.Conflict_ProblemCorrupt,
        ConflictProblemCategory.Unsupported => UiText.Conflict_ProblemUnsupported,
        ConflictProblemCategory.EntryTooLarge => UiText.Conflict_ProblemEntryTooLarge,
        ConflictProblemCategory.Changed => UiText.Conflict_ProblemChanged,
        ConflictProblemCategory.Access => UiText.Conflict_ProblemAccess,
        ConflictProblemCategory.FileTooLarge => UiText.Conflict_ProblemFileTooLarge,
        ConflictProblemCategory.Budget => UiText.Conflict_ProblemBudget,
        ConflictProblemCategory.Placeholder => UiText.Conflict_ProblemWholeFile,
        _ => UiText.Conflict_ProblemUnknown,
    };

    private static ConflictProblemCategory Classify(string? code, ResourceContentStage? resourceStage = null,
        ScriptArchiveIssueStage? scriptStage = null, PackageReadStage? packageStage = null)
    {
        if (code is PackageReadIssueCode.MagicMismatch or PackageReadIssueCode.TooSmallForHeader
            or PackageReadIssueCode.IndexOutOfBounds or PackageReadIssueCode.IndexSizeMismatch or PackageReadIssueCode.DuplicateResourceKeys
            or ResourceContentIssueCode.Corrupt or ResourceContentIssueCode.Truncated or ResourceContentIssueCode.OutOfBounds
            or ResourceContentIssueCode.LengthMismatch or ScriptArchiveIssueCode.NotZip or ScriptArchiveIssueCode.Corrupt
            or ScriptArchiveIssueCode.EntryCorrupt) return ConflictProblemCategory.Corrupt;
        if (code is PackageReadIssueCode.UnsupportedVersion or PackageReadIssueCode.UnsupportedIndexVersion
            or ResourceContentIssueCode.UnsupportedCompression or ResourceContentIssueCode.Deleted
            or ScriptArchiveIssueCode.Zip64Unsupported or ScriptArchiveIssueCode.PycUnsupported
            or ScriptArchiveIssueCode.PycStale or ScriptArchiveIssueCode.PycTimestampUnknown) return ConflictProblemCategory.Unsupported;
        if (code is ResourceContentIssueCode.StoredSizeExceedsLimit or ResourceContentIssueCode.DecompressedSizeExceedsLimit
            or ScriptArchiveIssueCode.EntrySizeExceedsLimit) return ConflictProblemCategory.EntryTooLarge;
        if (resourceStage == ResourceContentStage.Stability || scriptStage == ScriptArchiveIssueStage.Stability
            || packageStage == PackageReadStage.Stability || code is ResourceContentIssueCode.ChangedSinceScan
                or ResourceContentIssueCode.ChangedDuringRead or PackageReadIssueCode.ChangedDuringRead or ScriptArchiveIssueCode.ChangedDuringRead)
            return ConflictProblemCategory.Changed;
        if (resourceStage == ResourceContentStage.Access || scriptStage == ScriptArchiveIssueStage.Access
            || packageStage == PackageReadStage.Access || code is PackageReadIssueCode.AccessFailed or PackageReadIssueCode.NotFound
                or PackageReadIssueCode.PathInvalid or ResourceContentIssueCode.AccessFailed or ScriptArchiveIssueCode.AccessFailed)
            return ConflictProblemCategory.Access;
        if (code is PackageReadIssueCode.TooLarge or PackageReadIssueCode.ResourceCountExceedsLimit
            or ScriptArchiveIssueCode.TooLarge or ScriptArchiveIssueCode.EntryCountExceedsLimit) return ConflictProblemCategory.FileTooLarge;
        if (resourceStage == ResourceContentStage.Budget || scriptStage == ScriptArchiveIssueStage.Budget
            || code is ResourceContentIssueCode.BudgetExhausted or ScriptArchiveIssueCode.BudgetExhausted) return ConflictProblemCategory.Budget;
        return ConflictProblemCategory.Unknown;
    }

    public static string GetResourceTypeDisplayName(uint type) => type switch
    {
        // 未分析摘要按资源类别合并原因，使用简短的类别名称。
        0x034AEECB => UiText.Conflict_ResourceCasPart,
        0x545AC67A => UiText.Conflict_ResourceDataTable,
        0xC0DB5AE7 => UiText.Conflict_ResourceObjectDefinition,
        0x319E4F1D => UiText.Conflict_ResourceObjectCatalog,
        0x00B2D882 or 0x2BC04EDF or 0x3453CF95 or 0xBA856C78 or 0x2F7D0004 or 0x2F7D0006 => UiText.Conflict_ResourceImage,
        0x220557DA => UiText.Conflict_ResourceStringTable,
        _ when LlamaLogicPackageIndexReader.IsTuningType(type) => UiText.Conflict_ResourceTuning,
        _ => UiText.Conflict_UnknownResource,
    };
}
