using System.IO;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Tray;

namespace Sims4ModSieve.Desktop.ViewModels;

internal enum HealthRunState { Initial, Scanning, Complete, Cancelled, Failed }

internal sealed class HealthResultSession
{
    private readonly List<(HealthGroupHeader Header, HealthFindingRow[] Findings)> groups = [];
    private readonly List<HealthStatusRow> statusRows = [];
    private readonly HashSet<string> selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    public bool IsMultiSelect { get; private set; }
    public int SelectedCount => selectedPaths.Count;
    public IReadOnlyList<HealthIssue> SelectedIssues => Report?.Issues.Where(issue => selectedPaths.Contains(issue.Path))
        .DistinctBy(issue => issue.Path, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];

    private bool trayExpanded;
    private HealthTrayEntryRow[] trayEntries = [];
    private IReadOnlyList<HealthTrayNotice> trayNotices = [];
    private bool showTrayNoGameInfo;
    private bool trayFolderReadFailed;
    private IReadOnlySet<string> sourceWarnings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> ignoredGroups = new(StringComparer.Ordinal);
    private readonly HashSet<string> ignoredFindings = new(StringComparer.Ordinal);
    private readonly HashSet<string> ignoredFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> removedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> disabledPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RecycleBinItem> deletedDirectories = new(StringComparer.Ordinal);

    public bool HasCompletedScan { get; set; }
    public HealthRunState State { get; set; }
    public string Status { get; set; } = UiText.Health_NotChecked;
    public HealthCheckReport? Report { get; private set; }
    public IReadOnlyList<object> Rows { get; private set; } = [];
    public IReadOnlyList<HealthSectionLink> Sections { get; private set; } = CreateSections([]);

    internal static readonly HealthIssueSeverity[] AllSeverities =
        [HealthIssueSeverity.Abnormal, HealthIssueSeverity.Risk, HealthIssueSeverity.NoEffect, HealthIssueSeverity.Incomplete];

    internal static readonly string[] AllSections =
        [UiText.Health_SectionStructure, UiText.Health_SectionUnreadable, UiText.Health_SectionArchive, UiText.Health_SectionCache, UiText.Health_SectionEnvironment, UiText.Health_SectionTray];

    private readonly HashSet<HealthIssueSeverity> selectedSeverities = [.. AllSeverities];
    private readonly HashSet<string> selectedSections = new(AllSections, StringComparer.Ordinal);

    private static IReadOnlyList<HealthSectionLink> CreateSections(IReadOnlyList<object> rows)
    {
        var visible = rows.OfType<HealthSectionHeader>().Select(header => header.Title).ToHashSet(StringComparer.Ordinal);
        return new[]
        {
            new HealthSectionLink(UiText.Health_SectionStructure, "M3,2 V12 M3,5 H8 M3,12 H8 M9,3 H14 V7 H9 Z M9,10 H14 V14 H9 Z", visible.Contains(UiText.Health_SectionStructure)),
            new HealthSectionLink(UiText.Health_SectionUnreadable, "M3,1 H10 L13,4 V15 H3 Z M10,1 V4 H13 M8,6.5 V10.5 M8,12.3 V13", visible.Contains(UiText.Health_SectionUnreadable)),
            new HealthSectionLink(UiText.Health_SectionArchive, "M2,6 H14 V14 H2 Z M1,3 H15 V6 H1 Z M8,8 V12 M6,10 L8,12 L10,10", visible.Contains(UiText.Health_SectionArchive)),
            new HealthSectionLink(UiText.Health_SectionCache, "M1,4 H12 V14 H1 Z M4,4 V1 H15 V11 H12 M2,13 L5,9 L7,11 L9,8 L11,12", visible.Contains(UiText.Health_SectionCache)),
            new HealthSectionLink(UiText.Health_SectionEnvironment, "M1,2 H15 V11 H1 Z M8,11 V14 M4,14 H12 M5,6.5 L7,8.5 L11,4.5", visible.Contains(UiText.Health_SectionEnvironment)),
            new HealthSectionLink(UiText.Health_SectionTray, "M1.5,8 L8,2 L14.5,8 M3.5,6.5 V14 H12.5 V6.5 M6.5,14 V10 H9.5 V14", visible.Contains(UiText.Health_SectionTray)),
        };
    }
    public bool IncludeAllSeverities => selectedSeverities.Count == AllSeverities.Length;
    public bool IncludeAllSections => selectedSections.Count == AllSections.Length;
    public bool HasSeverity(HealthIssueSeverity severity) => selectedSeverities.Contains(severity);
    public bool HasSection(string section) => selectedSections.Contains(section);
    public bool IsSingleSeverity(HealthIssueSeverity severity) => selectedSeverities.Count == 1 && selectedSeverities.Contains(severity);
    public bool ShowIgnored { get; private set; }
    public string ActionStatus { get; set; } = "";

    public void ReplaceReport(HealthCheckReport report, IReadOnlySet<string> unavailableSources)
    {
        Report = report;
        trayFolderReadFailed = report.Tray?.FolderReadFailed == true;
        showTrayNoGameInfo = report.Tray is { FolderReadFailed: false } trayForGameInfo
            && trayForGameInfo.GameInfo != TrayGameInfo.Available;
        trayEntries = report.Tray is { FolderReadFailed: false, GameInfo: TrayGameInfo.Available } availableTray
            ? availableTray.Entries.Select(entry => new HealthTrayEntryRow(entry,
                entry.References.Where(reference => reference.Match.Supply == TrayReferenceSupply.PossiblyMissing)
                    .Select(reference => reference.Reference).ToArray()))
                .Where(entry => entry.Missing.Count > 0).ToArray()
            : [];
        trayNotices = report.Tray is { } tray ? GetTrayNotices(tray) : [];
        deletedDirectories.Clear();
        sourceWarnings = unavailableSources;
        groups.Clear();
        statusRows.Clear();
        var groupedIssues = new List<HealthIssue>();
        foreach (var issue in report.Issues)
        {
            if (TryCreateStatusRow(issue) is { } statusRow) statusRows.Add(statusRow);
            else groupedIssues.Add(issue);
        }
        foreach (var group in groupedIssues.GroupBy(issue => (issue.Severity, issue.Kind))
            .OrderBy(group => group.Key.Severity)
            .ThenBy(group => group.Key.Kind == HealthIssueKind.ScriptNotLoadable ? HealthIssueKind.DamagedFile : group.Key.Kind)
            .ThenBy(group => group.Key.Kind))
        {
            var title = group.Key switch
            {
                (HealthIssueSeverity.Abnormal, HealthIssueKind.ExcessiveDepth) => UiText.Health_GroupScriptTooDeep,
                (HealthIssueSeverity.Risk, HealthIssueKind.ExcessiveDepth) => UiText.Health_GroupPackageTooDeep,
                (_, HealthIssueKind.DamagedFile) => UiText.Health_GroupDamagedFile,
                (_, HealthIssueKind.ScriptNotLoadable) => UiText.Health_GroupScriptNotLoadable,
                (_, HealthIssueKind.DownloadResidue) => UiText.Health_GroupDownloadResidue,
                (_, HealthIssueKind.UnextractedArchive) => UiText.Health_GroupUnextractedArchive,
                (_, HealthIssueKind.EmptyDirectory) => UiText.Health_GroupEmptyFolder,
                (_, HealthIssueKind.ScanScope) => UiText.Health_GroupFileReadIncomplete,
                (_, HealthIssueKind.OnlineOnlyFile) => UiText.Health_GroupOnlineOnlyFile,
                (_, HealthIssueKind.OneDriveSource) => UiText.Health_GroupOneDriveScope,
                (_, HealthIssueKind.ThumbnailCache) => UiText.Health_GroupThumbnailCache,
                (_, HealthIssueKind.EmptyPackage) => UiText.Health_GroupEmptyPackage,
                (_, HealthIssueKind.EmptyScript) => UiText.Health_GroupEmptyScript,
                _ => UiText.Health_GroupFileReadIncomplete,
            };
            var note = group.Key switch
            {
                (HealthIssueSeverity.Risk, HealthIssueKind.ExcessiveDepth) => string.Format(UiText.Health_DepthLimitNote, group.First().PackageDepthLimit),
                (HealthIssueSeverity.Abnormal, HealthIssueKind.ExcessiveDepth) => string.Format(UiText.Health_DepthLimitNote, HealthCheckService.MaxScriptDepth),
                _ => null,
            };
            var tooltip = group.Key.Kind == HealthIssueKind.EmptyDirectory ? UiText.Health_EmptyFolderTooltip : null;
            var card = group.ToArray();
            var count = card.Select(issue => issue.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var number = groups.Count + 1;
            var findings = card.Select((issue, index) => new HealthFindingRow(issue, index == card.Length - 1)).ToArray();
            var header = new HealthGroupHeader(group.Key.Kind, group.Key.Severity, title, number, count)
            {
                Note = note,
                Tooltip = tooltip,
            };
            groups.Add((header, findings));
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
        if (severity is null) return SetAllSeverities(true);
        if (selectedSeverities.Count == 1 && selectedSeverities.Contains(severity.Value)) return false;
        selectedSeverities.Clear();
        selectedSeverities.Add(severity.Value);
        RebuildRows();
        return true;
    }

    public bool SetAllSeverities(bool included)
    {
        if (included)
        {
            if (IncludeAllSeverities) return false;
            selectedSeverities.UnionWith(AllSeverities);
        }
        else
        {
            if (selectedSeverities.Count == 0) return false;
            selectedSeverities.Clear();
        }
        RebuildRows();
        return true;
    }

    public bool SetSeverity(HealthIssueSeverity severity, bool included)
    {
        var changed = included ? selectedSeverities.Add(severity) : selectedSeverities.Remove(severity);
        if (!changed) return false;
        RebuildRows();
        return true;
    }

    public bool SetAllSections(bool included)
    {
        if (included)
        {
            if (IncludeAllSections) return false;
            selectedSections.UnionWith(AllSections);
        }
        else
        {
            if (selectedSections.Count == 0) return false;
            selectedSections.Clear();
        }
        RebuildRows();
        return true;
    }

    public bool SetSection(string section, bool included)
    {
        if (!AllSections.Contains(section, StringComparer.Ordinal)) return false;
        var changed = included ? selectedSections.Add(section) : selectedSections.Remove(section);
        if (!changed) return false;
        RebuildRows();
        return true;
    }

    public bool HasExpandableGroups => Rows.OfType<HealthGroupHeader>().Any()
        || Rows.OfType<HealthTrayHeader>().Any(header => header.Count > 0);

    public bool AreAllVisibleGroupsExpanded => HasExpandableGroups
        && Rows.OfType<HealthGroupHeader>().All(header => header.IsExpanded)
        && Rows.OfType<HealthTrayHeader>().Where(header => header.Count > 0).All(header => header.IsExpanded);

    public HealthGroupHeader? ToggleExpanded(HealthGroupHeader header)
    {
        if (!Rows.Any(row => ReferenceEquals(row, header))) return null;
        var index = header.GroupIndex - 1;
        var group = groups[index];
        groups[index] = (group.Header with { IsExpanded = !header.IsExpanded }, group.Findings);
        RebuildRows();
        return Rows.OfType<HealthGroupHeader>().FirstOrDefault(row => row.GroupIndex == header.GroupIndex);
    }

    public bool ToggleAllVisibleGroups()
    {
        var visibleGroupIndexes = Rows.OfType<HealthGroupHeader>().Select(header => header.GroupIndex - 1).ToArray();
        var hasVisibleTray = Rows.OfType<HealthTrayHeader>().Any(header => header.Count > 0);
        if (visibleGroupIndexes.Length == 0 && !hasVisibleTray) return false;
        var expand = !AreAllVisibleGroupsExpanded;
        foreach (var index in visibleGroupIndexes)
        {
            var group = groups[index];
            groups[index] = (group.Header with { IsExpanded = expand }, group.Findings);
        }
        if (hasVisibleTray) trayExpanded = expand;
        RebuildRows();
        return true;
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

    public void CaptureSources(IEnumerable<string> paths) { }

    public void ToggleTrayExpanded()
    {
        trayExpanded = !trayExpanded;
        RebuildRows();
    }

    public HealthTrayEntryRow? SetTrayEntryExpanded(HealthTrayEntryRow entry, bool isExpanded)
    {
        var index = Array.IndexOf(trayEntries, entry);
        if (index < 0 || entry.IsExpanded == isExpanded) return null;
        var updated = entry with { IsExpanded = isExpanded };
        trayEntries[index] = updated;
        RebuildRows();
        return updated;
    }

    private static int SectionOf(HealthIssueKind kind) => kind switch
    {
        HealthIssueKind.ExcessiveDepth or HealthIssueKind.EmptyDirectory or HealthIssueKind.EmptyPackage or HealthIssueKind.EmptyScript => 0,
        HealthIssueKind.DamagedFile or HealthIssueKind.ScriptNotLoadable or HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope => 1,
        HealthIssueKind.DownloadResidue or HealthIssueKind.UnextractedArchive => 2,
        HealthIssueKind.ThumbnailCache => 3,
        HealthIssueKind.OneDriveSource or HealthIssueKind.ModEnablement or HealthIssueKind.ResourceConfig or HealthIssueKind.OnlineOnlyFile => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static HealthStatusRow? TryCreateStatusRow(HealthIssue issue) => issue.Code switch
    {
        "health-scripts-disabled" => new(issue, issue.Kind, issue.Severity,
            UiText.Health_StatusScriptsDisabled, UiText.Common_OpenFolder, HealthStatusAction.OpenFolder),
        "health-resource-config-no-package" => new(issue, issue.Kind, issue.Severity,
            UiText.Health_StatusResourceConfigNoPackage, UiText.Common_OpenFolder, HealthStatusAction.OpenFolder),
        _ when issue.Kind is HealthIssueKind.ModEnablement or HealthIssueKind.ResourceConfig =>
            new(issue, issue.Kind, issue.Severity, issue.Summary, UiText.Common_OpenFolder, HealthStatusAction.OpenFolder),
        "health-thumbnail-cache" => new(issue, issue.Kind, issue.Severity,
            string.Format(UiText.Health_StatusThumbnailCache, DuplicateGroupViewModel.FormatBytes(issue.Size ?? 0)), UiText.Common_OpenFolder, HealthStatusAction.OpenFolder),
        "health-onedrive-source" => new(issue, issue.Kind, issue.Severity,
            string.Format(UiText.Health_StatusOneDriveSource, new DirectoryInfo(issue.Path).Name), UiText.Common_OpenFolder, HealthStatusAction.OpenFolder),
        "health-mods-root-unavailable" => new(issue, issue.Kind, issue.Severity,
            UiText.Health_StatusModsRootUnavailable, UiText.Common_Change, HealthStatusAction.ChangeScope),
        "health-discovery-unavailable" => new(issue, issue.Kind, issue.Severity,
            UiText.Health_StatusDiscoveryIncomplete, UiText.Health_Rescan, HealthStatusAction.Rescan),
        "health-path-skipped" => new(issue, issue.Kind, issue.Severity,
            UiText.Health_StatusAppFolderSkipped, UiText.Common_OpenFolder, HealthStatusAction.OpenFolder),
        "source-not-found" => new(issue, issue.Kind, issue.Severity,
            UiText.Health_StatusFolderNotFound, UiText.Common_Change, HealthStatusAction.ChangeScope),
        "directory-enumeration-failed" => new(issue, issue.Kind, issue.Severity,
            UiText.Health_StatusFolderUnreadable, UiText.Common_OpenFolder, HealthStatusAction.OpenFolder),
        _ => null,
    };

    private void RebuildRows()
    {
        var rows = new List<object>();
        var selectablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (header, allFindings) in groups)
        {
            var sectionTitle = AllSections[SectionOf(header.Kind)];
            if (!selectedSeverities.Contains(header.Severity) || !selectedSections.Contains(sectionTitle)) continue;
            var groupIgnored = ignoredGroups.Contains(header.Key);
            if (groupIgnored && !ShowIgnored) continue;
            var findings = allFindings.Where(row => !removedPaths.Contains(row.Issue.Path)
                && (ShowIgnored || !IsIgnored(row.Issue))).Select(row => row with
                {
                    IsIgnored = groupIgnored || IsIgnored(row.Issue),
                    IsFileIgnored = IsIgnored(row.Issue),
                    IsDisabled = disabledPaths.ContainsKey(row.Issue.Path),
                    CurrentPath = CurrentPath(row.Issue),
                    DisplayPath = CurrentPath(row.Issue),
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
            rows.Add(currentHeader);
            if (!header.IsExpanded) continue;
            rows.AddRange(findings);
            if (hasDuplicates && !findings[^1].IsCardEnd)
                rows[^1] = findings[^1] with { IsCardEnd = true };
        }
        // 只重新安排显示顺序，组号、展开定位和忽略键继续指向原始组。
        var projected = new List<object>();
        for (var section = 0; section < AllSections.Length - 1; section++)
        {
            var sectionTitle = AllSections[section];
            if (!selectedSections.Contains(sectionTitle)) continue;
            var groupRows = new List<object>();
            var include = false;
            foreach (var row in rows)
            {
                if (row is HealthGroupHeader header) include = SectionOf(header.Kind) == section;
                if (include) groupRows.Add(row);
            }
            var sectionStatusRows = statusRows.Where(status => SectionOf(status.Kind) == section
                && selectedSeverities.Contains(status.Severity)).ToList();
            if (groupRows.Count == 0 && sectionStatusRows.Count == 0) continue;
            projected.Add(new HealthSectionHeader(sectionTitle,
                groupRows.OfType<HealthGroupHeader>().Count() + sectionStatusRows.Count, projected.Count > 0));
            projected.AddRange(groupRows);
            projected.AddRange(sectionStatusRows);
        }
        if (selectedSections.Contains(UiText.Health_SectionTray))
        {
            var showTrayEntries = trayEntries.Length > 0 && selectedSeverities.Contains(HealthIssueSeverity.Risk);
            var showTrayNotices = trayNotices.Count > 0 && selectedSeverities.Contains(HealthIssueSeverity.Incomplete);
            var showNoGameInfo = showTrayNoGameInfo && selectedSeverities.Contains(HealthIssueSeverity.Incomplete);
            if (trayFolderReadFailed && showTrayNotices)
            {
                projected.Add(new HealthSectionHeader(UiText.Health_SectionTray, 1, projected.Count > 0));
                projected.AddRange(trayNotices);
            }
            else if (showNoGameInfo)
            {
                projected.Add(new HealthSectionHeader(UiText.Health_SectionTray, 1, projected.Count > 0));
                projected.Add(new HealthTrayNoGameInfoNotice());
            }
            else if (showTrayEntries || showTrayNotices)
            {
                projected.Add(new HealthSectionHeader(UiText.Health_SectionTray, 1, projected.Count > 0));
                projected.Add(new HealthTrayHeader(showTrayEntries ? trayEntries.Length : 0, trayExpanded,
                    showTrayEntries ? HealthIssueSeverity.Risk : HealthIssueSeverity.Incomplete));
                if (showTrayEntries && trayExpanded)
                {
                    foreach (var entry in trayEntries)
                    {
                        projected.Add(entry);
                        if (!entry.IsExpanded) continue;
                        projected.AddRange(entry.Details);
                        if (entry.EntryType == TrayEntryType.Lot) projected.Add(new HealthTrayMaterialNote());
                    }
                }
                if (showTrayNotices) projected.AddRange(trayNotices);
            }
        }
        selectedPaths.IntersectWith(selectablePaths);
        SyncSelectionRows();
        Rows = projected;
        Sections = CreateSections(Rows);
    }

    private static IReadOnlyList<HealthTrayNotice> GetTrayNotices(TrayCcReport tray)
    {
        if (tray.FolderReadFailed) return [new(UiText.Health_TrayFolderUnreadable)];
        if (tray.GameInfo != TrayGameInfo.Available) return [];
        var notices = new List<HealthTrayNotice>();
        if (tray.UnknownEntryCount > 0 && !tray.ModsComplete)
            notices.Add(new(string.Format(UiText.Health_TrayModsIncomplete, tray.UnknownEntryCount)));
        return notices;
    }
}

public sealed record HealthSectionLink(string Title, string Icon, bool IsAvailable);

public sealed record HealthSectionHeader(string Title, int Count, bool HasDivider)
{
    public string ItemCountText => string.Format(UiText.Health_ItemCount, Count);
}

public sealed record HealthTrayHeader(int Count = 0, bool IsExpanded = false, HealthIssueSeverity Severity = HealthIssueSeverity.Risk)
{
    public string Key => "health/tray";
    public string Title => UiText.Health_TrayPossiblyMissing;
    public string ItemCountText => string.Format(UiText.Health_EntryCount, Count);
    public string ExpandName => (IsExpanded ? UiText.Health_CollapsePrefix : UiText.Health_ExpandPrefix) + "Tray " + Title;
}
public sealed record HealthTrayNotice(string Text);
public sealed record HealthTrayNoGameInfoNotice;

public enum HealthStatusAction { OpenFolder, ChangeScope, Rescan }

public sealed record HealthStatusRow(HealthIssue Issue, HealthIssueKind Kind, HealthIssueSeverity Severity,
    string Text, string ActionText, HealthStatusAction Action);

public sealed record HealthTrayEntryRow(TrayCheckedEntry CheckedEntry, IReadOnlyList<TrayReference> Missing)
{
    public bool IsExpanded { get; init; }
    public string Key => $"health/tray/{CheckedEntry.Entry.IdText}";
    public string Name => CheckedEntry.Entry.Name;
    public string ExpandName => (IsExpanded ? UiText.Health_CollapsePrefix : UiText.Health_ExpandPrefix) + Name;
    public TrayEntryType EntryType => CheckedEntry.Entry.Type;
    public string Type => EntryType switch
    {
        TrayEntryType.Household => UiText.Health_TrayHousehold,
        TrayEntryType.Lot => UiText.Health_TrayLot,
        TrayEntryType.Room => UiText.Health_TrayRoom,
        _ => UiText.Health_TrayUnknownType,
    };
    public string Summary => string.Format(UiText.Health_TrayMissingSummary, Missing.Count, string.Join(UiText.Health_ListSeparator, Missing.GroupBy(reference => reference.Kind)
        .OrderBy(group => group.Key).Select(group => $"{HealthTrayReferenceRow.KindText(group.Key)} {group.Count()}")));
    public IEnumerable<HealthTrayReferenceRow> Details => Missing.Select(reference => new HealthTrayReferenceRow(reference));
}

public sealed class HealthTrayReferenceRow(TrayReference reference)
{
    public string Id => $"0x{reference.Instance:X16}";
    public string Text => string.Format(UiText.Health_TrayReferenceDetail, KindText(reference.Kind), Id, reference.Count);

    internal static string KindText(TrayReferenceKind kind) => kind switch
    {
        TrayReferenceKind.Clothing => UiText.Health_TrayClothing,
        TrayReferenceKind.GeneticPart => UiText.Health_TrayGeneticPart,
        TrayReferenceKind.FaceModifier => UiText.Health_TrayFaceModifier,
        TrayReferenceKind.SkinTone => UiText.Health_TraySkinTone,
        _ => UiText.Health_TrayObject,
    };
}

public sealed class HealthTrayMaterialNote;

public sealed record HealthGroupHeader(HealthIssueKind Kind, HealthIssueSeverity Severity, string Title,
    int GroupIndex, int Count, bool IsExpanded = false, IReadOnlyList<string>? Reasons = null)
{
    public bool IsIgnored { get; init; }
    public string? SizeText { get; init; }
    public string? Note { get; init; }
    public string? Tooltip { get; init; }
    public string IgnoreMenuText => IsIgnored ? UiText.Health_StopIgnoringGroup : UiText.Health_IgnoreGroup;
    public string Key => $"health/{GroupIndex}";
    public string? MainReason => Reasons?.FirstOrDefault();
    public IEnumerable<string> AdditionalReasons => Reasons?.Skip(1) ?? [];
    public string GroupLabel => string.Format(UiText.Health_GroupLabel, GroupIndex);
    public string ExpandName => (IsExpanded ? UiText.Health_CollapsePrefix : UiText.Health_ExpandPrefix) + GroupLabel + " " + Title + " " + SeverityLabel;
    public string ItemCountText => SizeText ?? $"{Count} " + (Kind == HealthIssueKind.EmptyDirectory ? UiText.Health_UnitFolder
        : Kind is HealthIssueKind.OneDriveSource or HealthIssueKind.ScanScope ? UiText.Health_UnitItem : UiText.Health_UnitFile);
    public string SeverityLabel => Severity switch
    {
        HealthIssueSeverity.Abnormal => UiText.Health_SeverityAbnormal,
        HealthIssueSeverity.Risk => UiText.Health_SeverityRisk,
        HealthIssueSeverity.NoEffect => UiText.Health_SeverityNoEffect,
        _ => UiText.Health_SeverityIncomplete,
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
    public string IgnoreMenuText => IsFileIgnored ? UiText.Settings_StopIgnoring : UiText.Health_Ignore;
    public string DisableMenuText => IsDisabled ? UiText.Health_Enable : UiText.Health_Disable;
    public bool CanOfferFileActions => Issue.TargetKind == HealthTargetKind.File;
    public bool CanOfferIgnore => Issue.TargetKind != HealthTargetKind.Directory;
    public bool CanOfferDelete => CanOfferFileActions
        || Issue.TargetKind == HealthTargetKind.Directory && Issue.Kind == HealthIssueKind.EmptyDirectory;
    public string StateText => IsDisabled ? UiText.Health_Disabled : IsIgnored ? UiText.Health_Ignored : "";
    public bool IsEmptyDirectory => Issue.Kind == HealthIssueKind.EmptyDirectory;
    public int? ExcessDepth => Issue.Code switch
    {
        "health-package-too-deep" when Issue.Depth is { } depth && depth > Issue.PackageDepthLimit
            => depth - Issue.PackageDepthLimit,
        "health-script-too-deep" when Issue.Depth is { } depth && depth > HealthCheckService.MaxScriptDepth
            => depth - HealthCheckService.MaxScriptDepth,
        _ => null,
    };
    public string AnnotationText => ExcessDepth is { } excess ? string.Format(UiText.Health_ExcessDepth, excess) : Issue.Code switch
    {
        "health-empty-package" => UiText.Health_DetailEmptyPackage,
        "health-empty-script" => UiText.Health_DetailEmptyScript,
        "health-download-residue" => UiText.Health_DetailDownloadResidue,
        "health-unextracted-archive" => UiText.Health_DetailUnextractedArchive,
        "health-online-only-file" => UiText.Health_DetailOnlineOnlyFile,
        "health-onedrive-unchecked" => UiText.Health_DetailOneDriveUnchecked,
        "health-thumbnail-cache-unchecked" => UiText.Health_DetailThumbnailCacheUnchecked,
        "health-package-unchecked" or "health-script-unchecked" => UiText.Health_DetailFileUnchecked,
        PackageReadIssueCode.DuplicateResourceKeys => UiText.Health_DetailDuplicateResourceKeys,
        PackageReadIssueCode.IndexReadFailed => UiText.Health_DetailIndexReadFailed,
        PackageReadIssueCode.UnsupportedVersion => UiText.Health_DetailUnsupportedPackageVersion,
        PackageReadIssueCode.UnsupportedIndexVersion => UiText.Health_DetailUnsupportedIndexVersion,
        PackageReadIssueCode.ResourceCountExceedsLimit => UiText.Health_DetailTooManyResources,
        PackageReadIssueCode.TooLarge or ScriptArchiveIssueCode.TooLarge => UiText.Health_DetailFileTooLarge,
        PackageReadIssueCode.AccessFailed or ScriptArchiveIssueCode.AccessFailed => UiText.Health_DetailAccessFailed,
        PackageReadIssueCode.ChangedDuringRead or ScriptArchiveIssueCode.ChangedDuringRead => UiText.Health_DetailChangedDuringCheck,
        ScriptArchiveIssueCode.Zip64Unsupported => UiText.Health_DetailZip64Unsupported,
        ScriptArchiveIssueCode.EntryCountExceedsLimit => UiText.Health_DetailTooManyArchiveEntries,
        ScriptArchiveIssueCode.EntrySizeExceedsLimit => UiText.Health_DetailScriptEntryTooLarge,
        ScriptArchiveIssueCode.BudgetExhausted => UiText.Health_DetailExtractionLimitReached,
        ScriptArchiveIssueCode.EntryCorrupt => UiText.Health_DetailScriptEntryUnreadable,
        ScriptArchiveIssueCode.PycUnsupported => UiText.Health_DetailCompiledFormatUnsupported,
        ScriptArchiveIssueCode.PycTimestampUnknown => UiText.Health_DetailSourceTimeUnknown,
        ScriptArchiveIssueCode.PycStale => UiText.Health_DetailCompiledTimeMismatch,
        "source-is-reparse-point" or "reparse-point-skipped" => UiText.Health_DetailLinkSkipped,
        _ when Issue.Kind == HealthIssueKind.DamagedFile => UiText.Health_DetailPossiblyDamaged,
        _ => Issue.Summary,
    };
    public bool HasSummary => !IsEmptyDirectory;
    public string FileName { get; } = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Issue.Path));
}
