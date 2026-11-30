using Sims4ModSieve.Core.Duplicates;

namespace Sims4ModSieve.Core.Health;

public sealed record HealthFile(string Path, FileStamp? Stamp = null);

public sealed record HealthDirectory(string Path, IReadOnlyList<string> Entries);

/// <summary>文件发现阶段留下的事实；不重新访问磁盘，未列出的子目录不能当作空目录。</summary>
public sealed record HealthDiscoverySnapshot(
    IReadOnlyList<HealthFile> Files,
    IReadOnlyList<HealthDirectory> Directories,
    IReadOnlyList<string> SkippedPaths,
    string? ApplicationDirectory = null);

public enum HealthIssueGroup { ReadStatus, Structure, Unfinished }

public enum HealthIssueSeverity { Abnormal, Risk, NoEffect, Incomplete }

public enum HealthIssueKind
{
    DamagedFile, ExcessiveDepth, DownloadResidue, UnextractedArchive, EmptyDirectory, ReadIncomplete, ScanScope,
}

public sealed record HealthIssue(HealthIssueGroup Group, string Code, string Path, string Summary,
    bool IsUnchecked = false, string? EntryName = null)
{
    public HealthIssueKind Kind { get; init; } = HealthIssueKind.ReadIncomplete;
    public HealthIssueSeverity Severity { get; init; } = HealthIssueSeverity.Incomplete;
}

public sealed record HealthCheckReport(IReadOnlyList<HealthIssue> Issues, bool IsComplete)
{
    public bool HasNoProblems => IsComplete && Issues.Count == 0;
}
