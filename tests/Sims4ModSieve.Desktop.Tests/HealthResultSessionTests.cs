using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Tray;
using Sims4ModSieve.Desktop.ViewModels;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class HealthResultSessionTests
{
    [TestMethod]
    public void DepthNotesAndExcessUseScannedLimits()
    {
        var package = Finding("a.package", HealthIssueKind.ExcessiveDepth, HealthIssueSeverity.Risk)
            with { Code = "health-package-too-deep", Depth = 4, PackageDepthLimit = 2 };
        var script = Finding("b.ts4script", HealthIssueKind.ExcessiveDepth, HealthIssueSeverity.Abnormal)
            with { Code = "health-script-too-deep", Depth = 2 };
        var session = Session(package, script);
        var headers = session.Rows.OfType<HealthGroupHeader>().ToArray();
        CollectionAssert.AreEqual(new[] { "当前判断层数：Mods下 1 层", "当前判断层数：Mods下 2 层" },
            headers.Select(header => header.Note).ToArray());
        Assert.IsTrue(session.ToggleAllVisibleGroups());
        CollectionAssert.AreEqual(new[] { "超出 1 层", "超出 2 层" },
            session.Rows.OfType<HealthFindingRow>().Select(row => row.AnnotationText).ToArray());
    }

    [TestMethod]
    public void CacheStatusShowsFileAndSizeWithoutAssumingItIsLarge()
    {
        var cache = Finding("localthumbcache.package", HealthIssueKind.ThumbnailCache, HealthIssueSeverity.NoEffect)
            with { Code = "health-thumbnail-cache", Size = 0, TargetKind = HealthTargetKind.Environment };
        var status = Session(cache).Rows.OfType<HealthStatusRow>().Single();
        StringAssert.StartsWith(status.Text, $"缩略图缓存 localthumbcache.package（{DuplicateGroupViewModel.FormatBytes(0)}）");
        Assert.IsFalse(status.Text.Contains("偏大", StringComparison.Ordinal));
        Assert.AreEqual(HealthStatusAction.OpenFolder, status.Action);
    }

    [TestMethod]
    public void FileHintsDistinguishReadLimitsAndPreserveUnknownReasons()
    {
        var issue = Finding("sample.package", HealthIssueKind.ReadIncomplete, HealthIssueSeverity.Incomplete);
        string Hint(string code) => new HealthFindingRow(issue with { Code = code }, true).AnnotationText;
        Assert.AreEqual("资源数量超出检查上限", Hint(PackageReadIssueCode.ResourceCountExceedsLimit));
        Assert.AreEqual("文件大小超出检查上限", Hint(PackageReadIssueCode.TooLarge));
        Assert.AreEqual(issue.Summary, Hint("unknown"));
    }

    [TestMethod]
    public void SectionNavigationKeepsEmptySectionsAndTracksVisibleResults()
    {
        var empty = new HealthResultSession();
        CollectionAssert.AreEqual(new[] { "文件结构", "无法读取", "下载与压缩包", "游戏缓存", "环境", "Tray 检测" },
            empty.Sections.Select(section => section.Title).ToArray());
        Assert.IsFalse(empty.Sections.Any(section => section.IsAvailable));
        var session = Session([
            Finding("mod.package", HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk),
            Finding("download.part", HealthIssueKind.DownloadResidue, HealthIssueSeverity.NoEffect),
        ]);
        Assert.IsTrue(session.Sections.Single(section => section.Title == "文件结构").IsAvailable);
        Assert.IsTrue(session.Sections.Single(section => section.Title == "下载与压缩包").IsAvailable);
        Assert.IsFalse(session.Sections.Single(section => section.Title == "Tray 检测").IsAvailable);
        session.SelectSeverity(HealthIssueSeverity.Risk);
        Assert.IsFalse(session.Sections.Single(section => section.Title == "下载与压缩包").IsAvailable);
        Assert.AreEqual(6, session.Sections.Count);
        session.ToggleIgnored(session.Rows.OfType<HealthGroupHeader>().Single());
        Assert.IsFalse(session.Sections.Any(section => section.IsAvailable));
        session.ToggleShowIgnored();
        Assert.IsTrue(session.Sections.Single(section => section.Title == "文件结构").IsAvailable);
    }

    [TestMethod]
    [DataRow(null, true, false)]
    [DataRow(HealthIssueSeverity.Risk, true, false)]
    [DataRow(HealthIssueSeverity.Incomplete, false, false)]
    [DataRow(HealthIssueSeverity.Abnormal, false, false)]
    [DataRow(HealthIssueSeverity.NoEffect, false, false)]
    public void TrayRowsFollowHealthSeverityFilter(HealthIssueSeverity? severity, bool showsEntry, bool showsNotice)
    {
        var tray = TrayCcCheck.Compare("Tray",
            [TrayEntry(1, TrayReadStatus.Complete, new TrayReference(TrayReferenceKind.Object, 42, 1, false)),
                TrayEntry(2, TrayReadStatus.Failed)], new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var session = TraySession(tray);
        session.SelectSeverity(severity);
        session.ToggleTrayExpanded();

        Assert.AreEqual(showsEntry || showsNotice, session.Rows.OfType<HealthTrayHeader>().Any());
        Assert.AreEqual(showsEntry, session.Rows.OfType<HealthTrayEntryRow>().Any());
        Assert.AreEqual(showsNotice, session.Rows.OfType<HealthTrayNotice>().Any());
    }

    [TestMethod]
    [DataRow(TrayGameInfo.Disabled)]
    [DataRow(TrayGameInfo.Unavailable)]
    [DataRow(TrayGameInfo.Incomplete)]
    public void TrayWithoutGameInfoShowsSingleSettingsLinkAndHidesZeroEntryHeader(TrayGameInfo gameInfo)
    {
        var tray = TrayCcCheck.Compare("Tray",
            [TrayEntry(1, TrayReadStatus.Complete, new TrayReference(TrayReferenceKind.Object, 42, 1, false)),
                TrayEntry(2, TrayReadStatus.Failed)],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true),
            new HashSet<ResourceInstanceQuery>(), gameInfo);
        var session = TraySession(tray);

        Assert.AreEqual(1, session.Rows.OfType<HealthTrayNoGameInfoNotice>().Count());
        Assert.IsFalse(session.Rows.OfType<HealthTrayHeader>().Any());
        Assert.IsFalse(session.Rows.OfType<HealthTrayNotice>().Any());
    }

    [TestMethod]
    public void TrayNoticesExplainIncompleteModsAndHideFailedOrUnsupportedCounts()
    {
        var incompleteMods = TrayCcCheck.Compare("Tray",
            [TrayEntry(1, TrayReadStatus.Complete, new TrayReference(TrayReferenceKind.Object, 42, 1, false))],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), false),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        Assert.AreEqual("Mods 未完整读取，暂无法判断 1 个条目是否缺少 CC 或资料片",
            TraySession(incompleteMods).Rows.OfType<HealthTrayNotice>().Single().Text);

        var entries = new[]
        {
            new TrayCheckedEntry(TrayEntry(0, TrayReadStatus.Failed), []),
            new TrayCheckedEntry(TrayEntry(1, TrayReadStatus.Unsupported), []),
        };
        var failedOnly = new TrayCcReport("Tray", entries, TrayGameInfo.Available, true, TimeSpan.Zero);
        Assert.IsFalse(TraySession(failedOnly).Rows.OfType<HealthTrayNotice>().Any());
        Assert.IsFalse(TraySession(failedOnly).Rows.OfType<HealthTrayHeader>().Any());
    }

    [TestMethod]
    public void TrayNoticeReportsAnUnreadableFolder()
    {
        var tray = new TrayCcReport("Tray", [], TrayGameInfo.Unavailable, false, TimeSpan.Zero, FolderReadFailed: true);

        Assert.AreEqual("无法读取 Tray 文件夹", TraySession(tray).Rows.OfType<HealthTrayNotice>().Single().Text);
    }

    [TestMethod]
    public void TrayLotDetailsEndWithUncheckedMaterialsAndOmitUnconfirmedFields()
    {
        var tray = TrayCcCheck.Compare("Tray",
            [TrayEntry(1, TrayReadStatus.Complete, new TrayReference(TrayReferenceKind.Object, 42, 1, false),
                new TrayReference(TrayReferenceKind.Object, 43, 1, true))],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var session = TraySession(tray);

        Assert.IsFalse(session.Rows.OfType<HealthTrayNotice>().Any());
        session.ToggleTrayExpanded();
        var entry = session.Rows.OfType<HealthTrayEntryRow>().Single();
        Assert.AreEqual(1, entry.CheckedEntry.UnconfirmedCount);
        session.SetTrayEntryExpanded(entry, true);
        Assert.AreEqual("物品 · 0x000000000000002A · 用了 1 次", session.Rows.OfType<HealthTrayReferenceRow>().Single().Text);
        Assert.IsInstanceOfType<HealthTrayMaterialNote>(session.Rows[^1]);
    }

    [TestMethod]
    public void TraySummaryCountsMissingReferencesByKindAndOmitsZeroes()
    {
        TrayReference[] missing =
        [
            new(TrayReferenceKind.Object, 1, 8, false),
            new(TrayReferenceKind.SkinTone, 2, 1, false),
            new(TrayReferenceKind.Clothing, 3, 7, false),
            new(TrayReferenceKind.FaceModifier, 4, 2, false),
            new(TrayReferenceKind.Clothing, 5, 1, false),
        ];
        var entry = new HealthTrayEntryRow(new(TrayEntry(1, TrayReadStatus.Complete), []), missing);

        Assert.AreEqual("缺 5 件：衣服 2、捏脸调整 1、肤色 1、物品 1", entry.Summary);
        var allKinds = entry with { Missing = [.. missing, new(TrayReferenceKind.GeneticPart, 6, 1, false)] };
        Assert.AreEqual("缺 6 件：衣服 2、捏脸部件 1、捏脸调整 1、肤色 1、物品 1", allKinds.Summary);
    }

    [TestMethod]
    public void AllHealthGroupsCanBeIgnoredIncludingEmptyDirectoriesAndIncompleteCards()
    {
        var findings = new[]
        {
            Finding("mod.package", HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk),
            Finding("empty", HealthIssueKind.EmptyDirectory, HealthIssueSeverity.NoEffect) with { TargetKind = HealthTargetKind.Directory },
            Finding("unread.ts4script", HealthIssueKind.ReadIncomplete, HealthIssueSeverity.Incomplete),
            Finding("missing", HealthIssueKind.ScanScope, HealthIssueSeverity.Incomplete) with { TargetKind = HealthTargetKind.Directory },
        };
        var session = Session(findings);
        var headers = session.Rows.OfType<HealthGroupHeader>().ToArray();
        foreach (var header in headers) session.ToggleIgnored(header);
        Assert.AreEqual(0, session.Rows.Count);
        session.ToggleShowIgnored();
        CollectionAssert.AreEqual(headers.Select(header => header.GroupIndex).ToArray(), session.Rows.OfType<HealthGroupHeader>().Select(header => header.GroupIndex).ToArray());
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().All(header => header.IsIgnored));
        foreach (var header in session.Rows.OfType<HealthGroupHeader>().ToArray()) session.ToggleIgnored(header);
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().All(header => !header.IsIgnored));
    }

    [TestMethod]
    public void FileAndGroupIgnoreRemainIndependentAndNeverChangeReportFacts()
    {
        var issue = Finding("mod.package", HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk);
        var session = Session(issue);
        var header = session.Rows.OfType<HealthGroupHeader>().Single();
        session.ToggleExpanded(header);
        session.ToggleIgnored(header);
        session.ToggleShowIgnored();
        var row = session.Rows.OfType<HealthFindingRow>().Single();
        Assert.IsTrue(row.IsIgnored);
        Assert.IsFalse(row.IsFileIgnored);
        Assert.AreEqual("忽略", row.IgnoreMenuText);
        session.SetIgnoredFiles([issue.Path.ToUpperInvariant()]);
        Assert.IsTrue(session.Rows.OfType<HealthFindingRow>().Single().IsFileIgnored);
        session.ToggleIgnored(header);
        session.ToggleShowIgnored();
        Assert.AreEqual(0, session.Rows.Count);
        session.SetIgnoredFiles([]);
        Assert.AreEqual(header.GroupIndex, session.Rows.OfType<HealthGroupHeader>().Single().GroupIndex);
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().Single().IsExpanded);
        Assert.AreSame(issue, session.Report!.Issues.Single());
    }

    [TestMethod]
    public void DeletedPathsRemoveAllFindingsAndRestorePreservesGroupNumbersAndExpansion()
    {
        var first = Finding("mod.package", HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk);
        var second = first with { Code = "depth", Kind = HealthIssueKind.ExcessiveDepth };
        var session = Session(first, second);
        var headers = session.Rows.OfType<HealthGroupHeader>().ToArray();
        foreach (var header in headers) session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().Single(current => current.Key == header.Key));
        session.ApplyDeletedPaths([first.Path]);
        Assert.AreEqual(0, session.Rows.Count);
        Assert.IsFalse(session.Contains(first));
        session.ApplyRestoredPaths([first.Path]);
        CollectionAssert.AreEqual(headers.Select(header => header.GroupIndex).ToArray(), session.Rows.OfType<HealthGroupHeader>().Select(header => header.GroupIndex).ToArray());
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().All(header => header.IsExpanded));
        Assert.AreEqual(2, session.Rows.OfType<HealthFindingRow>().Count());
    }

    [TestMethod]
    public void DisabledPathsRequireMatchingStampAndUseActualOffPath()
    {
        var stamp = new FileStamp(10, DateTime.UnixEpoch, new(1, 2, 3));
        var issue = Finding("mod.package", HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk) with { Stamp = stamp };
        var session = Session(issue);
        session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().Single());
        session.SetDisabledFiles([(issue.Path, issue.Path + ".off", stamp with { Length = 11 })]);
        Assert.IsFalse(session.Rows.OfType<HealthFindingRow>().Single().IsDisabled);
        session.SetDisabledFiles([(issue.Path, issue.Path + ".off", stamp)]);
        var row = session.Rows.OfType<HealthFindingRow>().Single();
        Assert.IsTrue(row.IsDisabled);
        Assert.AreEqual(issue.Path + ".off", row.CurrentPath);
        Assert.AreEqual("启用", row.DisableMenuText);
        session.SetDisabledFiles([]);
        Assert.AreEqual(issue.Path, session.Rows.OfType<HealthFindingRow>().Single().CurrentPath);
    }

    [TestMethod]
    public void DirectoryRestoreRequiresSameDeletionRecordIdentityAndSession()
    {
        var identity = new FileIdentity(1, 2, 3);
        var issue = Finding("empty", HealthIssueKind.EmptyDirectory, HealthIssueSeverity.NoEffect)
            with { TargetKind = HealthTargetKind.Directory, DirectoryIdentity = identity };
        var record = new DeletedFileRecord("deletion-1", new(issue.Path, [0, 0],
            TargetKind: FileActionTargetKind.EmptyDirectory, DirectoryIdentity: identity), 0, DateTime.UnixEpoch);
        var session = Session(issue);
        var header = session.Rows.OfType<HealthGroupHeader>().Single();
        session.ToggleExpanded(header);
        session.ApplyDeletedDirectoryRecords([record]);
        Assert.AreEqual(0, session.Rows.Count);
        Assert.IsTrue(session.MatchesDeletedDirectory(record, identity));
        Assert.IsFalse(session.MatchesDeletedDirectory(record with { Id = "older-deletion" }, identity));
        Assert.IsFalse(session.MatchesDeletedDirectory(record, new FileIdentity(1, 20, 3)));
        Assert.IsFalse(Session(issue).MatchesDeletedDirectory(record, identity));
        session.ApplyRestoredPaths([issue.Path]);
        Assert.AreEqual(header.GroupIndex, session.Rows.OfType<HealthGroupHeader>().Single().GroupIndex);
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().Single().IsExpanded);
        Assert.IsFalse(session.MatchesDeletedDirectory(record, identity));
    }

    [TestMethod]
    public void SectionsFollowProductOrderAndCountVisibleProblemRowsWithoutChangingKeys()
    {
        var issues = Enum.GetValues<HealthIssueKind>().Select((kind, index) => Finding($"file{index}.package", kind,
            kind == HealthIssueKind.ScanScope ? HealthIssueSeverity.Incomplete : HealthIssueSeverity.Risk)).ToArray();
        var session = Session(issues);
        CollectionAssert.AreEqual(new[] { "文件结构", "无法读取", "下载与压缩包", "游戏缓存", "环境" },
            session.Rows.OfType<HealthSectionHeader>().Select(section => section.Title).ToArray());
        CollectionAssert.AreEqual(new[] { 4, 4, 2, 1, 4 }, session.Rows.OfType<HealthSectionHeader>().Select(section => section.Count).ToArray());
        var environment = session.Rows.SkipWhile(row => row is not HealthSectionHeader { Title: "环境" }).Skip(1);
        CollectionAssert.AreEquivalent(new[] { HealthIssueKind.OneDriveSource, HealthIssueKind.ModEnablement,
            HealthIssueKind.ResourceConfig, HealthIssueKind.OnlineOnlyFile },
            environment.Select(row => row is HealthStatusRow status ? status.Kind : ((HealthGroupHeader)row).Kind).ToArray());
        var originalKeys = session.Rows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray();
        var structure = session.Rows.OfType<HealthGroupHeader>().Single(header => header.Kind == HealthIssueKind.ExcessiveDepth);
        session.ToggleExpanded(structure);
        session.SelectSeverity(HealthIssueSeverity.Incomplete);
        Assert.AreEqual("无法读取", session.Rows.OfType<HealthSectionHeader>().Single().Title);
        session.SelectSeverity(null);
        CollectionAssert.AreEqual(originalKeys, session.Rows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray());
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().Single(header => header.Key == structure.Key).IsExpanded);
        foreach (var header in session.Rows.OfType<HealthGroupHeader>().Where(header => header.Kind is HealthIssueKind.DownloadResidue or HealthIssueKind.UnextractedArchive).ToArray())
            session.ToggleIgnored(header);
        Assert.IsFalse(session.Rows.OfType<HealthSectionHeader>().Any(section => section.Title == "下载与压缩包"));
    }

    [TestMethod]
    public void FileCountsDeduplicatePathsAndRelativePathsUseCapturedMostSpecificSource()
    {
        var root = Path.GetFullPath("Mods");
        var inner = Path.Combine(root, "内层");
        var issue = Finding(Path.Combine(inner, "文件.package"), HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk);
        var outside = Finding(Path.GetFullPath("Elsewhere/out.package"), HealthIssueKind.DamagedFile, HealthIssueSeverity.Abnormal);
        var session = new HealthResultSession();
        session.CaptureSources([root, inner]);
        session.ReplaceReport(new([issue, issue with { Code = "other-reason" }, outside], true), new HashSet<string>());
        var header = session.Rows.OfType<HealthGroupHeader>().Single(header => header.Kind == HealthIssueKind.EmptyPackage);
        Assert.AreEqual("1 文件", header.ItemCountText);
        foreach (var group in session.Rows.OfType<HealthGroupHeader>().ToArray())
            session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().Single(current => current.Key == group.Key));
        Assert.IsTrue(session.Rows.OfType<HealthFindingRow>().Where(row => row.Issue.Path == issue.Path).All(row => row.DisplayPath == issue.Path));
        Assert.AreEqual(outside.Path, session.Rows.OfType<HealthFindingRow>().Single(row => row.Issue == outside).DisplayPath);
        Assert.AreEqual(issue.Summary, session.Rows.OfType<HealthFindingRow>().First(row => row.Issue.Path == issue.Path).Issue.Summary);
    }

    [TestMethod]
    public void TraySectionHasOneProblemAndKeepsExpansionAcrossFiltering()
    {
        var tray = TrayCcCheck.Compare("Tray", [TrayEntry(1, TrayReadStatus.Complete,
            new TrayReference(TrayReferenceKind.Object, 42, 1, false))],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true), new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var session = TraySession(tray);
        Assert.AreEqual(1, session.Rows.OfType<HealthSectionHeader>().Single().Count);
        Assert.AreEqual("1 条目", session.Rows.OfType<HealthTrayHeader>().Single().ItemCountText);
        Assert.IsFalse(session.Rows.OfType<HealthTrayEntryRow>().Any());
        session.ToggleTrayExpanded();
        Assert.AreEqual(1, session.Rows.OfType<HealthTrayEntryRow>().Count());
        session.SelectSeverity(HealthIssueSeverity.Abnormal);
        Assert.AreEqual(0, session.Rows.Count);
        session.SelectSeverity(null);
        Assert.IsTrue(session.Rows.OfType<HealthTrayHeader>().Single().IsExpanded);
        Assert.AreEqual(1, session.Rows.OfType<HealthTrayEntryRow>().Count());
    }

    [TestMethod]
    public void HealthSelectionDeduplicatesSynchronizesAndDropsFilteredFiles()
    {
        var first = Finding("same.package", HealthIssueKind.DamagedFile, HealthIssueSeverity.Abnormal);
        var second = first with { Kind = HealthIssueKind.ExcessiveDepth, Code = "depth" };
        var archive = Finding("archive.zip", HealthIssueKind.UnextractedArchive, HealthIssueSeverity.Risk);
        var session = Session(first, second, archive);
        foreach (var key in session.Rows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray())
            session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().Single(header => header.Key == key));
        session.SetMultiSelect(true);
        var rows = session.Rows.OfType<HealthFindingRow>().ToArray();
        session.SetSelected(rows.First(row => row.Issue.Path == first.Path), true);
        Assert.AreEqual(1, session.SelectedCount);
        Assert.IsTrue(rows.Where(row => row.Issue.Path == first.Path).All(row => row.Selection.IsSelected == true));
        session.SetSelected(rows.Single(row => row.Issue == archive), true);
        Assert.AreEqual(2, session.SelectedCount);
        session.SelectSeverity(HealthIssueSeverity.Abnormal);
        Assert.AreEqual(1, session.SelectedCount);
        Assert.AreEqual(first.Path, session.SelectedIssues.Single().Path);
        session.SelectSeverity(null);
        Assert.IsFalse(session.Rows.OfType<HealthFindingRow>().Single(row => row.Issue == archive).Selection.IsSelected == true);
        session.SetMultiSelect(false);
        Assert.AreEqual(0, session.SelectedCount);
        Assert.IsTrue(session.Rows.OfType<HealthFindingRow>().All(row => row.Selection.IsSelected != true));
    }

    [TestMethod]
    [DataRow("mod.package", HealthIssueKind.EmptyPackage, HealthTargetKind.File, true)]
    [DataRow("mod.ts4script", HealthIssueKind.EmptyScript, HealthTargetKind.File, true)]
    [DataRow("archive.7z", HealthIssueKind.UnextractedArchive, HealthTargetKind.File, true)]
    [DataRow("download.part", HealthIssueKind.DownloadResidue, HealthTargetKind.File, true)]
    [DataRow("empty", HealthIssueKind.EmptyDirectory, HealthTargetKind.Directory, false)]
    [DataRow("localthumbcache.package", HealthIssueKind.ThumbnailCache, HealthTargetKind.Environment, false)]
    [DataRow("OneDrive", HealthIssueKind.OneDriveSource, HealthTargetKind.Environment, false)]
    public void HealthSelectionOnlyAcceptsApprovedFileTypes(string name, HealthIssueKind kind, HealthTargetKind target, bool selectable)
    {
        var issue = Finding(name, kind, HealthIssueSeverity.Risk) with { TargetKind = target };
        var session = Session(issue);
        session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().Single());
        session.SetMultiSelect(true);
        var row = session.Rows.OfType<HealthFindingRow>().Single();
        Assert.AreEqual(selectable, row.IsSelectableFile);
        session.SetSelected(row, true);
        Assert.AreEqual(selectable ? 1 : 0, session.SelectedCount);
    }

    [TestMethod]
    public void HealthSelectionSurvivesCollapseAndOnlySuccessfulDeletionClearsSelection()
    {
        var first = Finding("a.package", HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk);
        var second = Finding("b.package", HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk);
        var session = Session(first, second);
        session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().Single());
        session.SetMultiSelect(true);
        foreach (var row in session.Rows.OfType<HealthFindingRow>()) session.SetSelected(row, true);
        session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().Single());
        Assert.AreEqual(2, session.SelectedCount);
        session.ApplyDeletedPaths([first.Path]);
        Assert.AreEqual(second.Path, session.SelectedIssues.Single().Path);
        session.ApplyRestoredPaths([first.Path]);
        Assert.AreEqual(1, session.SelectedCount);
        session.ToggleIgnored(session.Rows.OfType<HealthGroupHeader>().Single());
        Assert.AreEqual(0, session.SelectedCount);
        Assert.IsFalse(new HealthResultSession().IsMultiSelect);
    }

    [TestMethod]
    public void ToggleAllVisibleGroupsOnlyChangesVisibleGroupsAndPreservesHiddenSelectionAndTrayEntries()
    {
        var abnormal = Finding("broken.package", HealthIssueKind.DamagedFile, HealthIssueSeverity.Abnormal);
        var risk = Finding("archive.zip", HealthIssueKind.UnextractedArchive, HealthIssueSeverity.Risk);
        var cache = Finding("localthumbcache.package", HealthIssueKind.ThumbnailCache, HealthIssueSeverity.NoEffect)
            with { Code = "health-thumbnail-cache", Size = 1024, TargetKind = HealthTargetKind.Environment };
        var tray = TrayCcCheck.Compare("Tray",
            [TrayEntry(1, TrayReadStatus.Complete, new TrayReference(TrayReferenceKind.Object, 42, 1, false))],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var session = new HealthResultSession();
        session.ReplaceReport(new([abnormal, risk, cache], true) { Tray = tray }, new HashSet<string>());

        Assert.IsTrue(session.HasExpandableGroups);
        Assert.IsFalse(session.AreAllVisibleGroupsExpanded);
        Assert.IsTrue(session.ToggleAllVisibleGroups());
        Assert.IsTrue(session.AreAllVisibleGroupsExpanded);
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().All(header => header.IsExpanded));
        Assert.IsTrue(session.Rows.OfType<HealthTrayHeader>().Single().IsExpanded);

        var entry = session.Rows.OfType<HealthTrayEntryRow>().Single();
        session.SetTrayEntryExpanded(entry, true);
        Assert.IsTrue(session.Rows.OfType<HealthTrayReferenceRow>().Any());

        session.SetMultiSelect(true);
        var abnormalRow = session.Rows.OfType<HealthFindingRow>().Single(row => row.Issue == abnormal);
        session.SetSelected(abnormalRow, true);
        Assert.AreEqual(1, session.SelectedCount);

        session.SelectSeverity(HealthIssueSeverity.Abnormal);
        Assert.IsTrue(session.AreAllVisibleGroupsExpanded);
        Assert.IsTrue(session.ToggleAllVisibleGroups());
        Assert.IsFalse(session.Rows.OfType<HealthGroupHeader>().Single().IsExpanded);
        Assert.AreEqual(1, session.SelectedCount);

        session.SelectSeverity(null);
        Assert.IsFalse(session.Rows.OfType<HealthGroupHeader>().Single(header => header.Kind == HealthIssueKind.DamagedFile).IsExpanded);
        Assert.IsTrue(session.Rows.OfType<HealthGroupHeader>().Single(header => header.Kind == HealthIssueKind.UnextractedArchive).IsExpanded);
        Assert.IsTrue(session.Rows.OfType<HealthTrayHeader>().Single().IsExpanded);
        Assert.IsTrue(session.Rows.OfType<HealthTrayEntryRow>().Single().IsExpanded);
        Assert.IsTrue(session.Rows.OfType<HealthTrayReferenceRow>().Any());
        Assert.IsFalse(session.AreAllVisibleGroupsExpanded);

        Assert.IsTrue(session.ToggleAllVisibleGroups());
        Assert.IsTrue(session.AreAllVisibleGroupsExpanded);
        Assert.IsTrue(session.ToggleAllVisibleGroups());
        Assert.IsFalse(session.AreAllVisibleGroupsExpanded);
        Assert.IsFalse(session.Rows.OfType<HealthTrayHeader>().Single().IsExpanded);
        Assert.AreEqual(1, session.SelectedCount);

        Assert.IsTrue(session.ToggleAllVisibleGroups());
        Assert.IsTrue(session.Rows.OfType<HealthTrayEntryRow>().Single().IsExpanded);
        Assert.IsTrue(session.Rows.OfType<HealthTrayReferenceRow>().Any());

        session.SelectSeverity(HealthIssueSeverity.NoEffect);
        Assert.IsFalse(session.HasExpandableGroups);
        Assert.IsFalse(session.AreAllVisibleGroupsExpanded);
        Assert.IsFalse(session.ToggleAllVisibleGroups());

        var noticeOnlyTray = TrayCcCheck.Compare("Tray",
            [TrayEntry(1, TrayReadStatus.Complete, new TrayReference(TrayReferenceKind.Object, 42, 1, false))],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), false),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var noticeOnlySession = TraySession(noticeOnlyTray);
        Assert.IsFalse(noticeOnlySession.HasExpandableGroups);
        Assert.IsFalse(noticeOnlySession.ToggleAllVisibleGroups());
    }

    private static HealthResultSession Session(params HealthIssue[] issues)
    {
        var session = new HealthResultSession();
        session.ReplaceReport(new(issues, true), new HashSet<string>());
        return session;
    }

    private static HealthResultSession TraySession(TrayCcReport tray)
    {
        var session = new HealthResultSession();
        session.ReplaceReport(new([], true) { Tray = tray }, new HashSet<string>());
        return session;
    }

    private static TrayEntry TrayEntry(ulong id, TrayReadStatus status, params TrayReference[] references) =>
        new(id, $"地块 {id}", TrayEntryType.Lot, references, status, null);

    private static HealthIssue Finding(string name, HealthIssueKind kind, HealthIssueSeverity severity) =>
        new(HealthIssueGroup.Structure, kind.ToString(), Path.GetFullPath(name), "说明") { Kind = kind, Severity = severity };
}
