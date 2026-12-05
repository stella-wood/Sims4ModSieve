using System.IO;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Tray;

namespace Sims4ModSieve.Desktop.ViewModels;

internal enum HealthRunState { Initial, Scanning, Complete, Cancelled, Failed }

internal sealed class HealthResultSession
{
    private readonly List<(HealthGroupHeader Header, HealthFindingRow[] Findings)> groups = [];
    private readonly HashSet<string> selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    public bool IsMultiSelect { get; private set; }
    public int SelectedCount => selectedPaths.Count;
    public IReadOnlyList<HealthIssue> SelectedIssues => Report?.Issues.Where(issue => selectedPaths.Contains(issue.Path))
        .DistinctBy(issue => issue.Path, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];

    private string[] sourceRoots = [];
    private bool trayExpanded;
    private IReadOnlyList<HealthTrayEntryRow> trayEntries = [];
    private IReadOnlyList<HealthTrayNotice> trayNotices = [];
    private IReadOnlySet<string> sourceWarnings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> ignoredGroups = new(StringComparer.Ordinal);
    private readonly HashSet<string> ignoredFindings = new(StringComparer.Ordinal);
    private readonly HashSet<string> ignoredFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> removedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> disabledPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RecycleBinItem> deletedDirectories = new(StringComparer.Ordinal);

    public bool HasCompletedScan { get; set; }
    public HealthRunState State { get; set; }
    public string Status { get; set; } = "尚未检查";
    public HealthCheckReport? Report { get; private set; }
    public IReadOnlyList<object> Rows { get; private set; } = [];
    public IReadOnlyList<HealthSectionLink> Sections { get; private set; } = CreateSections([]);

    private static IReadOnlyList<HealthSectionLink> CreateSections(IReadOnlyList<object> rows)
    {
        var visible = rows.OfType<HealthSectionHeader>().Select(header => header.Title).ToHashSet(StringComparer.Ordinal);
        return new[]
        {
            new HealthSectionLink("文件结构", "M3,2 V12 M3,5 H8 M3,12 H8 M9,3 H14 V7 H9 Z M9,10 H14 V14 H9 Z", visible.Contains("文件结构")),
            new HealthSectionLink("无法读取", "M3,1 H10 L13,4 V15 H3 Z M10,1 V4 H13 M8,6.5 V10.5 M8,12.3 V13", visible.Contains("无法读取")),
            new HealthSectionLink("下载与压缩包", "M2,6 H14 V14 H2 Z M1,3 H15 V6 H1 Z M8,8 V12 M6,10 L8,12 L10,10", visible.Contains("下载与压缩包")),
            new HealthSectionLink("游戏缓存", "M1,4 H12 V14 H1 Z M4,4 V1 H15 V11 H12 M2,13 L5,9 L7,11 L9,8 L11,12", visible.Contains("游戏缓存")),
            new HealthSectionLink("环境", "M1,2 H15 V11 H1 Z M8,11 V14 M4,14 H12 M5,6.5 L7,8.5 L11,4.5", visible.Contains("环境")),
            new HealthSectionLink("Tray 检测", "M1.5,8 L8,2 L14.5,8 M3.5,6.5 V14 H12.5 V6.5 M6.5,14 V10 H9.5 V14", visible.Contains("Tray 检测")),
        };
    }
    public HealthIssueSeverity? SeverityFilter { get; private set; }
    public bool ShowIgnored { get; private set; }
    public string ActionStatus { get; set; } = "";

    public void ReplaceReport(HealthCheckReport report, IReadOnlySet<string> unavailableSources)
    {
        Report = report;
        trayEntries = report.Tray?.Entries.Select(entry => new HealthTrayEntryRow(entry,
            entry.References.Where(reference => reference.Match.Supply == TrayReferenceSupply.PossiblyMissing)
                .Select(reference => reference.Reference).ToArray()))
            .Where(entry => entry.Missing.Count > 0).ToArray() ?? [];
        trayNotices = report.Tray is { } tray ? GetTrayNotices(tray) : [];
        deletedDirectories.Clear();
        sourceWarnings = unavailableSources;
        groups.Clear();
        foreach (var group in report.Issues.GroupBy(issue => (issue.Severity, issue.Kind))
            .OrderBy(group => group.Key.Severity).ThenBy(group => group.Key.Kind))
        {
            var title = group.Key switch
            {
                (HealthIssueSeverity.Abnormal, HealthIssueKind.ExcessiveDepth) => "脚本层级过深",
                (HealthIssueSeverity.Risk, HealthIssueKind.ExcessiveDepth) => "package 层级过深",
                (_, HealthIssueKind.DamagedFile) => "文件损坏",
                (_, HealthIssueKind.DownloadResidue) => "下载残留",
                (_, HealthIssueKind.UnextractedArchive) => "未解压压缩包",
                (_, HealthIssueKind.EmptyDirectory) => "空文件夹",
                (_, HealthIssueKind.ScanScope) => "检查范围问题",
                (_, HealthIssueKind.OneDriveSource) => "OneDrive 同步范围",
                (_, HealthIssueKind.ThumbnailCache) => "缩略图缓存",
                (_, HealthIssueKind.EmptyPackage) => "没有资源的 package",
                (_, HealthIssueKind.EmptyScript) => "空脚本压缩包",
                _ => "文件读取未完成",
            };
            var byLocation = group.Key.Kind is HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope;
            foreach (var card in group.GroupBy(issue => byLocation ? issue.Path : "", StringComparer.OrdinalIgnoreCase))
            {
                var count = card.Count();
                var number = groups.Count + 1;
                var findings = card.Select((issue, index) => new HealthFindingRow(issue, index == count - 1)).ToArray();
                var header = new HealthGroupHeader(group.Key.Kind, group.Key.Severity, title, number, count);
                groups.Add((byLocation ? header with { Reasons = ReasonsOf(findings) } : header, findings));
            }
        }
        RebuildRows();
    }

    public bool Contains(HealthIssue issue) => Report?.Issues.Any(item => ReferenceEquals(item, issue)) == true
        && !removedPaths.Contains(issue.Path);

    public void SetIgnoredFiles(IEnumerable<string> paths)
    {
        ignoredFiles.Clear();
        ignoredFiles.UnionWith(paths);
        RebuildRows();
    }

    public void ToggleShowIgnored() { ShowIgnored = !ShowIgnored; RebuildRows(); }

    public void ToggleIgnored(object target)
    {
        var (set, key) = target switch
        {
            HealthGroupHeader header when groups.Any(group => group.Header.Key == header.Key) => (ignoredGroups, header.Key),
            HealthIssue issue when Contains(issue) => (ignoredFindings, FindingKey(issue)),
            _ => (ignoredFindings, ""),
        };
        if (key.Length == 0) return;
        if (!set.Remove(key)) set.Add(key);
        RebuildRows();
    }

    public bool IsIgnored(HealthIssue issue) => ignoredFiles.Contains(issue.Path) || ignoredFindings.Contains(FindingKey(issue));
    public string CurrentPath(HealthIssue issue) => disabledPaths.GetValueOrDefault(issue.Path, issue.Path);

    public void ApplyDeletedPaths(IEnumerable<string> paths) { removedPaths.UnionWith(paths); RebuildRows(); }

    public void ApplyRestoredPaths(IEnumerable<string> paths) { removedPaths.ExceptWith(paths); RebuildRows(); }

    public void ApplyDeletedDirectoryRecords(IEnumerable<DeletedFileRecord> records)
    {
        foreach (var record in records)
        {
            if (record.Item.TargetKind != FileActionTargetKind.EmptyDirectory || record.Item.DirectoryIdentity is null
                || Report?.Issues.Any(issue => issue.Kind == HealthIssueKind.EmptyDirectory
                    && issue.TargetKind == HealthTargetKind.Directory && issue.DirectoryIdentity == record.Item.DirectoryIdentity
                    && StringComparer.OrdinalIgnoreCase.Equals(issue.Path, record.Item.OriginalPath)) != true) continue;
            deletedDirectories[record.Id] = record.Item;
            removedPaths.Add(record.Item.OriginalPath);
        }
        RebuildRows();
    }

    public bool MatchesDeletedDirectory(DeletedFileRecord record, FileIdentity? identity) => identity is not null
        && deletedDirectories.TryGetValue(record.Id, out var deleted) && identity == deleted.DirectoryIdentity
        && record.Item.DirectoryIdentity == identity && record.Item.TargetKind == FileActionTargetKind.EmptyDirectory
        && StringComparer.OrdinalIgnoreCase.Equals(record.Item.OriginalPath, deleted.OriginalPath)
        && record.Item.AbsolutePidl.AsSpan().SequenceEqual(deleted.AbsolutePidl)
        && removedPaths.Contains(deleted.OriginalPath);

    public bool MatchesOriginalFile(string path, FileStamp stamp) => Report?.Issues.Any(issue =>
        StringComparer.OrdinalIgnoreCase.Equals(issue.Path, path) && issue.Stamp == stamp) == true;

    public void SetDisabledFiles(IEnumerable<(string Path, string DisabledPath, FileStamp Stamp)> files)
    {
        disabledPaths.Clear();
        foreach (var file in files)
            if (Report?.Issues.Any(issue => StringComparer.OrdinalIgnoreCase.Equals(issue.Path, file.Path) && issue.Stamp == file.Stamp) == true)
                disabledPaths[file.Path] = file.DisabledPath;
        RebuildRows();
    }

    private static string FindingKey(HealthIssue issue) => issue.Code + "/" + issue.Path.ToUpperInvariant();

    public bool UpdateSourceWarnings(IReadOnlySet<string> paths)
    {
        if (sourceWarnings.SetEquals(paths)) return false;
        sourceWarnings = paths;
        RebuildRows();
        return true;
    }

    public bool SelectSeverity(HealthIssueSeverity? severity)
    {
        if (SeverityFilter == severity) return false;
        SeverityFilter = severity;
        RebuildRows();
        return true;
    }

    public HealthGroupHeader? ToggleExpanded(HealthGroupHeader header)
    {
        if (header.IsFlatCard || !Rows.Any(row => ReferenceEquals(row, header))) return null;
        var index = header.GroupIndex - 1;
        var group = groups[index];
        groups[index] = (group.Header with { IsExpanded = !header.IsExpanded }, group.Findings);
        RebuildRows();
        return Rows.OfType<HealthGroupHeader>().FirstOrDefault(row => row.GroupIndex == header.GroupIndex);
    }

    public void SetMultiSelect(bool value)
    {
        IsMultiSelect = value;
        if (!value) selectedPaths.Clear();
        SyncSelectionRows();
    }

    public bool IsSelected(HealthIssue issue) => IsMultiSelect && selectedPaths.Contains(issue.Path);

    public void SetSelected(HealthFindingRow row, bool selected)
    {
        if (!IsMultiSelect || !row.IsSelectableFile || !Rows.Any(current => ReferenceEquals(current, row))) return;
        if (selected) selectedPaths.Add(row.Issue.Path); else selectedPaths.Remove(row.Issue.Path);
        SyncSelectionRows();
    }

    public void DeselectPaths(IEnumerable<string> paths)
    {
        selectedPaths.ExceptWith(paths);
        SyncSelectionRows();
    }

    private void SyncSelectionRows()
    {
        foreach (var (_, findings) in groups)
            foreach (var row in findings) row.Selection.IsSelected = selectedPaths.Contains(row.Issue.Path);
    }

    public void CaptureSources(IEnumerable<string> paths) => sourceRoots = paths
        .Select(Path.TrimEndingDirectorySeparator).OrderByDescending(path => path.Length).ToArray();

    private string RelativePath(string path)
    {
        var root = sourceRoots.FirstOrDefault(root => StringComparer.OrdinalIgnoreCase.Equals(root, path)
            || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        return root is null ? path : Path.GetRelativePath(root, path);
    }

    public void ToggleTrayExpanded()
    {
        trayExpanded = !trayExpanded;
        RebuildRows();
    }

    private static int SectionOf(HealthIssueKind kind) => kind switch
    {
        HealthIssueKind.DamagedFile or HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope => 0,
        HealthIssueKind.ExcessiveDepth or HealthIssueKind.EmptyDirectory or HealthIssueKind.EmptyPackage or HealthIssueKind.EmptyScript => 1,
        HealthIssueKind.DownloadResidue or HealthIssueKind.UnextractedArchive => 2,
        HealthIssueKind.ThumbnailCache => 3,
        HealthIssueKind.OneDriveSource => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private void RebuildRows()
    {
        var rows = new List<object>();
        var selectablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (header, allFindings) in groups)
        {
            if (SeverityFilter is { } severity && header.Severity != severity) continue;
            var groupIgnored = ignoredGroups.Contains(header.Key);
            if (groupIgnored && !ShowIgnored) continue;
            var findings = allFindings.Where(row => !removedPaths.Contains(row.Issue.Path)
                && (ShowIgnored || !IsIgnored(row.Issue))).Select(row => row with
                {
                    IsIgnored = groupIgnored || IsIgnored(row.Issue),
                    IsFileIgnored = IsIgnored(row.Issue),
                    IsDisabled = disabledPaths.ContainsKey(row.Issue.Path),
                    CurrentPath = CurrentPath(row.Issue),
                    DisplayPath = RelativePath(CurrentPath(row.Issue)),
                }).ToArray();
            selectablePaths.UnionWith(findings.Where(row => row.IsSelectableFile).Select(row => row.Issue.Path));
            var hasDuplicates = findings.Length != allFindings.Length;
            if (findings.Length == 0) continue;
            var count = findings.Select(row => row.Issue.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var currentHeader = header with
            {
                IsIgnored = groupIgnored, Count = count,
                SizeText = header.Kind == HealthIssueKind.ThumbnailCache && findings[0].Issue.Size is { } size
                    ? DuplicateGroupViewModel.FormatBytes(size) : null,
            };
            if (header.IsFlatCard)
            {
                // 未分析的卡片按位置平铺：卡头列全部原因，下面只放这一个位置
                rows.Add(currentHeader with { Reasons = ReasonsOf(findings) });
                rows.Add(findings[0] with { IsCardEnd = true });
                continue;
            }
            rows.Add(currentHeader);
            if (!header.IsExpanded) continue;
            rows.AddRange(findings);
            if (hasDuplicates && !findings[^1].IsCardEnd)
                rows[^1] = findings[^1] with { IsCardEnd = true };
        }
        // 只重新安排显示顺序，组号、展开定位和忽略键继续指向原始组。
        var sections = new[] { "无法读取", "文件结构", "下载与压缩包", "游戏缓存", "环境" };
        var projected = new List<object>();
        for (var section = 0; section < sections.Length; section++)
        {
            var groupRows = new List<object>();
            var include = false;
            foreach (var row in rows)
            {
                if (row is HealthGroupHeader header) include = SectionOf(header.Kind) == section;
                if (include) groupRows.Add(row);
            }
            if (groupRows.Count == 0) continue;
            projected.Add(new HealthSectionHeader(sections[section], groupRows.OfType<HealthGroupHeader>().Count(), projected.Count > 0));
            projected.AddRange(groupRows);
        }
        var showTrayEntries = trayEntries.Count > 0 && SeverityFilter is null or HealthIssueSeverity.Risk;
        var showTrayNotices = trayNotices.Count > 0 && SeverityFilter is null or HealthIssueSeverity.Incomplete;
        if (showTrayEntries || showTrayNotices)
        {
            projected.Add(new HealthSectionHeader("Tray 检测", 1, projected.Count > 0));
            projected.Add(new HealthTrayHeader(showTrayEntries ? trayEntries.Count : 0, trayExpanded,
                showTrayEntries ? HealthIssueSeverity.Risk : HealthIssueSeverity.Incomplete));
            if (showTrayEntries && trayExpanded) projected.AddRange(trayEntries);
            if (showTrayNotices) projected.AddRange(trayNotices);
        }
        selectedPaths.IntersectWith(selectablePaths);
        SyncSelectionRows();
        Rows = projected;
        Sections = CreateSections(Rows);
    }

    private static IReadOnlyList<HealthTrayNotice> GetTrayNotices(TrayCcReport tray)
    {
        if (tray.FolderReadFailed) return [new("无法读取Tray文件夹")];
        var notices = new List<HealthTrayNotice>();
        if (tray.UnknownEntryCount > 0)
        {
            var reasons = new List<string>();
            if (!tray.ModsComplete) reasons.Add("Mods 读取不完整");
            var gameReason = tray.GameInfo switch
            {
                TrayGameInfo.Unavailable => "没有游戏本体信息",
                TrayGameInfo.Incomplete => "游戏本体信息读取不完整",
                TrayGameInfo.Disabled => "设置里已关闭游戏本体信息",
                _ => null,
            };
            if (gameReason is not null) reasons.Add(gameReason);
            notices.Add(new($"{tray.UnknownEntryCount} 个条目暂时没法判断（{string.Join("、", reasons)}）"));
        }
        var failed = tray.Entries.Count(entry => entry.Entry.Status == TrayReadStatus.Failed);
        var unsupported = tray.Entries.Count(entry => entry.Entry.Status == TrayReadStatus.Unsupported);
        if (failed + unsupported > 0)
        {
            var counts = new List<string>();
            if (failed > 0) counts.Add($"{failed} 个读取失败");
            if (unsupported > 0) counts.Add($"{unsupported} 个暂不支持");
            notices.Add(new(string.Join(" · ", counts)));
        }
        return notices;
    }

    private static string[] ReasonsOf(IEnumerable<HealthFindingRow> findings) => findings
        .Select(row => string.IsNullOrEmpty(row.Issue.EntryName) ? row.Issue.Summary : $"{row.Issue.EntryName} · {row.Issue.Summary}")
        .Distinct(StringComparer.Ordinal).ToArray();
}

public sealed record HealthSectionLink(string Title, string Icon, bool IsAvailable);

public sealed record HealthSectionHeader(string Title, int Count, bool HasDivider)
{
    public string ItemCountText => $"{Count} 项";
}

public sealed record HealthTrayHeader(int Count = 0, bool IsExpanded = false, HealthIssueSeverity Severity = HealthIssueSeverity.Risk)
{
    public string Key => "health/tray";
    public string Title => "可能缺少 CC 或资料片";
    public string ItemCountText => $"{Count} 条目";
    public string ExpandName => (IsExpanded ? "收起 " : "展开 ") + "Tray " + Title;
}
public sealed record HealthTrayNotice(string Text);

public sealed record HealthTrayEntryRow(TrayCheckedEntry CheckedEntry, IReadOnlyList<TrayReference> Missing)
{
    public bool IsExpanded { get; set; }
    public string Name => CheckedEntry.Entry.Name;
    public string Type => CheckedEntry.Entry.Type switch
    {
        TrayEntryType.Household => "家庭",
        TrayEntryType.Lot => "地块",
        TrayEntryType.Room => "房间",
        _ => "未知类型",
    };
    public string Summary => $"{Missing.Count} 项可能缺少 CC 或未安装的资料片";
    public IEnumerable<string> Details
    {
        get
        {
            foreach (var reference in Missing)
            {
                var kind = reference.Kind switch
                {
                    TrayReferenceKind.Clothing => "衣服",
                    TrayReferenceKind.GeneticPart => "捏脸部件",
                    TrayReferenceKind.FaceModifier => "捏脸调整",
                    TrayReferenceKind.SkinTone => "肤色",
                    _ => "物品",
                };
                yield return $"{kind} · 0x{reference.Instance:X16} · {reference.Count} 次";
            }
            if (CheckedEntry.UnconfirmedCount > 0)
                yield return $"{CheckedEntry.UnconfirmedCount} 项引用的字段尚未确认";
            if (CheckedEntry.Entry.Type == TrayEntryType.Lot)
                yield return "墙纸、地板等建筑材质暂不检查";
        }
    }
}

public sealed record HealthGroupHeader(HealthIssueKind Kind, HealthIssueSeverity Severity, string Title,
    int GroupIndex, int Count, bool IsExpanded = false, IReadOnlyList<string>? Reasons = null)
{
    public bool IsIgnored { get; init; }
    public string? SizeText { get; init; }
    public string IgnoreMenuText => IsIgnored ? "取消整组忽略" : "忽略整组";
    public string Key => $"health/{GroupIndex}";
    /// <summary>未分析（读取未完成、检查范围问题）按位置平铺显示，不折叠。</summary>
    public bool IsFlatCard => Kind is HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope;
    public string? MainReason => Reasons?.FirstOrDefault();
    public IEnumerable<string> AdditionalReasons => Reasons?.Skip(1) ?? [];
    public string GroupLabel => $"第 {GroupIndex} 组";
    public string ExpandName => (IsExpanded ? "收起 " : "展开 ") + GroupLabel + " " + Title + " " + SeverityLabel;
    public string ItemCountText => SizeText ?? $"{Count} " + (Kind == HealthIssueKind.EmptyDirectory ? "文件夹"
        : Kind is HealthIssueKind.OneDriveSource or HealthIssueKind.ScanScope ? "项" : "文件");
    public string SeverityLabel => Severity switch
    {
        HealthIssueSeverity.Abnormal => "异常",
        HealthIssueSeverity.Risk => "有隐患",
        HealthIssueSeverity.NoEffect => "不影响",
        _ => "未分析",
    };
}

public sealed record HealthFindingRow(HealthIssue Issue, bool IsCardEnd)
{
    public ConflictSelectionCell Selection { get; init; } = new();
    public bool IsSelectableFile => Issue.TargetKind == HealthTargetKind.File
        && (Path.GetExtension(Issue.Path).ToLowerInvariant() is ".package" or ".ts4script"
            || Issue.Kind is HealthIssueKind.DownloadResidue or HealthIssueKind.UnextractedArchive);
    public bool IsIgnored { get; init; }
    public bool IsDisabled { get; init; }
    public bool IsFileIgnored { get; init; }
    public string CurrentPath { get; init; } = Issue.Path;
    public string DisplayPath { get; init; } = Issue.Path;
    public string IgnoreMenuText => IsFileIgnored ? "取消忽略" : "忽略";
    public string DisableMenuText => IsDisabled ? "启用" : "禁用";
    public bool CanOfferFileActions => Issue.TargetKind == HealthTargetKind.File;
    public bool CanOfferIgnore => Issue.TargetKind != HealthTargetKind.Directory;
    public bool CanOfferDelete => CanOfferFileActions
        || Issue.TargetKind == HealthTargetKind.Directory && Issue.Kind == HealthIssueKind.EmptyDirectory;
    public string StateText => IsDisabled ? "已禁用" : IsIgnored ? "已忽略" : "";
    public bool HasSummary => !IsFlatCard;
    public bool IsFlatCard => Issue.Kind is HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope;
    public string FileName { get; } = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Issue.Path));
}
