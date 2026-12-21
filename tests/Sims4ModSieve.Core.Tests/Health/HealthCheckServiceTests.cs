using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;

namespace Sims4ModSieve.Core.Tests.Health;

[TestClass]
public sealed class HealthCheckServiceTests
{
    private static readonly string Mods = Path.GetFullPath(Path.Combine("health-tests", "Mods"));
    private static string InMods(params string[] parts) => Path.Combine([Mods, .. parts]);

    [TestMethod]
    [DataRow(null, 5)]
    [DataRow("PackedFile custom/*/*.package", 5)]
    [DataRow("PackedFile *.package", 0)]
    [DataRow("PackedFile */*/*/*/*/*/*/*/*/*/*/*.package", 10)]
    [DataRow("PackedFile */*/*.package\nPackedFile *.package\nPackedFile custom/*/*/*.package", 2)]
    [DataRow("packedFILE \"*\\*\\*\\*.PACKAGE\" ; test\n# PackedFile */*/*/*/*.package", 3)]
    public void PackageDepthUsesDeepestGeneralRuleOrDefault(string? rules, int expected)
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("Mods");
        if (rules != null) temp.WriteFile("Mods/Resource.cfg", rules);
        Assert.AreEqual(expected, HealthGameSettings.ReadPackageDepth(root));
        Assert.AreEqual(expected, HealthGameSettings.Read(root, [], true).PackageDepth);
    }

    [TestMethod]
    public void PackageLimitDoesNotChangeScriptBoundary()
    {
        var packages = Packages(new([new(InMods("a.package")), new(InMods("b", "b.package")),
            new(InMods("b", "c.ts4script")), new(InMods("b", "d", "d.ts4script"))], [], []), []);
        var report = new HealthCheckService().Analyze(packages, Scripts([]), Mods,
            environment: new([]) { PackageDepth = 0 });
        Assert.AreEqual(2, report.Issues.Count);
        Assert.AreEqual(0, report.Issues.Single(i => i.Code == "health-package-too-deep").PackageDepthLimit);
        Assert.AreEqual(2, report.Issues.Single(i => i.Code == "health-script-too-deep").Depth);
    }

    [TestMethod]
    [DataRow(".package", 5, false)]
    [DataRow(".package", 6, true)]
    [DataRow(".ts4script", 0, false)]
    [DataRow(".ts4script", 1, false)]
    [DataRow(".ts4script", 2, true)]
    [DataRow(".PACKAGE", 6, true)]
    public void DepthUsesModsRootAndExactBoundaries(string extension, int depth, bool expected)
    {
        var path = Path.Combine([Mods, .. Enumerable.Range(0, depth).Select(index => "d" + index), "a" + extension]);
        var report = Analyze(files: [new(path)]);
        Assert.AreEqual(expected, report.Issues.Any(issue => issue.Group == HealthIssueGroup.Structure));
    }

    [TestMethod]
    public void OutsideModsDoesNotUseDepthOrArchiveRules()
    {
        var outside = Path.GetFullPath(Path.Combine("health-tests", "Mods-backup", "a", "b", "c"));
        var report = Analyze(files: [new(Path.Combine(outside, "mod.ts4script")), new(Path.Combine(outside, "mod.zip"))]);
        Assert.IsTrue(report.HasNoProblems);
    }

    [TestMethod]
    [DataRow(".part")]
    [DataRow(".crdownload")]
    [DataRow(".tmp")]
    [DataRow(".download")]
    [DataRow(".PART")]
    public void DownloadResiduesAreUnfinishedItems(string extension)
    {
        var report = Analyze(files: [new(InMods("mod.package" + extension))]);
        Assert.AreEqual("health-download-residue", report.Issues.Single().Code);
        Assert.AreEqual(HealthIssueGroup.Unfinished, report.Issues.Single().Group);
    }

    [TestMethod]
    [DataRow(".zip")]
    [DataRow(".rar")]
    [DataRow(".7z")]
    [DataRow(".ZIP")]
    public void ArchivesInModsAreUnfinishedItems(string extension) =>
        Assert.AreEqual("health-unextracted-archive", Analyze(files: [new(InMods("mod" + extension))]).Issues.Single().Code);

    [TestMethod]
    public void ScriptArchiveAndOtherExtensionsAreNotUnextractedDownloads()
    {
        var report = Analyze(files: [new(InMods("mod.ts4script")), new(InMods("Resource.cfg")), new(InMods("readme.txt"))]);
        Assert.IsTrue(report.HasNoProblems);
    }

    [TestMethod]
    public void NestedEmptyDirectoriesOnlyReportOutermostAndNeverRoots()
    {
        var outer = InMods("empty");
        var inner = InMods("empty", "inner");
        var report = Analyze(directories: [new(Mods, [outer]), new(outer, [inner]), new(inner, [])]);
        CollectionAssert.AreEqual(new[] { outer }, report.Issues.Select(issue => issue.Path).ToArray());
        Assert.IsFalse(report.HasNoProblems);
        Assert.IsTrue(report.IsComplete);
    }

    [TestMethod]
    public void SourceRootsAndApplicationSubtreeAreExcluded()
    {
        var source = InMods("source");
        var app = InMods("Sieve");
        var appChild = Path.Combine(app, "empty");
        var report = Analyze(directories: [new(Mods, [source, app]), new(source, []), new(app, [appChild]), new(appChild, [])],
            extraSources: [new("child", source, 1, source, true, false)], applicationDirectory: app);
        Assert.IsTrue(report.HasNoProblems);
    }

    [TestMethod]
    public void EmptyDirectoryCarriesOnlyOutermostScannedIdentity()
    {
        var outer = InMods("empty");
        var inner = InMods("empty", "inner");
        var identity = new FileIdentity(10, 20, 30);
        var report = Analyze(directories: [new(Mods, [outer]), new(outer, [inner], identity),
            new(inner, [], new FileIdentity(10, 21, 30))]);
        var issue = report.Issues.Single();
        Assert.AreEqual(outer, issue.Path);
        Assert.AreEqual(identity, issue.DirectoryIdentity);
        Assert.IsNull(issue.Stamp);
        Assert.AreEqual(HealthTargetKind.Directory, issue.TargetKind);
        Assert.AreEqual(HealthIssueSeverity.NoEffect, issue.Severity);
    }

    [TestMethod]
    public void AnyFileIncludingHiddenDisabledAndUnknownPreventsEmptyDirectory()
    {
        foreach (var name in new[] { ".hidden", "mod.package.off", "readme.txt" })
        {
            var outer = InMods("not-empty");
            var report = Analyze(files: [new(Path.Combine(outer, name))], directories: [new(Mods, [outer]), new(outer, [Path.Combine(outer, name)])]);
            Assert.IsTrue(report.HasNoProblems, name);
        }
    }

    [TestMethod]
    public void UnvisitedChildOrSkippedLinkNeverProvesParentEmpty()
    {
        var outer = InMods("outer");
        var unknown = InMods("outer", "unknown");
        foreach (var skipped in new IReadOnlyList<string>[] { [], [unknown] })
        {
            var report = Analyze(directories: [new(Mods, [outer]), new(outer, [unknown])], skipped: skipped);
            Assert.IsFalse(report.Issues.Any(issue => issue.Code == "health-empty-directory"));
        }
        var linkReport = Analyze(directories: [new(Mods, [outer]), new(outer, [])], skipped: [outer]);
        Assert.IsFalse(linkReport.Issues.Any(issue => issue.Code == "health-empty-directory"));
        Assert.IsFalse(linkReport.HasNoProblems);
    }

    [TestMethod]
    [DataRow(PackageReadIssueCode.TooSmallForHeader)]
    [DataRow(PackageReadIssueCode.MagicMismatch)]
    [DataRow(PackageReadIssueCode.IndexOutOfBounds)]
    [DataRow(PackageReadIssueCode.IndexSizeMismatch)]
    [DataRow(ScriptArchiveIssueCode.NotZip)]
    [DataRow(ScriptArchiveIssueCode.Corrupt)]
    public void StructuralFailuresSuggestPossibleDamage(string code)
    {
        var report = WithCode(code);
        Assert.AreEqual("可能下载不完整或已损坏，建议重新下载", report.Issues.Single().Summary);
        Assert.IsFalse(report.HasNoProblems);
    }

    [TestMethod]
    [DataRow(PackageReadIssueCode.UnsupportedVersion)]
    [DataRow(PackageReadIssueCode.UnsupportedIndexVersion)]
    [DataRow(ScriptArchiveIssueCode.Zip64Unsupported)]
    [DataRow(ScriptArchiveIssueCode.PycUnsupported)]
    [DataRow(ScriptArchiveIssueCode.PycStale)]
    [DataRow(ScriptArchiveIssueCode.PycTimestampUnknown)]
    public void UnsupportedFormatsDoNotClaimDamage(string code)
    {
        var issue = WithCode(code).Issues.Single();
        Assert.IsTrue(issue.Summary.Contains("暂不支持", StringComparison.Ordinal));
        Assert.IsFalse(issue.Summary.Contains("损坏", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ExistingScriptReportsHaveNoHealthIssuesByDefault()
    {
        Assert.AreEqual(0, Scripts([]).HealthIssues.Count);
    }

    [TestMethod]
    [DataRow("按 Python 3.12 编译，游戏仅支持 3.7，无法加载")]
    [DataRow("Python 版本不符，游戏无法加载此脚本")]
    public void PythonMismatchPreservesTheScannerMessage(string message)
    {
        var scripts = Scripts([]) with { HealthIssues = [new(ScriptArchiveIssueCode.PycPythonMismatch,
            ScriptArchiveIssueStage.Entry, InMods("a.ts4script"), message, EntryName: "m.pyc")] };
        var report = new HealthCheckService().Analyze(Packages(new([], [], []), []), scripts, Mods);
        var issue = report.Issues.Single();
        Assert.AreEqual(message, issue.Summary);
        Assert.AreEqual(HealthIssueKind.ScriptNotLoadable, issue.Kind);
        Assert.AreEqual("m.pyc", issue.EntryName);
        Assert.AreEqual(HealthIssueSeverity.Abnormal, issue.Severity);
        Assert.AreEqual(HealthIssueCertainty.Confirmed, issue.Certainty);
        Assert.IsTrue(report.IsComplete);
    }

    [TestMethod]
    [DataRow(PackageReadIssueCode.TooLarge)]
    [DataRow(PackageReadIssueCode.ResourceCountExceedsLimit)]
    [DataRow(ScriptArchiveIssueCode.TooLarge)]
    [DataRow(ScriptArchiveIssueCode.EntryCountExceedsLimit)]
    [DataRow(ScriptArchiveIssueCode.EntrySizeExceedsLimit)]
    [DataRow(ScriptArchiveIssueCode.BudgetExhausted)]
    public void LimitsAndBudgetsRemainUnchecked(string code)
    {
        var report = WithCode(code);
        Assert.AreEqual("超过本工具的检查上限，未完成检查", report.Issues.Single().Summary);
        Assert.IsFalse(report.IsComplete);
    }

    [TestMethod]
    public void EntryCorruptKeepsUncertaintyAndEntryName()
    {
        var issue = WithCode(ScriptArchiveIssueCode.EntryCorrupt).Issues.Single();
        Assert.AreEqual("module.pyc", issue.EntryName);
        Assert.IsTrue(issue.Summary.Contains("可能损坏、加密", StringComparison.Ordinal));
        Assert.IsFalse(issue.Summary.Contains("建议重新下载", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(PackageReadIssueCode.AccessFailed)]
    [DataRow(PackageReadIssueCode.NotFound)]
    [DataRow(PackageReadIssueCode.PathInvalid)]
    [DataRow(PackageReadIssueCode.ChangedDuringRead)]
    [DataRow(PackageReadIssueCode.IndexReadFailed)]
    [DataRow(PackageReadIssueCode.DuplicateResourceKeys)]
    [DataRow(ScriptArchiveIssueCode.AccessFailed)]
    [DataRow(ScriptArchiveIssueCode.ChangedDuringRead)]
    [DataRow(ScriptArchiveIssueCode.UnexpectedError)]
    [DataRow("directory-enumeration-failed")]
    [DataRow("entry-metadata-failed")]
    [DataRow("reparse-point-skipped")]
    [DataRow("future-unknown-code")]
    public void OtherReadFailuresCannotProduceHealthyResult(string code)
    {
        var report = WithCode(code);
        Assert.IsFalse(report.HasNoProblems);
        Assert.IsFalse(report.IsComplete);
        Assert.IsFalse(report.Issues.Single().Summary.Contains("损坏", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FindingSeveritySeparatesGameImpactFromReadLimits()
    {
        var report = Analyze(
            files: [new(InMods("a", "b", "mod.ts4script")),
                new(InMods("a", "b", "c", "d", "e", "f", "mod.package")),
                new(InMods("download.part")), new(InMods("bundle.zip"))],
            directories: [new(InMods("empty"), [])],
            packageIssues: [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, InMods("bad.package"), ""),
                new(PackageReadIssueCode.UnsupportedVersion, PackageConflictScanIssueStage.IndexRead, InMods("version.package"), ""),
                new(PackageReadIssueCode.DuplicateResourceKeys, PackageConflictScanIssueStage.IndexRead, InMods("keys.package"), "")]);
        var readings = report.Issues.ToDictionary(issue => issue.Code, issue => (issue.Kind, issue.Severity));
        Assert.AreEqual((HealthIssueKind.ExcessiveDepth, HealthIssueSeverity.Abnormal), readings["health-script-too-deep"]);
        Assert.AreEqual((HealthIssueKind.ExcessiveDepth, HealthIssueSeverity.Risk), readings["health-package-too-deep"]);
        Assert.AreEqual((HealthIssueKind.DownloadResidue, HealthIssueSeverity.Risk), readings["health-download-residue"]);
        Assert.AreEqual((HealthIssueKind.UnextractedArchive, HealthIssueSeverity.Risk), readings["health-unextracted-archive"]);
        Assert.AreEqual((HealthIssueKind.EmptyDirectory, HealthIssueSeverity.NoEffect), readings["health-empty-directory"]);
        Assert.AreEqual((HealthIssueKind.DamagedFile, HealthIssueSeverity.Abnormal), readings[PackageReadIssueCode.MagicMismatch]);
        Assert.AreEqual((HealthIssueKind.ReadIncomplete, HealthIssueSeverity.Incomplete), readings[PackageReadIssueCode.UnsupportedVersion]);
        Assert.AreEqual((HealthIssueKind.ReadIncomplete, HealthIssueSeverity.Incomplete), readings[PackageReadIssueCode.DuplicateResourceKeys]);
        Assert.IsFalse(report.IsComplete);
    }

    [TestMethod]
    public void DuplicateRangeIssuesAreMergedWithoutUsingRawMessages()
    {
        var report = Analyze(packageIssues: [new("directory-enumeration-failed", PackageConflictScanIssueStage.Discovery, Mods, "raw secret detail")],
            scriptIssues: [new("directory-enumeration-failed", ScriptArchiveIssueStage.Discovery, Mods, "different raw detail")]);
        Assert.AreEqual(1, report.Issues.Count);
        Assert.IsFalse(report.Issues.Single().Summary.Contains("raw", StringComparison.Ordinal));
        Assert.IsFalse(report.HasNoProblems);
    }

    [TestMethod]
    public void MissingDiscoveryOrModsRootDoesNotMeanHealthy()
    {
        var packages = Packages(null, []);
        var report = new HealthCheckService().Analyze(packages, Scripts([]), null);
        Assert.IsFalse(report.HasNoProblems);
        Assert.IsFalse(report.IsComplete);
        Assert.IsTrue(report.Issues.Any(issue => issue.Code == "health-discovery-unavailable"));
        Assert.IsTrue(report.Issues.Any(issue => issue.Code == "health-mods-root-unavailable"));
    }

    [TestMethod]
    public void CompleteCleanScanHasExplicitHealthyResult() => Assert.IsTrue(Analyze().HasNoProblems);

    [TestMethod]
    public void CancellationDoesNotPublishPartialReport()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => new HealthCheckService().Analyze(
            Packages(new([], [], []), []), Scripts([]), Mods, cancellation.Token));
    }

    private static HealthCheckReport WithCode(string code) => code.StartsWith("script-", StringComparison.Ordinal)
        ? Analyze(scriptIssues: [new(code, ScriptArchiveIssueStage.Entry, InMods("a.ts4script"), "untrusted", EntryName: "module.pyc")])
        : Analyze(packageIssues: [new(code, PackageConflictScanIssueStage.IndexRead, InMods("a.package"), "untrusted")]);

    [TestMethod]
    public void OneDriveMatchesRegisteredRootsAtDirectoryBoundariesAndOnlySelectedSources()
    {
        var cloud = Path.GetFullPath("health-tests/cloud");
        var inside = Path.Combine(cloud, "Documents", "Mods");
        var sibling = cloud + "-backup";
        var packages = Packages(new([], [], []), []) with
        {
            Sources = [new("selected", inside, 0, "chosen", false, false), new("sibling", sibling, 1, "other", false, false)],
        };
        var report = new HealthCheckService().Analyze(packages, Scripts([]), Mods, environment: new([cloud.ToUpperInvariant()]));
        var issue = report.Issues.Single();
        Assert.AreEqual(inside, issue.Path);
        Assert.AreEqual(HealthIssueKind.OneDriveSource, issue.Kind);
        Assert.AreEqual((HealthIssueSeverity.Risk, HealthIssueCertainty.Confirmed), (issue.Severity, issue.Certainty));
        Assert.AreEqual(HealthTargetKind.Environment, issue.TargetKind);
        var outside = new HealthCheckService().Analyze(Packages(new([], [], []), []), Scripts([]), inside, environment: new([cloud]));
        Assert.IsTrue(outside.HasNoProblems, "当前 Mods 在云目录内，不代表玩家勾选的其他来源也在其中");
    }

    [TestMethod]
    public void UnavailableOneDriveRegistrationIsIncompleteRatherThanHealthy()
    {
        var report = new HealthCheckService().Analyze(Packages(new([], [], []), []), Scripts([]), Mods, environment: new([], false));
        var issue = report.Issues.Single();
        Assert.AreEqual((HealthIssueSeverity.Incomplete, HealthIssueCertainty.Confirmed), (issue.Severity, issue.Certainty));
        Assert.IsFalse(report.HasNoProblems);
        Assert.IsFalse(report.IsComplete);
    }

    [TestMethod]
    public void SourceDirectoriesWithModSuffixCannotBecomeFileActionTargets()
    {
        var packages = Packages(new([], [], []), [new("directory-enumeration-failed", PackageConflictScanIssueStage.Discovery,
            InMods("folder.package"), "raw")]);
        var issue = new HealthCheckService().Analyze(packages, Scripts([]), Mods).Issues.Single();
        Assert.AreEqual(HealthTargetKind.Directory, issue.TargetKind);
    }

    [TestMethod]
    [DataRow("root", true)]
    [DataRow("child", false)]
    [DataRow("parent", false)]
    [DataRow("outside", false)]
    public void ThumbnailCacheRequiresModsItselfAsSelectedSource(string location, bool expected)
    {
        var source = location switch { "root" => Mods, "child" => InMods("child"), "parent" => Path.GetDirectoryName(Mods)!, _ => Path.GetFullPath("external") };
        var packages = Packages(new([], [], []), []) with { Sources = [new("selected", source, 0, "chosen", false, false)] };
        var report = new HealthCheckService().Analyze(packages, Scripts([]), Mods, environment: new([], ThumbnailCacheSize: 0));
        Assert.AreEqual(expected, report.Issues.Count == 1);
        if (!expected) return;
        var issue = report.Issues.Single();
        Assert.AreEqual(Path.Combine(Path.GetDirectoryName(Mods)!, "localthumbcache.package"), issue.Path);
        Assert.AreEqual((HealthIssueSeverity.NoEffect, HealthIssueCertainty.Confirmed), (issue.Severity, issue.Certainty));
        Assert.AreEqual(0L, issue.Size);
        StringAssert.Contains(issue.Summary, "0 B");
        Assert.AreEqual(HealthTargetKind.Environment, issue.TargetKind);
    }

    [TestMethod]
    public void MissingCacheDoesNotReportButUnreadableCacheIsIncomplete()
    {
        var packages = Packages(new([], [], []), []);
        Assert.IsTrue(new HealthCheckService().Analyze(packages, Scripts([]), Mods, environment: new([])).HasNoProblems);
        var report = new HealthCheckService().Analyze(packages, Scripts([]), Mods, environment: new([], ThumbnailCacheUnavailable: true));
        Assert.AreEqual(HealthIssueKind.ThumbnailCache, report.Issues.Single().Kind);
        Assert.AreEqual(HealthIssueSeverity.Incomplete, report.Issues.Single().Severity);
        Assert.IsFalse(report.IsComplete);
    }

    [TestMethod]
    public void EmptyPackagesRequireSuccessfulFullInventoryAndKeepScannedStamp()
    {
        var stamp = new FileStamp(96, DateTime.UnixEpoch);
        var empty = InMods("empty.package");
        var packages = Packages(new([], [], []), []) with
        {
            ResourceInventories = [new(empty, stamp, 0), new(InMods("one.package"), stamp, 1)],
            IncompletePackagePaths = [InMods("failed.package")],
        };
        var report = new HealthCheckService().Analyze(packages, Scripts([]), Mods);
        var issue = report.Issues.Single(issue => issue.Kind == HealthIssueKind.EmptyPackage);
        Assert.AreEqual(empty, issue.Path);
        Assert.AreEqual(stamp, issue.Stamp);
        Assert.AreEqual((HealthIssueSeverity.Risk, HealthIssueCertainty.Confirmed), (issue.Severity, issue.Certainty));
        Assert.AreEqual(1, report.Issues.Count(issue => issue.Kind == HealthIssueKind.ReadIncomplete));
    }

    [TestMethod]
    public void EmptyScriptsUseTotalEntriesRatherThanModuleNamesOrMissingInventory()
    {
        var stamp = new FileStamp(22, DateTime.UnixEpoch);
        var scripts = Scripts([]) with { ArchiveInventories =
        [new(InMods("empty.ts4script"), stamp, []) { EntryCount = 0 },
         new(InMods("readme.ts4script"), stamp, []) { EntryCount = 1 },
         new(InMods("old-report.ts4script"), stamp, [])] };
        var issue = new HealthCheckService().Analyze(Packages(new([], [], []), []), scripts, Mods).Issues.Single();
        Assert.AreEqual(InMods("empty.ts4script"), issue.Path);
        Assert.AreEqual(stamp, issue.Stamp);
        Assert.AreEqual((HealthIssueSeverity.Risk, HealthIssueCertainty.Confirmed), (issue.Severity, issue.Certainty));
    }

    [TestMethod]
    [DataRow(null, 1, null)]
    [DataRow("[other]\nmodsdisabled=1", 1, null)]
    [DataRow("[options]\nscriptmodsenabled=0", 1, null)]
    [DataRow("[options]\nmodsdisabled=0\nscriptmodsenabled=1", 1, null)]
    [DataRow("[options]\nmodsdisabled=0\nscriptmodsenabled=0", 0, null)]
    [DataRow("[OPTIONS]\n ModsDisabled = 0\nscriptmodsenabled = 0", 1, "health-scripts-disabled")]
    [DataRow("[options]\nmodsdisabled=1\nscriptmodsenabled=0", 1, "health-mods-disabled")]
    [DataRow("[options]\nmodsdisabled=1", 0, "health-mods-disabled")]
    [DataRow("[options]\nmodsdisabled=bad\nscriptmodsenabled=0", 1, null)]
    public void GameOptionsRespectSectionSwitchesAndScriptCount(string? text, int scriptCount, string? code)
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("Mods");
        temp.WriteFile("Mods/Resource.cfg", "PackedFile *.package");
        if (text != null) temp.WriteFile("Options.ini", text);
        using var game = text == null ? null : File.Open(Path.Combine(temp.Path, "Options.ini"), FileMode.Open,
            FileAccess.ReadWrite, FileShare.ReadWrite);
        var report = CheckSettings(root, scriptCount);
        Assert.AreEqual(code, report.Issues.SingleOrDefault()?.Code);
        if (code != null) Assert.AreEqual(HealthIssueSeverity.Abnormal, report.Issues.Single().Severity);
        Assert.IsTrue(CheckSettings(root, scriptCount, selected: false).HasNoProblems);
    }

    [TestMethod]
    [DataRow("locked")]
    [DataRow("oversized")]
    [DataRow("invalid")]
    public void UnreadableSettingsAreIncomplete(string reason)
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("Mods");
        temp.WriteFile("Mods/Resource.cfg", "PackedFile *.package");
        var path = temp.WriteBytes("Options.ini", reason switch
        {
            "locked" => "valid"u8.ToArray(),
            "oversized" => Enumerable.Repeat((byte)32, 1048577).ToArray(),
            _ => [0xff],
        });
        using var handle = reason == "locked" ? File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        var report = CheckSettings(root, 1);
        Assert.IsFalse(report.IsComplete);
        Assert.AreEqual("health-options-unchecked", report.Issues.Single().Code);
        Assert.AreEqual(HealthIssueSeverity.Incomplete, report.Issues.Single().Severity);
    }

    [TestMethod]
    [DataRow(null, "health-resource-config-missing")]
    [DataRow("", "health-resource-config-no-package")]
    [DataRow("# PackedFile *.package\n; PackedFile *.package\nPackedFile *.zip", "health-resource-config-no-package")]
    [DataRow("PackedFile\nPackedFile .package\nPackedFiles *.package\nPackedFile *.package.off", "health-resource-config-no-package")]
    [DataRow("Priority 500\n  packedFILE\tcustom/*\\*.PACKAGE # comment", null)]
    [DataRow("PackedFile \"Custom Content/One.package\"", null)]
    [DataRow("PackedFile *.package", null)]
    public void ResourceConfigRecognizesCustomRulesOnlyInModsScope(string? text, string? code)
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("Mods");
        if (text != null) temp.WriteFile("Mods/Resource.cfg", text);
        using var game = text == null ? null : File.Open(Path.Combine(root, "Resource.cfg"), FileMode.Open,
            FileAccess.ReadWrite, FileShare.ReadWrite);
        var report = CheckSettings(root, 0);
        Assert.AreEqual(code, report.Issues.SingleOrDefault()?.Code);
        if (code != null) Assert.AreEqual(HealthIssueSeverity.Risk, report.Issues.Single().Severity);
        Assert.IsTrue(CheckSettings(root, 0, selected: false).HasNoProblems);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void UnreadableConfigDoesNotHideDisabledMods(bool locked)
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("Mods");
        temp.WriteFile("Options.ini", "[options]\nmodsdisabled=1");
        var path = temp.WriteBytes("Mods/Resource.cfg", locked ? "PackedFile *.package"u8.ToArray() : [0xff]);
        using var handle = locked ? File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        var report = CheckSettings(root, 0);
        Assert.IsFalse(report.IsComplete);
        CollectionAssert.AreEquivalent(new[] { "health-mods-disabled", "health-resource-config-unchecked" },
            report.Issues.Select(issue => issue.Code).ToArray());
        Assert.AreEqual(HealthIssueSeverity.Incomplete, report.Issues.Single(issue => issue.Path == path).Severity);
    }

    private static HealthCheckReport CheckSettings(string root, int scriptCount, bool selected = true)
    {
        var packages = Packages(new([], [], []), []) with
        {
            Sources = [new("source", selected ? root : Path.Combine(root, "child"), 0, "Mods", false, false)],
        };
        return new HealthCheckService().Analyze(packages, Scripts([]) with { DiscoveredArchiveCount = scriptCount },
            root, environment: HealthGameSettings.Read(root, [], true));
    }

    private static HealthCheckReport Analyze(IReadOnlyList<HealthFile>? files = null,
        IReadOnlyList<HealthDirectory>? directories = null, IReadOnlyList<string>? skipped = null,
        IReadOnlyList<PackageConflictScanIssue>? packageIssues = null, IReadOnlyList<ScriptArchiveIssue>? scriptIssues = null,
        IReadOnlyList<ScanSourceSnapshot>? extraSources = null, string? applicationDirectory = null)
    {
        var packages = Packages(new(files ?? [], directories ?? [], skipped ?? [], applicationDirectory), packageIssues ?? []);
        if (extraSources is not null) packages = packages with { Sources = [.. packages.Sources, .. extraSources] };
        return new HealthCheckService().Analyze(packages, Scripts(scriptIssues ?? []), Mods);
    }

    private static PackageConflictScanReport Packages(HealthDiscoverySnapshot? discovery, IReadOnlyList<PackageConflictScanIssue> issues) =>
        new(DateTime.UnixEpoch, DateTime.UnixEpoch, [new("mods", Mods, 0, "Mods", false, false)], 0, 0, [], [], issues)
        { HealthDiscovery = discovery };

    private static ScriptModuleScanReport Scripts(IReadOnlyList<ScriptArchiveIssue> issues) =>
        new(DateTime.UnixEpoch, DateTime.UnixEpoch, [], ScriptModuleLimits.Default, 0, 0, [], 0, [], issues, 0);
}
