using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Health;

namespace Sims4ModSieve.Core.Duplicates;

/// <summary>
/// 扫描来源的规范化、校验与文件发现。重复文件扫描与候选冲突扫描共用这一份，
/// 使「同一个物理文件只处理一次」「不跟随 reparse point」「单个目录失败不影响其他来源」
/// 这些规则在两处保持一致。
/// </summary>
internal sealed class SourceFileDiscovery(IFileSystemAccess fileSystem, string? applicationDirectory = null)
{
    private readonly ApplicationDirectoryGuard applicationGuard = new(applicationDirectory);

    public static IReadOnlyList<NormalizedSource> NormalizeSources(
        IReadOnlyList<ScanSource> requestedSources,
        List<ScanIssue> issues)
    {
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<NormalizedSource>();

        for (var inputIndex = 0; inputIndex < requestedSources.Count; inputIndex++)
        {
            var source = requestedSources[inputIndex];
            if (!source.Enabled)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(source.Id) || !seenIds.Add(source.Id))
            {
                issues.Add(new ScanIssue(
                    "invalid-source-id",
                    ScanIssueStage.SourceValidation,
                    source.Path,
                    "Enabled scan sources must have unique, non-empty identifiers.",
                    source.Id));
                continue;
            }

            try
            {
                var path = PathRules.Normalize(source.Path);
                normalized.Add(new NormalizedSource(
                    source.Id,
                    path,
                    source.Order,
                    string.IsNullOrWhiteSpace(source.Label) ? path : source.Label.Trim(),
                    PathRules.Depth(path),
                    inputIndex));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                issues.Add(new ScanIssue(
                    "invalid-source-path",
                    ScanIssueStage.SourceValidation,
                    source.Path,
                    exception.Message,
                    source.Id));
            }
        }

        return normalized
            .OrderBy(source => source.Order)
            .ThenBy(source => source.InputIndex)
            .ToArray();
    }

    public IReadOnlyList<NormalizedSource> ValidateSources(
        IReadOnlyList<NormalizedSource> sources,
        List<ScanIssue> issues)
    {
        var valid = new List<NormalizedSource>();
        foreach (var source in sources)
        {
            if (!fileSystem.DirectoryExists(source.Path))
            {
                issues.Add(new ScanIssue(
                    "source-not-found",
                    ScanIssueStage.SourceValidation,
                    source.Path,
                    "找不到这个文件夹，可能已被移动、改名，或所在的磁盘没有连接。",
                    source.Id));
                continue;
            }

            try
            {
                if ((fileSystem.GetAttributes(source.Path) & FileAttributes.ReparsePoint) != 0)
                {
                    issues.Add(LinkIssue("source-is-reparse-point", ScanIssueStage.SourceValidation,
                        source.Path, source.Id, "这个文件夹是链接（联接或符号链接），为了安全没有跟进去扫描。"));
                    continue;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                issues.Add(new ScanIssue(
                    "source-metadata-failed",
                    ScanIssueStage.SourceValidation,
                    source.Path,
                    exception.Message,
                    source.Id));
                continue;
            }

            valid.Add(source);
        }

        issues.RemoveAll(issue => issue.Code == "source-is-reparse-point"
            && issue.LinkTarget is { } target && IsTargetCovered(target, valid));
        return valid;
    }

    /// <param name="reportProgress">
    /// 发现阶段的进度回调：（给玩家看的消息，目前已发现的文件数）。
    /// 两种扫描各自把它包装成自己的进度模型。
    /// </param>
    public Dictionary<string, DiscoveredFile> DiscoverFiles(
        IReadOnlyList<NormalizedSource> sources,
        HashSet<string>? extensions,
        List<ScanIssue> issues,
        Action<string, int>? reportProgress,
        CancellationToken cancellationToken,
        ScanCoverage? coverage = null,
        Action<string>? observeFile = null,
        HealthDiscoveryCollector? health = null,
        ScanDiscovery? discovery = null)
    {
        var files = new Dictionary<string, DiscoveredFile>(PathRules.Comparer);
        var healthDetails = health is { CollectDetails: true } ? health : null;
        IReadOnlyList<string> Enumerate(string directory)
        {
            if (healthDetails is null || fileSystem is not PhysicalFileSystemAccess || !OperatingSystem.IsWindows())
                return fileSystem.EnumerateFileSystemEntries(directory);

            // RECALL_ON_OPEN 只在目录枚举里提供，后续 GetAttributes 可能已经看不到。
            return new DirectoryInfo(directory).EnumerateFileSystemInfos().Select(entry =>
            {
                healthDetails.ObserveAttributes(entry.FullName, entry.Attributes);
                return entry.FullName;
            }).ToArray();
        }

        var explicitRoots = sources.Select(source => source.Path).ToHashSet(PathRules.Comparer);
        var roots = sources
            .GroupBy(source => source.Path, PathRules.Comparer)
            .Select(group => group.First())
            .OrderByDescending(source => source.Depth)
            .ThenBy(source => source.Order)
            .ThenBy(source => source.InputIndex);

        foreach (var source in roots)
        {
            reportProgress?.Invoke($"正在查看 {source.Label}…", files.Count);

            var pending = new Stack<string>();
            pending.Push(source.Path);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = pending.Pop();
                if (applicationGuard.Contains(directory)) { health?.Skip(directory); continue; }
                IReadOnlyList<string> entries;
                FileIdentity? directoryIdentity = null;
                if (healthDetails is not null)
                {
                    try { directoryIdentity = fileSystem.GetDirectoryIdentity(directory); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                }

                try
                {
                    entries = discovery?.Enumerate(fileSystem, directory, Enumerate) ?? Enumerate(directory);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    issues.Add(new ScanIssue(
                        "directory-enumeration-failed",
                        ScanIssueStage.Discovery,
                        directory,
                        exception.Message,
                        source.Id));
                    continue;
                }

                coverage?.Observe(directory, entries);
                if (healthDetails is not null)
                {
                    try
                    {
                        if (directoryIdentity != fileSystem.GetDirectoryIdentity(directory)) directoryIdentity = null;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    { directoryIdentity = null; }
                    healthDetails.ObserveDirectory(directory, entries, directoryIdentity);
                }
                foreach (var entry in entries.OrderBy(path => path, PathRules.OrderComparer))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string path;
                    FileAttributes attributes;

                    try
                    {
                        path = PathRules.Normalize(entry);
                        if (applicationGuard.Contains(path)) { health?.Skip(path); continue; }
                        attributes = discovery?.GetAttributes(fileSystem, directory, path) ?? fileSystem.GetAttributes(path);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        issues.Add(new ScanIssue(
                            "entry-metadata-failed",
                            ScanIssueStage.Metadata,
                            entry,
                            exception.Message,
                            source.Id));
                        continue;
                    }

                    if (fileSystem is not PhysicalFileSystemAccess) healthDetails?.ObserveAttributes(path, attributes);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        health?.Skip(path);
                        var issue = LinkIssue("reparse-point-skipped", ScanIssueStage.Discovery,
                            path, source.Id, "这是一个链接（联接或符号链接），为了安全没有跟进去扫描。");
                        if (issue.LinkTarget is not { } target || !IsTargetCovered(target, sources)) issues.Add(issue);
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (!PathRules.Comparer.Equals(path, source.Path) && explicitRoots.Contains(path))
                        {
                            continue;
                        }

                        pending.Push(path);
                        continue;
                    }

                    observeFile?.Invoke(path);
                    healthDetails?.ObserveFile(path);
                    if (extensions is not null && !extensions.Contains(Path.GetExtension(path)))
                    {
                        continue;
                    }

                    if (files.ContainsKey(path))
                    {
                        continue;
                    }

                    try
                    {
                        var stamp = fileSystem.GetFileStamp(path);
                        files.Add(path, new DiscoveredFile(path, stamp, source.Path));
                        healthDetails?.ObserveFile(path, stamp);
                        if (files.Count % 100 == 0)
                        {
                            reportProgress?.Invoke($"已找到 {files.Count:N0} 个文件…", files.Count);
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        issues.Add(new ScanIssue(
                            "file-metadata-failed",
                            ScanIssueStage.Metadata,
                            path,
                            exception.Message,
                            source.Id));
                    }
                }
            }
        }

        return files;
    }

    // 游戏会跟随链接加载里面的 mod，玩家需要知道真实位置才能把它加进扫描范围。
    private ScanIssue LinkIssue(string code, ScanIssueStage stage, string path, string sourceId, string text)
    {
        var target = fileSystem.GetLinkTarget(path);
        return new(code, stage, path, target is null ? text : $"{text}真实位置：{target}", sourceId)
        { LinkTarget = target };
    }

    private bool IsTargetCovered(string target, IReadOnlyList<NormalizedSource> sources)
    {
        if (applicationGuard.Contains(target)) return false;
        foreach (var source in sources.Where(source => PathRules.IsWithin(target, source.Path)))
        {
            try
            {
                // 范围内还有一层链接时，发现阶段仍会跳过，不能当作已经覆盖。
                var current = target;
                while ((fileSystem.GetAttributes(current) & FileAttributes.ReparsePoint) == 0)
                {
                    if (PathRules.Comparer.Equals(current, source.Path)) return true;
                    current = Path.GetDirectoryName(current)!;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    public static IReadOnlyList<ScanSourceSnapshot> CreateSourceSnapshots(IReadOnlyList<NormalizedSource> sources)
    {
        return sources.Select(source => new ScanSourceSnapshot(
                source.Id,
                source.Path,
                source.Order,
                source.Label,
                sources.Any(other => PathRules.IsStrictDescendant(source.Path, other.Path)),
                sources.Any(other => PathRules.IsStrictDescendant(other.Path, source.Path))))
            .ToArray();
    }

    public static HashSet<string>? NormalizeExtensions(IReadOnlyCollection<string>? extensions)
    {
        if (extensions is null || extensions.Count == 0)
        {
            return null;
        }

        return extensions
            .Where(extension => !string.IsNullOrWhiteSpace(extension))
            .Select(extension => extension.Trim())
            .Select(extension => extension.StartsWith('.') ? extension : $".{extension}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> SourceIdsFor(string path, IReadOnlyList<NormalizedSource> sources) =>
        ReadOnlyLists.Freeze(sources
            .Where(source => PathRules.IsWithin(path, source.Path))
            .OrderBy(source => source.Order)
            .ThenBy(source => source.InputIndex)
            .Select(source => source.Id));

    public static IReadOnlyList<ScanIssue> OrderIssues(IEnumerable<ScanIssue> issues) => issues
        .OrderBy(issue => issue.Stage)
        .ThenBy(issue => issue.Path, PathRules.Comparer)
        .ThenBy(issue => issue.Code, StringComparer.Ordinal)
        .ToArray();
}

internal sealed record NormalizedSource(
    string Id,
    string Path,
    int Order,
    string Label,
    int Depth,
    int InputIndex);

internal sealed record DiscoveredFile(string Path, FileStamp DiscoveredStamp, string DiscoveryRoot);
