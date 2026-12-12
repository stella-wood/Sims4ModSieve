using System.Collections.Frozen;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Diagnostics;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Tray;

namespace Sims4ModSieve.Core.Conflicts;

public interface IPackageConflictScanner
{
    Task<PackageConflictScanReport> ScanAsync(
        PackageConflictScanRequest request,
        IProgress<PackageConflictScanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 候选冲突扫描：读取各 package 的资源索引，建立 TGI → package 的倒排，
/// 列出出现在至少两个不同 package 里的 TGI。
/// </summary>
/// <remarks>
/// 只看索引，不读取、不解压、不比较资源内容，因此结果只是「候选」。
/// package 读取器由调用方注入；Core 不引用任何第三方 package 库。
/// </remarks>
public sealed class PackageConflictScanner(
    IFileSystemAccess fileSystem,
    IPackageIndexReader indexReader,
    string? applicationDirectory = null) : IPackageConflictScanner
{
    public const string PackageExtension = ".package";

    /// <summary>
    /// 索引读取以文件 IO 为主，解析本身不重；并发过高只会让机械硬盘来回寻道。
    /// </summary>
    public static int DefaultMaxDegreeOfParallelism { get; } = Math.Clamp(Environment.ProcessorCount, 1, 4);

    /// <summary>自动档且参与根全部为 SSD 时，package 索引与资源内容采用的并发上限：min(逻辑 CPU, 8)。</summary>
    public static int SsdAutoMaxDegreeOfParallelism => DuplicateHashConcurrencyPolicy.PackageSsdAutoLimit;

    private readonly SourceFileDiscovery _discovery = new(fileSystem, applicationDirectory);

    public Task<PackageConflictScanReport> ScanAsync(
        PackageConflictScanRequest request,
        CancellationToken cancellationToken) =>
        ScanAsync(request, progress: null, cancellationToken);

    public async Task<PackageConflictScanReport> ScanAsync(
        PackageConflictScanRequest request,
        IProgress<PackageConflictScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Sources);

        var parallelism = request.MaxDegreeOfParallelism ?? DefaultMaxDegreeOfParallelism;
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1, nameof(request.MaxDegreeOfParallelism));

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new PackageConflictScanProgress(
            PackageConflictScanPhase.Starting,
            "正在准备扫描…"));

        using var discoveryTiming = ScanPerformance.Measure("Package · 枚举目录和文件信息");
        var startedAt = DateTime.UtcNow;
        var sourceIssues = new List<ScanIssue>();
        var sources = SourceFileDiscovery.NormalizeSources(request.Sources, sourceIssues);
        var validSources = _discovery.ValidateSources(sources, sourceIssues);
        var sourceSnapshots = SourceFileDiscovery.CreateSourceSnapshots(sources);

        progress?.Report(new PackageConflictScanProgress(
            PackageConflictScanPhase.Discovering,
            "正在查找 package 文件…"));

        var health = request.CollectHealthData ? new HealthDiscoveryCollector(
            PathRules.Normalize(applicationDirectory ?? AppContext.BaseDirectory)) : null;
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PackageExtension };
        var discovered = _discovery.DiscoverFiles(
            validSources,
            extensions,
            sourceIssues,
            progress is null
                ? null
                : (message, count) => progress.Report(new PackageConflictScanProgress(
                    PackageConflictScanPhase.Discovering,
                    message,
                    DiscoveredPackageCount: count)),
            cancellationToken, health: health, discovery: request.Discovery);
        var healthDiscovery = health?.Snapshot();
        Dictionary<string, DiscoveredFile> modsFiles = new(PathRules.Comparer);
        var modsComplete = false;
        var modsIssues = new List<ScanIssue>();
        if (request.TrayMods is { ModsRoot: { } modsRoot }
            && SourceFileDiscovery.NormalizeSources([new("tray-mods", modsRoot, Label: "Mods")], modsIssues)
                .FirstOrDefault() is { } modsSource)
        {
            var root = modsSource.Path;
            if (validSources.Any(source => PathRules.IsWithin(root, source.Path))
                && healthDiscovery?.Directories.Any(directory => PathRules.Comparer.Equals(directory.Path, root)) == true)
            {
                modsFiles = discovered.Where(file => PathRules.IsWithin(file.Key, root))
                    .ToDictionary(file => file.Key, file => file.Value, PathRules.Comparer);
                modsComplete = !sourceIssues.Any(issue => PathRules.IsWithin(issue.Path, root))
                    && !healthDiscovery.SkippedPaths.Any(path => PathRules.IsWithin(path, root));
            }
            else
            {
                // 补齐整个 Mods 的发现范围。重叠的 package 在下面合并后只读一次。
                var modsSources = _discovery.ValidateSources([modsSource], modsIssues);
                var modsDiscovery = new HealthDiscoveryCollector(
                    healthDiscovery?.ApplicationDirectory ?? PathRules.Normalize(applicationDirectory ?? AppContext.BaseDirectory),
                    collectDetails: false);
                modsFiles = _discovery.DiscoverFiles(modsSources, extensions, modsIssues, null, cancellationToken, health: modsDiscovery);
                modsComplete = modsSources.Count != 0 && modsIssues.Count == 0 && !modsDiscovery.HasSkippedPaths;
            }
        }
        var allFiles = request.TrayMods is null ? discovered : discovered.Concat(modsFiles)
            .DistinctBy(file => file.Key, PathRules.Comparer)
            .ToDictionary(file => file.Key, file => file.Value, PathRules.Comparer);

        if (request.Options is { } options)
        {
            parallelism = ScanConcurrencyDecision.Resolve("package 索引", options.Concurrency, options.StorageProfile,
                allFiles.Values.Select(file => file.DiscoveryRoot), cancellationToken, options.ConcurrencyDecided,
                request.MaxDegreeOfParallelism, ssdAutoLimit: DuplicateHashConcurrencyPolicy.PackageSsdAutoLimit);
        }

        var bytes = ScanPerformance.CurrentStage is null ? 0 : allFiles.Values.Sum(file => file.DiscoveredStamp.Length);
        if (discoveryTiming is not null)
        {
            discoveryTiming.Files = allFiles.Count;
            discoveryTiming.Bytes = bytes;
        }
        discoveryTiming?.Dispose();
        using var indexTiming = ScanPerformance.Measure("Package · 排序和读取索引", parallelism);
        if (indexTiming is not null)
        {
            indexTiming.Files = allFiles.Count;
            indexTiming.Bytes = bytes;
        }
        // 读取顺序与并发完成顺序都不影响结果：每个结果写回自己在这个数组里的位置。
        var packagePaths = allFiles.Keys
            .OrderBy(path => path, PathRules.OrderComparer)
            .ToArray();
        var results = await ReadIndexesAsync(packagePaths, parallelism, progress, cancellationToken)
            .ConfigureAwait(false);

        if (indexTiming is not null)
        {
            indexTiming.Entries = results.Sum(result => (long)(result.Summary?.ResourceCount ?? 0));
            indexTiming.SkippedFiles = results.Count(result => result.Summary is null);
        }
        indexTiming?.Dispose();
        using var groupingTiming = ScanPerformance.Measure("Package · TGI 分组和生成索引报告");
        progress?.Report(new PackageConflictScanProgress(
            PackageConflictScanPhase.Grouping,
            request.SkipConflictCandidates ? "正在整理资源清单…" : "正在比对资源编号…",
            packagePaths.Length,
            packagePaths.Length,
            packagePaths.Length));

        var issues = sourceIssues.Select(FromScanIssue).ToList();
        var incomplete = new List<string>();
        var analyzed = new List<AnalyzedPackage>();
        var modResources = new Dictionary<ulong, List<TrayModResource>>();
        for (var index = 0; index < packagePaths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = packagePaths[index];
            var outcome = results[index];
            if (request.TrayMods is { } tray && modsFiles.ContainsKey(path))
            {
                if (outcome.Summary is not { } summary) modsComplete = false;
                else foreach (var entry in EnumerateWithCancellation(summary.Resources, cancellationToken))
                {
                    if (entry.Compression == PackageCompression.Deleted || !tray.Instances.Contains(entry.Key.Instance)) continue;
                    if (!modResources.TryGetValue(entry.Key.Instance, out var resources))
                        modResources[entry.Key.Instance] = resources = [];
                    resources.Add(new(entry.Key.Type, path));
                }
            }
            if (!discovered.ContainsKey(path)) continue;
            if (outcome.Summary is not null)
            {
                // 以发现阶段规范化后的路径为准，不依赖读取器怎样拼写路径。
                analyzed.Add(new AnalyzedPackage(packagePaths[index], outcome.Summary));
            }
            else
            {
                incomplete.Add(packagePaths[index]);
                issues.Add(outcome.Issue!);
            }
        }

        IReadOnlyList<PackageConflictCandidate> candidates = request.SkipConflictCandidates
            ? []
            : BuildCandidates(analyzed, validSources, cancellationToken);
        var report = new PackageConflictScanReport(
            startedAt,
            DateTime.UtcNow,
            ReadOnlyLists.Freeze(sourceSnapshots),
            discovered.Count,
            analyzed.Count,
            ReadOnlyLists.Freeze(incomplete),
            candidates,
            OrderIssues(issues))
        {
            HealthDiscovery = healthDiscovery,
            TrayMods = request.TrayMods is null ? null : new(modResources.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<TrayModResource>)pair.Value.Distinct().ToArray()), modsComplete),
            ToolingMetadataTypes = EnumerateWithCancellation(analyzed, cancellationToken)
                .SelectMany(package => package.Summary.ToolingMetadataTypes).ToFrozenSet(),
            ResourceInventories = ReadOnlyLists.Freeze(EnumerateWithCancellation(analyzed, cancellationToken)
                .Select(package => new PackageResourceInventory(
                    package.Path, package.Summary.Stamp, package.Summary.ResourceCount)
                {
                    ResourceTypeCounts = EnumerateWithCancellation(package.Summary.Resources, cancellationToken)
                        .GroupBy(resource => resource.Key.Type)
                        .ToDictionary(group => group.Key, group => group.Count()),
                })),
        };

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new PackageConflictScanProgress(
            PackageConflictScanPhase.Completed,
            request.SkipConflictCandidates ? "资源清单整理完成" :
                candidates.Count == 0 ? "扫描完成，没有发现候选冲突" : $"扫描完成，发现 {candidates.Count} 组候选冲突",
            packagePaths.Length,
            packagePaths.Length,
            packagePaths.Length));

        if (groupingTiming is not null)
        {
            groupingTiming.Files = packagePaths.Length;
            groupingTiming.Bytes = bytes;
            groupingTiming.Entries = indexTiming?.Entries ?? 0;
            groupingTiming.ResultItems = candidates.Count;
        }
        return report;
    }

    private async Task<ReadOutcome[]> ReadIndexesAsync(
        IReadOnlyList<string> packagePaths,
        int parallelism,
        IProgress<PackageConflictScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var results = new ReadOutcome[packagePaths.Count];
        var completed = 0;
        var progressGate = new object();

        progress?.Report(new PackageConflictScanProgress(
            PackageConflictScanPhase.ReadingIndexes,
            packagePaths.Count == 0 ? "没有需要读取的 package" : "正在读取 package 索引…",
            0,
            packagePaths.Count,
            packagePaths.Count));

        // Parallel.ForEachAsync 按并发上限逐个取任务，不会为全部文件一次性创建 Task。
        await Parallel.ForEachAsync(
                Enumerable.Range(0, packagePaths.Count),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = parallelism,
                    CancellationToken = cancellationToken,
                },
                async (index, token) =>
                {
                    results[index] = await ReadOneAsync(packagePaths[index], token).ConfigureAwait(false);

                    // 计数和发送一起排序，避免较早完成的线程最后上报旧计数。
                    lock (progressGate)
                    {
                        var done = ++completed;
                        progress?.Report(new PackageConflictScanProgress(
                            PackageConflictScanPhase.ReadingIndexes,
                            $"正在读取 package 索引（{done}/{packagePaths.Count}）",
                            done,
                            packagePaths.Count,
                            packagePaths.Count));
                    }
                })
            .ConfigureAwait(false);

        return results;
    }

    private async Task<ReadOutcome> ReadOneAsync(string path, CancellationToken cancellationToken)
    {
        PackageReadResult result;
        try
        {
            result = await indexReader.ReadIndexAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 读取器的契约是「可预期的失败返回结果、不抛异常」。越过契约的异常同样只算这一个文件失败，
            // 不能让一个坏文件或一个读取器缺陷中断整次扫描。
            // 内存不足必须向上传播，与底层读取器一致，不能报告为可继续的单文件失败。
            return new ReadOutcome(null, new PackageConflictScanIssue(
                PackageConflictScanIssueCode.UnexpectedReadError,
                PackageConflictScanIssueStage.IndexRead,
                path,
                "读取这个 package 的索引时出现意外错误，已跳过。",
                Detail: $"{exception.GetType().FullName}: {exception.Message}"));
        }

        if (result.Summary is not null)
        {
            return new ReadOutcome(result.Summary, null);
        }

        var issue = result.Issue!;
        return new ReadOutcome(null, new PackageConflictScanIssue(
            issue.Code,
            PackageConflictScanIssueStage.IndexRead,
            path,
            issue.Message,
            ReadStage: issue.Stage,
            Detail: issue.Detail));
    }

    private static IReadOnlyList<PackageConflictCandidate> BuildCandidates(
        IReadOnlyList<AnalyzedPackage> packages,
        IReadOnlyList<NormalizedSource> sources,
        CancellationToken cancellationToken)
    {
        var byKey = new Dictionary<ResourceKey, List<PackageResourceOccurrence>>();
        foreach (var package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceIds = SourceFileDiscovery.SourceIdsFor(package.Path, sources);

            foreach (var entry in package.Summary.Resources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (package.Summary.ToolingMetadataTypes.Contains(entry.Key.Type)) continue;
                if (!byKey.TryGetValue(entry.Key, out var occurrences))
                {
                    occurrences = [];
                    byKey.Add(entry.Key, occurrences);
                }

                occurrences.Add(new PackageResourceOccurrence(
                    entry.Key,
                    package.Path,
                    package.Summary.Stamp,
                    sourceIds,
                    entry.Ordinal,
                    entry.ContentSize,
                    entry.Compression,
                    entry.CompressionRaw));
            }
        }

        // 筛选和结果构建也可能遍历大量资源；在每次枚举时响应取消。
        var orderedCandidates = EnumerateWithCancellation(byKey, cancellationToken)
            .Where(pair => EnumerateWithCancellation(pair.Value, cancellationToken)
                .Select(occurrence => occurrence.PackagePath)
                .Distinct(PathRules.Comparer)
                .Skip(1)
                .Any())
            .OrderBy(pair => pair.Key);

        return ReadOnlyLists.Freeze(EnumerateWithCancellation(orderedCandidates, cancellationToken)
            .Select(pair => new PackageConflictCandidate(
                pair.Key,
                ReadOnlyLists.Freeze(EnumerateWithCancellation(
                    EnumerateWithCancellation(pair.Value, cancellationToken)
                    .OrderBy(occurrence => occurrence.PackagePath, PathRules.OrderComparer)
                    .ThenBy(occurrence => occurrence.Ordinal), cancellationToken)))));
    }

    private static IEnumerable<T> EnumerateWithCancellation<T>(
        IEnumerable<T> items,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static PackageConflictScanIssue FromScanIssue(ScanIssue issue) => new(
        issue.Code,
        issue.Stage switch
        {
            ScanIssueStage.SourceValidation => PackageConflictScanIssueStage.SourceValidation,
            ScanIssueStage.Discovery => PackageConflictScanIssueStage.Discovery,
            ScanIssueStage.Metadata => PackageConflictScanIssueStage.Metadata,
            _ => throw new ArgumentOutOfRangeException(nameof(issue), issue.Stage, "发现阶段不会产生这一类问题。"),
        },
        issue.Path,
        issue.Message,
        issue.SourceId) { LinkTarget = issue.LinkTarget };

    private static IReadOnlyList<PackageConflictScanIssue> OrderIssues(IEnumerable<PackageConflictScanIssue> issues) =>
        ReadOnlyLists.Freeze(issues
            .OrderBy(issue => issue.Stage)
            .ThenBy(issue => issue.Path, PathRules.OrderComparer)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal));

    private sealed record AnalyzedPackage(string Path, PackageIndexSummary Summary);

    private sealed record ReadOutcome(PackageIndexSummary? Summary, PackageConflictScanIssue? Issue);
}
