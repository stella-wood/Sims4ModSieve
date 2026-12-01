using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Desktop.ViewModels;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class HealthResultSessionTests
{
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

    private static HealthResultSession Session(params HealthIssue[] issues)
    {
        var session = new HealthResultSession();
        session.ReplaceReport(new(issues, true), new HashSet<string>());
        return session;
    }

    private static HealthIssue Finding(string name, HealthIssueKind kind, HealthIssueSeverity severity) =>
        new(HealthIssueGroup.Structure, kind.ToString(), Path.GetFullPath(name), "说明") { Kind = kind, Severity = severity };
}
