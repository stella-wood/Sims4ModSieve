using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Tray;

namespace Sims4ModSieve.Core.Health;

public sealed record HealthFile(string Path, FileStamp? Stamp = null);

public sealed record HealthDirectory(string Path, IReadOnlyList<string> Entries, FileIdentity? Identity = null);

/// <summary>文件发现阶段留下的事实；不重新访问磁盘，未列出的子目录不能当作空目录。</summary>
public sealed record HealthDiscoverySnapshot(
    IReadOnlyList<HealthFile> Files,
    IReadOnlyList<HealthDirectory> Directories,
    IReadOnlyList<string> SkippedPaths,
    string? ApplicationDirectory = null)
{
    public IReadOnlyList<string> OnlineOnlyPaths { get; init; } = [];
}

public enum HealthIssueGroup { ReadStatus, Structure, Unfinished, Environment }

public enum HealthIssueSeverity { Abnormal, Risk, NoEffect, Incomplete }

public enum HealthIssueCertainty { Confirmed, Possible }

public enum HealthTargetKind { File, Directory, Environment }

public sealed record HealthEnvironmentSnapshot(IReadOnlyList<string> OneDriveRoots,
    bool OneDriveRootsAvailable = true, long? ThumbnailCacheSize = null, bool ThumbnailCacheUnavailable = false)
{
    public int PackageDepth { get; init; } = HealthCheckService.MaxPackageDepth;
    internal ResourceConfig Config { get; init; }
    internal ModEnablement Enablement { get; init; }
}

public enum HealthIssueKind
{
    DamagedFile, ExcessiveDepth, DownloadResidue, UnextractedArchive, EmptyDirectory, ReadIncomplete, ScanScope,
    OneDriveSource, ThumbnailCache, EmptyPackage, EmptyScript, ScriptNotLoadable, ModEnablement, ResourceConfig, OnlineOnlyFile,
}

public sealed record HealthIssue(HealthIssueGroup Group, string Code, string Path, string Summary,
    bool IsUnchecked = false, string? EntryName = null)
{
    public HealthIssueKind Kind { get; init; } = HealthIssueKind.ReadIncomplete;
    public HealthIssueSeverity Severity { get; init; } = HealthIssueSeverity.Incomplete;
    public HealthIssueCertainty Certainty { get; init; } = HealthIssueCertainty.Confirmed;
    public HealthTargetKind TargetKind { get; init; } = HealthTargetKind.File;
    public FileStamp? Stamp { get; init; }
    public FileIdentity? DirectoryIdentity { get; init; }
    public long? Size { get; init; }
    public int? Depth { get; init; }
    public int PackageDepthLimit { get; init; } = HealthCheckService.MaxPackageDepth;
}

public sealed record HealthCheckReport(IReadOnlyList<HealthIssue> Issues, bool IsComplete)
{
    public TrayCcReport? Tray { get; init; }
    public bool HasNoProblems => IsComplete && Issues.Count == 0 && Tray is not { PossiblyMissingEntryCount: > 0 };
}
