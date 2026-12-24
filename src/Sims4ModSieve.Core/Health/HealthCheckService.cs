using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;

namespace Sims4ModSieve.Core.Health;

public sealed class HealthCheckService
{
    public const int MaxPackageDepth = 5;
    public const int PackageDepthUpperBound = 10;
    public const int MaxScriptDepth = 1;

    /// <summary>手动设置的 package 检测层数；未设置或无效时为 null，由调用方改用自动识别结果。</summary>
    public static int? NormalizePackageDepthOverride(int? saved) =>
        saved is { } limit && limit >= 0 ? Math.Min(limit, PackageDepthUpperBound) : null;

    public HealthCheckReport Analyze(PackageConflictScanReport packages, ScriptModuleScanReport scripts,
        string? modsRoot, CancellationToken cancellationToken = default, HealthEnvironmentSnapshot? environment = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var packageDepth = environment?.PackageDepth ?? MaxPackageDepth;
        var issues = new List<HealthIssue>();
        var seen = new HashSet<(string Path, string Code, string? Entry)>();
        var affectedPaths = new HashSet<string>(PathRules.Comparer);
        var stamps = new Dictionary<string, FileStamp>(PathRules.Comparer);
        foreach (var file in packages.ResourceInventories) stamps.TryAdd(file.Path, file.ScannedStamp);
        foreach (var file in scripts.ArchiveInventories) stamps.TryAdd(file.Path, file.ScannedStamp);
        if (packages.HealthDiscovery is { } metadata)
            foreach (var file in metadata.Files)
                if (file.Stamp is { } stamp) stamps.TryAdd(file.Path, stamp);
        void Add(HealthIssue issue)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seen.Add((issue.Path.ToUpperInvariant(), issue.Code, issue.EntryName)))
            {
                var (kind, severity) = Classify(issue);
                var stamp = issue.Stamp;
                if (stamp is null && stamps.TryGetValue(issue.Path, out var scanned)) stamp = scanned;
                var target = kind == HealthIssueKind.EmptyDirectory || kind == HealthIssueKind.ScanScope
                    && (issue.Code is "source-not-found" or "invalid-source-path" or "invalid-source-id" or "source-is-reparse-point"
                        or "directory-enumeration-failed" or "source-metadata-failed" or "health-mods-root-unavailable" or "health-discovery-unavailable"
                        || Path.GetExtension(issue.Path).ToLowerInvariant() is not (".package" or ".ts4script" or ".zip" or ".rar" or ".7z" or ".part" or ".crdownload" or ".tmp" or ".download"))
                    ? HealthTargetKind.Directory : issue.TargetKind;
                issues.Add(issue with { Kind = kind, Severity = severity, Stamp = stamp, TargetKind = target,
                    Certainty = kind == HealthIssueKind.DownloadResidue ? HealthIssueCertainty.Possible : issue.Certainty });
                affectedPaths.Add(issue.Path);
            }
        }

        foreach (var issue in packages.Issues)
            Add(new(HealthIssueGroup.ReadStatus, issue.Code, issue.Path, ReadSummary(issue.Code), !IsDefinitiveFinding(issue.Code)));
        foreach (var issue in scripts.Issues.Concat(scripts.HealthIssues))
            Add(new(HealthIssueGroup.ReadStatus, issue.Code, issue.Path,
                issue.Code == ScriptArchiveIssueCode.PycPythonMismatch ? issue.Message : ReadSummary(issue.Code),
                !IsDefinitiveFinding(issue.Code), issue.EntryName));
        foreach (var path in packages.IncompletePackagePaths)
            if (!affectedPaths.Contains(path))
                Add(new(HealthIssueGroup.ReadStatus, "health-package-unchecked", path, "这个 package 未完成检查", true));
        foreach (var path in scripts.IncompleteArchivePaths)
            if (!affectedPaths.Contains(path))
                Add(new(HealthIssueGroup.ReadStatus, "health-script-unchecked", path, "这个脚本文件未完成检查", true));

        foreach (var file in packages.ResourceInventories.Where(file => file.ResourceCount == 0))
            Add(new(HealthIssueGroup.Structure, "health-empty-package", file.Path,
                "这个 package 能正常读取，但里面没有任何资源。如果原本应该是 Mod，请核对下载来源"));
        foreach (var file in scripts.ArchiveInventories.Where(file => file.EntryCount == 0))
            Add(new(HealthIssueGroup.Structure, "health-empty-script", file.Path,
                "这个脚本压缩包能打开，但里面没有任何条目。如果原本应该是脚本 Mod，请核对下载来源"));

        string? root = null;
        try { if (!string.IsNullOrWhiteSpace(modsRoot)) root = PathRules.Normalize(modsRoot); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { }
        if (root is null)
            Add(new(HealthIssueGroup.ReadStatus, "health-mods-root-unavailable", modsRoot ?? "",
                "未设置有效的 Mods 文件夹，未检查文件层级与 Mods 内未解压的压缩包", true));

        if (environment is not null)
        {
            foreach (var source in packages.Sources)
            {
                if (!environment.OneDriveRootsAvailable)
                    Add(new(HealthIssueGroup.Environment, "health-onedrive-unchecked", source.Path,
                        "无法确认此来源是否位于 OneDrive 同步范围，本项检查未完成", true) { TargetKind = HealthTargetKind.Environment });
                else if (environment.OneDriveRoots.Any(syncRoot => PathRules.Comparer.Equals(source.Path, syncRoot)
                    || source.Path.StartsWith(Path.EndsInDirectorySeparator(syncRoot) ? syncRoot : syncRoot + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)))
                    Add(new(HealthIssueGroup.Environment, "health-onedrive-source", source.Path,
                        "Mods 放在 OneDrive 同步的文件夹里，同步和按需下载可能让游戏读不到文件，建议把 Mods 移到不同步的位置")
                        { TargetKind = HealthTargetKind.Environment });
            }
            if (root is not null && packages.Sources.Any(source => PathRules.Comparer.Equals(source.Path, root))
                && Path.GetDirectoryName(root) is { } parent)
            {
                var optionsPath = Path.Combine(parent, "Options.ini");
                if (environment.Enablement == ModEnablement.ModsDisabled)
                    Add(new(HealthIssueGroup.Environment, "health-mods-disabled", optionsPath,
                        "游戏设置中未启用 Mod，所有 Mod 均不会加载") { TargetKind = HealthTargetKind.Environment });
                else if (environment.Enablement == ModEnablement.ScriptsDisabled && scripts.DiscoveredArchiveCount > 0)
                    Add(new(HealthIssueGroup.Environment, "health-scripts-disabled", optionsPath,
                        "游戏设置中未启用脚本 Mod，脚本 Mod 不会加载") { TargetKind = HealthTargetKind.Environment });
                else if (environment.Enablement == ModEnablement.Unavailable)
                    Add(new(HealthIssueGroup.Environment, "health-options-unchecked", optionsPath,
                        "无法读取游戏设置，未检查 Mod 是否启用", true) { TargetKind = HealthTargetKind.Environment });

                var configPath = Path.Combine(root, "Resource.cfg");
                if (environment.Config == ResourceConfig.Missing)
                    Add(new(HealthIssueGroup.Environment, "health-resource-config-missing", configPath,
                        "Mods 文件夹中缺少 Resource.cfg，游戏可能无法加载 Mod") { TargetKind = HealthTargetKind.Environment });
                else if (environment.Config == ResourceConfig.NoPackageRule)
                    Add(new(HealthIssueGroup.Environment, "health-resource-config-no-package", configPath,
                        "Resource.cfg 中没有加载 package 的规则，游戏可能无法加载 Mod") { TargetKind = HealthTargetKind.Environment });
                else if (environment.Config == ResourceConfig.Unavailable)
                    Add(new(HealthIssueGroup.Environment, "health-resource-config-unchecked", configPath,
                        "无法读取 Resource.cfg，未检查加载规则", true) { TargetKind = HealthTargetKind.Environment });

                var cachePath = Path.Combine(parent, "localthumbcache.package");
                if (environment.ThumbnailCacheUnavailable)
                    Add(new(HealthIssueGroup.Environment, "health-thumbnail-cache-unchecked", cachePath,
                        "无法读取缩略图缓存大小，本项检查未完成", true) { TargetKind = HealthTargetKind.Environment });
                else if (environment.ThumbnailCacheSize is { } size)
                    Add(new(HealthIssueGroup.Environment, "health-thumbnail-cache", cachePath,
                        $"缩略图缓存当前 {FormatSize(size)}。游戏卡顿或缩略图错乱时，可以关闭游戏后手动删除，游戏会自动重新生成。")
                        { TargetKind = HealthTargetKind.Environment, Size = size });
            }
        }

        if (packages.HealthDiscovery is not { } discovery)
        {
            Add(new(HealthIssueGroup.ReadStatus, "health-discovery-unavailable", packages.Sources.FirstOrDefault()?.Path ?? "",
                "未取得完整目录信息，请重新检查", true));
        }
        else
        {
            foreach (var path in discovery.OnlineOnlyPaths)
                Add(new(HealthIssueGroup.Environment, "health-online-only-file", path,
                    "文件内容不在本机，游戏可能无法读取") { TargetKind = HealthTargetKind.Environment });

            foreach (var file in discovery.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(file.Path).ToLowerInvariant();
                if (extension is ".part" or ".crdownload" or ".tmp" or ".download")
                    Add(new(HealthIssueGroup.Unfinished, "health-download-residue", file.Path, "可能是尚未完成的下载或临时文件"));
                if (root is null || !PathRules.IsStrictDescendant(file.Path, root)) continue;
                if (extension is ".zip" or ".rar" or ".7z")
                    Add(new(HealthIssueGroup.Unfinished, "health-unextracted-archive", file.Path, "Mods 文件夹里有未解压的压缩包"));
                if (extension is not (".package" or ".ts4script")) continue;
                var relativeDirectory = Path.GetRelativePath(root, Path.GetDirectoryName(file.Path)!);
                var depth = relativeDirectory == "." ? 0 : relativeDirectory.Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Length;
                if (extension == ".package" && depth > packageDepth)
                    Add(new(HealthIssueGroup.Structure, "health-package-too-deep", file.Path,
                        "超过当前判断层数，游戏可能无法加载这个文件") { Depth = depth, PackageDepthLimit = packageDepth });
                if (extension == ".ts4script" && depth > MaxScriptDepth)
                    Add(new(HealthIssueGroup.Structure, "health-script-too-deep", file.Path,
                        "脚本放得太深，游戏只读取 Mods 下最多一层子文件夹里的脚本") { Depth = depth });
            }

            foreach (var path in discovery.SkippedPaths)
                if (!affectedPaths.Contains(path))
                    Add(new(HealthIssueGroup.ReadStatus, "health-path-skipped", path, "此位置已跳过，未完成检查", true));

            // 按子目录到父目录汇总；未成功枚举的条目不会进入 empty，因此不能证明父目录为空。
            var empty = new HashSet<string>(PathRules.Comparer);
            var directoryIdentities = discovery.Directories.ToDictionary(directory => directory.Path,
                directory => directory.Identity, PathRules.Comparer);
            var skipped = discovery.SkippedPaths.ToHashSet(PathRules.Comparer);
            foreach (var directory in discovery.Directories.OrderByDescending(directory => PathRules.Depth(directory.Path)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!skipped.Contains(directory.Path) && directory.Entries.All(empty.Contains)) empty.Add(directory.Path);
            }
            var roots = packages.Sources.Select(source => source.Path)
                .Concat(new[] { root, discovery.ApplicationDirectory }.OfType<string>()).ToArray();
            var candidates = empty.Where(path => !roots.Any(source => PathRules.IsWithin(source, path))
                    && (discovery.ApplicationDirectory is null || !PathRules.IsWithin(path, discovery.ApplicationDirectory)))
                .ToHashSet(PathRules.Comparer);
            foreach (var path in candidates.Order(PathRules.Comparer))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Path.GetDirectoryName(path) is not { } parent || !candidates.Contains(parent))
                    Add(new(HealthIssueGroup.Structure, "health-empty-directory", path, "空文件夹（包括其中的空子文件夹）")
                        { DirectoryIdentity = directoryIdentities[path] });
            }
        }

        var ordered = issues.OrderBy(issue => issue.Group).ThenBy(issue => issue.Path, PathRules.Comparer)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal).ThenBy(issue => issue.EntryName, StringComparer.Ordinal).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new(Array.AsReadOnly(ordered), !ordered.Any(issue => issue.IsUnchecked));
    }

    /// <summary>读完了、确认文件本身有问题（损坏、不完整或版本不符）；这类结果算检查完成，不算「未完成检查」。</summary>
    private static bool IsDefinitiveFinding(string code) => code is PackageReadIssueCode.TooSmallForHeader
        or PackageReadIssueCode.MagicMismatch or PackageReadIssueCode.IndexOutOfBounds
        or PackageReadIssueCode.IndexSizeMismatch
        or ScriptArchiveIssueCode.NotZip or ScriptArchiveIssueCode.Corrupt or ScriptArchiveIssueCode.PycPythonMismatch;

    private static (HealthIssueKind, HealthIssueSeverity) Classify(HealthIssue issue) => issue.Code switch
    {
        ScriptArchiveIssueCode.PycPythonMismatch => (HealthIssueKind.ScriptNotLoadable, HealthIssueSeverity.Abnormal),
        "health-empty-package" => (HealthIssueKind.EmptyPackage, HealthIssueSeverity.Risk),
        "health-empty-script" => (HealthIssueKind.EmptyScript, HealthIssueSeverity.Risk),
        "health-mods-disabled" or "health-scripts-disabled" => (HealthIssueKind.ModEnablement, HealthIssueSeverity.Abnormal),
        "health-options-unchecked" => (HealthIssueKind.ModEnablement, HealthIssueSeverity.Incomplete),
        "health-resource-config-missing" or "health-resource-config-no-package" => (HealthIssueKind.ResourceConfig, HealthIssueSeverity.Risk),
        "health-resource-config-unchecked" => (HealthIssueKind.ResourceConfig, HealthIssueSeverity.Incomplete),
        "health-online-only-file" => (HealthIssueKind.OnlineOnlyFile, HealthIssueSeverity.Risk),
        "health-onedrive-source" => (HealthIssueKind.OneDriveSource, HealthIssueSeverity.Risk),
        "health-onedrive-unchecked" => (HealthIssueKind.OneDriveSource, HealthIssueSeverity.Incomplete),
        "health-thumbnail-cache" => (HealthIssueKind.ThumbnailCache, HealthIssueSeverity.NoEffect),
        "health-thumbnail-cache-unchecked" => (HealthIssueKind.ThumbnailCache, HealthIssueSeverity.Incomplete),
        "health-script-too-deep" => (HealthIssueKind.ExcessiveDepth, HealthIssueSeverity.Abnormal),
        "health-package-too-deep" => (HealthIssueKind.ExcessiveDepth, HealthIssueSeverity.Risk),
        "health-download-residue" => (HealthIssueKind.DownloadResidue, HealthIssueSeverity.Risk),
        "health-unextracted-archive" => (HealthIssueKind.UnextractedArchive, HealthIssueSeverity.Risk),
        "health-empty-directory" => (HealthIssueKind.EmptyDirectory, HealthIssueSeverity.NoEffect),
        "health-mods-root-unavailable" or "health-discovery-unavailable" or "health-path-skipped"
            or "source-not-found" or "invalid-source-path" or "invalid-source-id" or "source-is-reparse-point"
            or "reparse-point-skipped" or "directory-enumeration-failed" or "source-metadata-failed" or "entry-metadata-failed"
            => (HealthIssueKind.ScanScope, HealthIssueSeverity.Incomplete),
        _ when !issue.IsUnchecked => (HealthIssueKind.DamagedFile, HealthIssueSeverity.Abnormal),
        _ => (HealthIssueKind.ReadIncomplete, HealthIssueSeverity.Incomplete),
    };

    private static string FormatSize(long size) => size switch
    {
        >= 1024L * 1024 * 1024 => $"{size / (1024d * 1024 * 1024):0.##} GB",
        >= 1024 * 1024 => $"{size / (1024d * 1024):0.##} MB",
        >= 1024 => $"{size / 1024d:0.##} KB",
        _ => $"{size} B",
    };

    private static string ReadSummary(string code) => code switch
    {
        PackageReadIssueCode.TooSmallForHeader or PackageReadIssueCode.MagicMismatch
            or PackageReadIssueCode.IndexOutOfBounds or PackageReadIssueCode.IndexSizeMismatch
            or ScriptArchiveIssueCode.NotZip or ScriptArchiveIssueCode.Corrupt
            => "可能下载不完整或已损坏，建议重新下载",
        PackageReadIssueCode.DuplicateResourceKeys => "文件索引有重复的资源编号，本工具未完成读取检查",
        ScriptArchiveIssueCode.EntryCorrupt => "部分脚本条目无法读取，可能损坏、加密或使用了不支持的格式",
        PackageReadIssueCode.UnsupportedVersion or PackageReadIssueCode.UnsupportedIndexVersion
            or ScriptArchiveIssueCode.Zip64Unsupported or ScriptArchiveIssueCode.PycUnsupported
            or ScriptArchiveIssueCode.PycStale or ScriptArchiveIssueCode.PycTimestampUnknown
            => "本工具暂不支持或无法确认此格式，未完成检查",
        PackageReadIssueCode.TooLarge or PackageReadIssueCode.ResourceCountExceedsLimit
            or ScriptArchiveIssueCode.TooLarge or ScriptArchiveIssueCode.EntryCountExceedsLimit
            or ScriptArchiveIssueCode.EntrySizeExceedsLimit or ScriptArchiveIssueCode.BudgetExhausted
            => "超过本工具的检查上限，未完成检查",
        PackageReadIssueCode.ChangedDuringRead or ScriptArchiveIssueCode.ChangedDuringRead
            => "扫描期间文件发生变化，请重新检查",
        PackageReadIssueCode.NotFound or "source-not-found" => "找不到此位置，它可能已被移动或删除，未完成检查",
        PackageReadIssueCode.PathInvalid or "invalid-source-path" or "invalid-source-id"
            => "检查路径无法识别，未完成检查",
        "source-is-reparse-point" or "reparse-point-skipped" => "链接没有跟进去检查",
        PackageReadIssueCode.AccessFailed or ScriptArchiveIssueCode.AccessFailed
            or "directory-enumeration-failed" or "source-metadata-failed" or "entry-metadata-failed" or "file-metadata-failed"
            => "无法访问此位置，未完成检查",
        _ => "本工具未能完成读取检查，请重试",
    };
}
