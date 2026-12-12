using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Diagnostics;
using Sims4ModSieve.Core.Duplicates;

namespace Sims4ModSieve.Core.Scripts;

public interface IScriptModuleScanner
{
    Task<ScriptModuleScanReport> ScanAsync(
        ScriptModuleScanRequest request,
        IProgress<ScriptModuleScanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 脚本模块碰撞扫描：列出每个 .ts4script 里可 import 的模块，找出出现在两个以上归档里的模块名，
/// 并按内容分成相同 / 不同 / 没比完。
/// </summary>
/// <remarks>
/// <para>只读取 zip 结构与条目字节，不执行、不反编译任何代码。
/// 脚本模块和 package 资源是两套东西，碰撞结果不混入 TGI 模型。</para>
/// <para>每个归档只打开一次：列模块和计算内容哈希在同一次读取里完成，
/// 读取前后核对文件戳，中途被改动则整个归档的结果作废。代价是不碰撞的模块也会被读一遍；
/// 脚本归档普遍很小，这比分两轮读、再在两轮之间核对文件版本更简单可靠。</para>
/// <para>按 Python 3.7 的候选顺序与缓存头部规则进行静态比较。
/// 无法确认兼容性的字节码不产生成功哈希；不会执行或反编译代码。</para>
/// </remarks>
public sealed class ScriptModuleScanner(IFileSystemAccess fileSystem, string? applicationDirectory = null) : IScriptModuleScanner
{
    public const string ScriptExtension = ".ts4script";

    private readonly SourceFileDiscovery _discovery = new(fileSystem, applicationDirectory);

    public async Task<ScriptModuleScanReport> ScanAsync(
        ScriptModuleScanRequest request,
        IProgress<ScriptModuleScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Sources);
        var limits = request.Limits ?? ScriptModuleLimits.Default;
        limits.Validate();

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ScriptModuleScanProgress(ScriptModuleScanPhase.Starting, "正在准备扫描…"));

        using var discoveryTiming = ScanPerformance.Measure("脚本 · 枚举目录和文件信息");
        var startedAt = DateTime.UtcNow;
        var sourceIssues = new List<ScanIssue>();
        var sources = SourceFileDiscovery.NormalizeSources(request.Sources, sourceIssues);
        var validSources = _discovery.ValidateSources(sources, sourceIssues);
        var sourceSnapshots = SourceFileDiscovery.CreateSourceSnapshots(sources);

        progress?.Report(new ScriptModuleScanProgress(ScriptModuleScanPhase.Discovering, "正在查找脚本文件…"));
        var discovered = _discovery.DiscoverFiles(
            validSources,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ScriptExtension },
            sourceIssues,
            progress is null
                ? null
                : (message, count) => progress.Report(new ScriptModuleScanProgress(
                    ScriptModuleScanPhase.Discovering,
                    message,
                    DiscoveredArchiveCount: count)),
            cancellationToken, request.Coverage, request.ObserveFile, discovery: request.Discovery);

        var bytes = discoveryTiming is null ? 0 : discovered.Values.Sum(file => file.DiscoveredStamp.Length);
        if (discoveryTiming is not null)
        {
            discoveryTiming.Files = discovered.Count;
            discoveryTiming.Bytes = bytes;
        }
        discoveryTiming?.Dispose();
        using var archiveTiming = ScanPerformance.Measure("脚本 · ZIP 目录、模块读取、解压和哈希", limits.MaxDegreeOfParallelism);
        if (archiveTiming is not null)
        {
            archiveTiming.CountsContent = true;
            archiveTiming.Files = discovered.Count;
            archiveTiming.Bytes = bytes;
        }
        // 每个结果写回自己在数组里的位置，并发完成顺序不影响结果。
        var archivePaths = discovered.Keys
            .OrderBy(path => path, PathRules.OrderComparer)
            .ToArray();
        var budget = new ResourceContentBudget(limits.MaxTotalProcessedBytes);
        var outcomes = new ArchiveOutcome[archivePaths.Length];
        var completed = 0;

        progress?.Report(new ScriptModuleScanProgress(
            ScriptModuleScanPhase.ReadingArchives,
            archivePaths.Length == 0 ? "没有需要读取的脚本文件" : "正在读取脚本文件…",
            0,
            archivePaths.Length,
            archivePaths.Length));

        await Parallel.ForEachAsync(
                Enumerable.Range(0, archivePaths.Length),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = limits.MaxDegreeOfParallelism,
                    CancellationToken = cancellationToken,
                },
                async (index, token) =>
                {
                    outcomes[index] = await ReadArchiveSafelyAsync(archivePaths[index], limits, budget, token)
                        .ConfigureAwait(false);

                    var done = Interlocked.Increment(ref completed);
                    progress?.Report(new ScriptModuleScanProgress(
                        ScriptModuleScanPhase.ReadingArchives,
                        $"正在读取脚本文件（{done}/{archivePaths.Length}）",
                        done,
                        archivePaths.Length,
                        archivePaths.Length));
                })
            .ConfigureAwait(false);

        if (archiveTiming is not null)
        {
            archiveTiming.Entries = archiveTiming.ObservedEntries;
            archiveTiming.ProcessedBytes = budget.ConsumedBytes;
            archiveTiming.SkippedFiles = outcomes.Count(outcome => outcome.Modules is null);
            archiveTiming.FailedEntries = outcomes.Sum(outcome => (long)(outcome.Modules?.Count(module => module.Issue is not null
                && module.Issue.Code != ScriptArchiveIssueCode.PycPythonMismatch) ?? 0));
        }
        archiveTiming?.Dispose();
        using var groupingTiming = ScanPerformance.Measure("脚本 · 模块名比较、分组和生成报告");
        progress?.Report(new ScriptModuleScanProgress(
            ScriptModuleScanPhase.Grouping,
            "正在比对模块名…",
            archivePaths.Length,
            archivePaths.Length,
            archivePaths.Length));

        var issues = sourceIssues.Select(FromScanIssue).ToList();
        var healthIssues = new List<ScriptArchiveIssue>();
        var incomplete = new List<string>();
        var occurrences = new List<ScriptModuleOccurrence>();
        var inventories = new List<ScriptArchiveInventory>();
        for (var index = 0; index < archivePaths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = archivePaths[index];
            var outcome = outcomes[index];
            issues.AddRange(outcome.Issues.Where(issue => issue.Code != ScriptArchiveIssueCode.PycPythonMismatch));
            healthIssues.AddRange(outcome.Issues.Where(issue => issue.Code == ScriptArchiveIssueCode.PycPythonMismatch));
            if (outcome.Modules is null)
            {
                incomplete.Add(path);
                continue;
            }

            // A module the game cannot load cannot collide with a loadable module.
            var modules = outcome.Modules.Where(module => module.Issue?.Code != ScriptArchiveIssueCode.PycPythonMismatch).ToArray();
            var sourceIds = SourceFileDiscovery.SourceIdsFor(path, validSources);
            inventories.Add(new(path, outcome.Stamp,
                ReadOnlyLists.Freeze(modules.Select(module => module.Entry.ModuleName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))
                { EntryCount = outcome.EntryCount });
            occurrences.AddRange(modules.Select(module => new ScriptModuleOccurrence(
                module.Entry.ModuleName,
                path,
                outcome.Stamp,
                sourceIds,
                module.Entry.EntryName,
                module.Entry.Kind,
                module.Entry.Format,
                module.Sha256,
                module.ContentLength,
                module.Issue)));
        }

        var collisions = BuildCollisions(occurrences, cancellationToken);
        var report = new ScriptModuleScanReport(
            startedAt,
            DateTime.UtcNow,
            ReadOnlyLists.Freeze(sourceSnapshots),
            limits,
            archivePaths.Length,
            archivePaths.Length - incomplete.Count,
            ReadOnlyLists.Freeze(incomplete),
            occurrences.Select(occurrence => occurrence.ModuleName).Distinct(StringComparer.Ordinal).Count(),
            collisions,
            OrderIssues(issues),
            budget.ConsumedBytes)
        {
            ArchiveInventories = ReadOnlyLists.Freeze(inventories),
            HealthIssues = OrderIssues(healthIssues),
        };

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ScriptModuleScanProgress(
            ScriptModuleScanPhase.Completed,
            collisions.Count == 0 ? "扫描完成，没有发现模块碰撞" : $"扫描完成，发现 {collisions.Count} 个模块碰撞",
            archivePaths.Length,
            archivePaths.Length,
            archivePaths.Length));
        if (groupingTiming is not null)
        {
            groupingTiming.Files = archivePaths.Length;
            groupingTiming.Bytes = bytes;
            groupingTiming.Entries = occurrences.Count;
            groupingTiming.ResultItems = collisions.Count;
        }
        return report;
    }

    private async Task<ArchiveOutcome> ReadArchiveSafelyAsync(
        string path,
        ScriptModuleLimits limits,
        ResourceContentBudget budget,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ReadArchiveAsync(path, limits, budget, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 一个坏文件或一处缺陷只算这一个归档失败，不中断整次扫描；内存不足照常向上抛。
            return ArchiveOutcome.Failed(Issue(
                ScriptArchiveIssueCode.UnexpectedError,
                ScriptArchiveIssueStage.Unexpected,
                path,
                "读取这个脚本文件时出现意外错误，已跳过。",
                detail: Describe(exception)));
        }
    }

    private async Task<ArchiveOutcome> ReadArchiveAsync(
        string path,
        ScriptModuleLimits limits,
        ResourceContentBudget budget,
        CancellationToken cancellationToken)
    {
        FileStamp before;
        Stream stream;
        try
        {
            before = fileSystem.GetFileStamp(path);
            if (before.Length > limits.MaxArchiveBytes)
            {
                return ArchiveOutcome.Failed(Issue(
                    ScriptArchiveIssueCode.TooLarge,
                    ScriptArchiveIssueStage.Structure,
                    path,
                    "脚本文件大得不正常，已跳过。",
                    detail: $"{before.Length} bytes > {limits.MaxArchiveBytes}"));
            }
            stream = fileSystem.OpenRead(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ArchiveOutcome.Failed(Issue(
                ScriptArchiveIssueCode.AccessFailed,
                ScriptArchiveIssueStage.Access,
                path,
                "无法打开这个脚本文件。",
                detail: Describe(exception)));
        }

        List<ModuleResult> modules;
        int entryCount;
        var issues = new List<ScriptArchiveIssue>();
        await using (stream.ConfigureAwait(false))
        {
            ScriptZipDirectory directory;
            try
            {
                directory = await ScriptZipDirectory.ReadAsync(stream, limits, cancellationToken).ConfigureAwait(false);
            }
            catch (ScriptZipException exception)
            {
                return ArchiveOutcome.Failed(Issue(exception.Code, ScriptArchiveIssueStage.Structure,
                    path, "这个脚本文件的 ZIP 结构无法分析。", detail: exception.Message));
            }

            ScanPerformance.CurrentStage?.ObserveEntries(directory.Entries.Count);
            entryCount = directory.Entries.Count;
            var selected = ScriptModuleNames.GetCandidates(directory.Entries, entry => entry.Name);
            modules = new List<ModuleResult>(selected.Count);
            foreach (var candidates in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ModuleResult? result = null;
                ModuleResult? pythonMismatch = null;
                var allCandidatesRejected = true;
                foreach (var candidate in candidates.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = candidates.Entries.FirstOrDefault(other =>
                        other.Entry.Kind == candidate.Entry.Kind
                        && other.Entry.Format == ScriptModuleFormat.Source);
                    using var hasher = new ScriptModuleContentHasher(candidate.Entry.Format, source?.Value.DosTimestamp);
                    long length;
                    // An unreadable candidate prevents confirming that every fallback is rejected.
                    allCandidatesRejected = false;
                    try
                    {
                        length = await directory.ReadEntryAsync(stream, candidate.Value, limits, budget,
                            hasher.Append, cancellationToken).ConfigureAwait(false);
                    }
                    catch (ScriptZipException exception)
                    {
                        result = ModuleResult.Failed(candidate.Entry, Issue(exception.Code,
                            exception.Code == ScriptArchiveIssueCode.BudgetExhausted
                                ? ScriptArchiveIssueStage.Budget : ScriptArchiveIssueStage.Entry,
                            path, "这个模块没有完成比较。", entryName: candidate.Entry.EntryName,
                            detail: exception.Message));
                        break;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        result = ModuleResult.Failed(candidate.Entry, Issue(ScriptArchiveIssueCode.EntryCorrupt,
                            ScriptArchiveIssueStage.Entry, path, "这个模块读不出来，没有比较。",
                            entryName: candidate.Entry.EntryName, detail: Describe(exception)));
                        break;
                    }

                    var content = hasher.Finish();
                    if (content.Disposition == ScriptPycDisposition.Comparable)
                    {
                        result = new ModuleResult(candidate.Entry, content.Sha256, length, null);
                        break;
                    }

                    result = ModuleResult.Failed(candidate.Entry, Issue(content.IssueCode!,
                        ScriptArchiveIssueStage.Entry, path, content.IssueCode == ScriptArchiveIssueCode.PycPythonMismatch
                            ? content.Detail! : "无法确认这个字节码模块可用于比较。",
                        entryName: candidate.Entry.EntryName, detail: content.Detail));
                    if (content.Disposition != ScriptPycDisposition.TryNextCandidate) break;
                    allCandidatesRejected = true;
                    if (content.IssueCode == ScriptArchiveIssueCode.PycPythonMismatch) pythonMismatch ??= result;
                }

                if (allCandidatesRejected && pythonMismatch is not null) result = pythonMismatch;
                if (result is not null)
                {
                    modules.Add(result);
                    if (result.Issue is not null) issues.Add(result.Issue);
                }
            }
        }

        FileStamp after;
        try
        {
            after = fileSystem.GetFileStamp(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ArchiveOutcome.Failed(Issue(
                ScriptArchiveIssueCode.AccessFailed,
                ScriptArchiveIssueStage.Access,
                path,
                "读取后无法再次确认这个脚本文件的状态。",
                detail: Describe(exception)));
        }

        if (after != before)
        {
            // 中途被改过，读到的条目可能来自新旧两个版本，整份作废。
            return ArchiveOutcome.Failed(Issue(
                ScriptArchiveIssueCode.ChangedDuringRead,
                ScriptArchiveIssueStage.Stability,
                path,
                "读取期间这个脚本文件被改动了，结果已作废，请重新扫描。"));
        }

        return new ArchiveOutcome(before, modules, issues, entryCount);
    }

    private static IReadOnlyList<ScriptModuleCollision> BuildCollisions(
        IEnumerable<ScriptModuleOccurrence> occurrences,
        CancellationToken cancellationToken) =>
        ReadOnlyLists.Freeze(occurrences
            .GroupBy(occurrence => occurrence.ModuleName, StringComparer.Ordinal)
            .Where(group => group.Select(occurrence => occurrence.ArchivePath).Distinct(PathRules.Comparer).Skip(1).Any())
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ordered = group
                    .OrderBy(occurrence => occurrence.ArchivePath, PathRules.OrderComparer)
                    .ToArray();
                var contentGroups = ordered
                    .Where(occurrence => occurrence.IsSuccess)
                    .GroupBy(occurrence => (occurrence.Kind, occurrence.Format, occurrence.Sha256))
                    .Select(byHash => new ScriptModuleContentGroup(byHash.Key.Sha256!, ReadOnlyLists.Freeze(byHash)))
                    .OrderByDescending(byHash => byHash.Occurrences.Count)
                    .ThenBy(byHash => byHash.Occurrences[0].ArchivePath, PathRules.Comparer)
                    .ThenBy(byHash => byHash.Sha256, StringComparer.Ordinal);
                return new ScriptModuleCollision(
                    group.Key,
                    ReadOnlyLists.Freeze(contentGroups),
                    ReadOnlyLists.Freeze(ordered.Where(occurrence => !occurrence.IsSuccess)));
            }));

    private static ScriptArchiveIssue FromScanIssue(ScanIssue issue) => new(
        issue.Code,
        issue.Stage switch
        {
            ScanIssueStage.SourceValidation => ScriptArchiveIssueStage.SourceValidation,
            ScanIssueStage.Discovery => ScriptArchiveIssueStage.Discovery,
            ScanIssueStage.Metadata => ScriptArchiveIssueStage.Metadata,
            _ => throw new ArgumentOutOfRangeException(nameof(issue), issue.Stage, "发现阶段不会产生这一类问题。"),
        },
        issue.Path,
        issue.Message,
        issue.SourceId) { LinkTarget = issue.LinkTarget };

    private static IReadOnlyList<ScriptArchiveIssue> OrderIssues(IEnumerable<ScriptArchiveIssue> issues) =>
        ReadOnlyLists.Freeze(issues
            .OrderBy(issue => issue.Stage)
            .ThenBy(issue => issue.Path, PathRules.OrderComparer)
            .ThenBy(issue => issue.EntryName, StringComparer.Ordinal)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal));

    private static ScriptArchiveIssue Issue(
        string code,
        ScriptArchiveIssueStage stage,
        string path,
        string message,
        string? entryName = null,
        string? detail = null) =>
        new(code, stage, path, message, EntryName: entryName, Detail: detail);

    private static string Describe(Exception exception) => $"{exception.GetType().FullName}: {exception.Message}";

    private sealed record ModuleResult(ScriptModuleEntry Entry, string? Sha256, long? ContentLength, ScriptArchiveIssue? Issue)
    {
        public static ModuleResult Failed(ScriptModuleEntry entry, ScriptArchiveIssue issue) => new(entry, null, null, issue);
    }

    private sealed record ArchiveOutcome(
        FileStamp Stamp,
        IReadOnlyList<ModuleResult>? Modules,
        IReadOnlyList<ScriptArchiveIssue> Issues,
        int? EntryCount = null)
    {
        public static ArchiveOutcome Failed(ScriptArchiveIssue issue) => new(default, null, [issue]);
    }
}
