using System.Globalization;
using System.Reflection;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Microsoft.Win32;
using Microsoft.Data.Sqlite;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tray;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Cli;

internal static class CliHealthCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private static readonly (string Id, string Title)[] Sections =
    [
        ("structure", "文件结构"), ("read_status", "无法读取"), ("unfinished", "下载与压缩包"),
        ("thumbnail_cache", "游戏缓存"), ("environment", "环境"),
    ];

    public static void PrintHelp(TextWriter output)
    {
        output.WriteLine("check-health [--mods-root <目录>] [--tray] [--tray-root <目录>] [--json <文件|->] [--summary-only] [--limit <N>]");
        output.WriteLine("  只读检查文件读取、结构、下载残留、游戏缓存与 OneDrive 环境。");
        output.WriteLine("  --mods-root  选定待查 Mods；省略时用已保存的默认 Mods，尚未设置时查找系统文档中的 Mods");
        output.WriteLine("  --tray  顺带检查 Tray 缺 CC；--tray-root 指定 Tray，省略时用已保存的 Tray；只读已有本体索引，不自动建库");
        output.WriteLine("  --json  写入新报告文件，- 表示标准输出；省略时只显示中文摘要，指定时摘要走标准错误");
        output.WriteLine("  --summary-only  JSON 只保留汇总，各板块 issues 为空");
        output.WriteLine("  --limit <N>  JSON 最多列 N 条问题，按严重程度排序，N 可为 0");
        output.WriteLine("  Tray 明细也按 --limit 最多列 N 个条目，--summary-only 不列条目；汇总和退出码不变。");
        output.WriteLine("  两者只裁剪 JSON 明细，完整计数和退出码不变；不读写哈希缓存或禁用账本。");
        output.WriteLine("  例：Sims4ModSieve.Cli check-health --mods-root \"D:\\Mods\" --json \"health.json\"");
        output.WriteLine("  例：Sims4ModSieve.Cli check-health --mods-root \"D:\\Mods\" --tray --tray-root \"D:\\Tray\" --json \"health-tray.json\"");
    }

    public static async Task<int> RunAsync(string[] args, DuplicateSettingsStore settings,
        TextWriter output, TextWriter error, string? documentsDirectory, IStorageProfile? storageProfile,
        string? applicationDirectory, CancellationToken cancellationToken)
    {
        string? modsRoot = null;
        string? jsonPath = null;
        string? trayRoot = null;
        var checkTray = false;
        int? limit = null;
        var summaryOnly = false;
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--summary-only") { summaryOnly = true; continue; }
            if (option == "--tray") { checkTray = true; continue; }
            if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"缺少参数值：{option}");
            var value = args[++index];
            switch (option)
            {
                case "--mods-root": modsRoot = CliCommands.NormalizePath(value); break;
                case "--tray-root": trayRoot = CliCommands.NormalizePath(value); break;
                case "--json": jsonPath = value; break;
                case "--limit":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                        throw new ArgumentException("--limit 必须是大于或等于 0 的整数。");
                    limit = count;
                    break;
                default: throw new ArgumentException($"未知参数：{option}。请运行 check-health --help。");
            }
        }

        if (trayRoot is not null && !checkTray)
            throw new ArgumentException("--tray-root 需要与 --tray 一起使用。");
        var explicitRoot = modsRoot is not null;
        var saved = explicitRoot ? CliCommands.TryLoadSettings(settings) : settings.Load();
        modsRoot ??= saved?.ModsRoot ?? DuplicateSettingsStore.FindDefaultFolder("Mods", documentsDirectory);
        if (!Directory.Exists(modsRoot))
            throw new ArgumentException("没有可用的 Mods 目录。请用 --mods-root 指定，或运行 find-mods / config set-mods <路径>。");
        modsRoot = CliCommands.NormalizePath(modsRoot!);
        if (checkTray)
        {
            trayRoot ??= saved?.TrayRoot;
            if (!Directory.Exists(trayRoot))
                throw new ArgumentException("没有可用的 Tray 文件夹。请用 --tray-root 指定，或在「设置 → 常规」检查 Tray 位置。");
            trayRoot = CliCommands.NormalizePath(trayRoot!);
        }
        if (jsonPath is not null && jsonPath != "-") jsonPath = CliCommands.GetReportPath(jsonPath);
        var notice = explicitRoot ? null : CliCommands.SettingsNotice;
        if (notice is not null) await error.WriteLineAsync(notice);

        var startedAtUtc = DateTime.UtcNow;
        var trayEntries = Array.Empty<TrayEntry>();
        var trayReadFailed = false;
        if (checkTray)
        {
            try { trayEntries = TrayReader.Read(trayRoot!, cancellationToken).ToArray(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { trayReadFailed = true; }
        }
        var queries = TrayCcCheck.CollectQueries(trayEntries, cancellationToken);
        var sources = new[] { new ScanSource("source-1", modsRoot, Label: modsRoot) };
        var concurrency = saved?.HashConcurrency is { } configuredConcurrency && Enum.IsDefined(configuredConcurrency)
            ? configuredConcurrency : DuplicateHashConcurrency.Auto;
        var fileSystem = new PhysicalFileSystemAccess();
        var packages = await new PackageConflictScanner(fileSystem, LlamaLogicPackageIndexReader.CreateDefault(), applicationDirectory)
            .ScanAsync(new(sources)
            {
                CollectHealthData = true,
                SkipConflictCandidates = true,
                Options = new(concurrency, storageProfile ?? new WindowsStorageProfile()),
                TrayMods = queries.Count == 0 ? null : (modsRoot, queries.Select(query => query.Instance).ToHashSet()),
            }, cancellationToken: cancellationToken);
        var scripts = await new ScriptModuleScanner(fileSystem, applicationDirectory: applicationDirectory)
            .ScanAsync(new(sources), cancellationToken: cancellationToken);
        var report = new HealthCheckService().Analyze(packages, scripts, modsRoot, cancellationToken,
            ReadEnvironment(modsRoot));
        if (checkTray)
        {
            var gameIndex = new GameResourceIndex(settings.DataDirectory);
            GameIndexSnapshot? snapshot = null;
            var useGameInfo = saved?.UseGameBaseInfo != false;
            if (useGameInfo)
            {
                try { snapshot = gameIndex.Inspect(saved?.GameRoot).Snapshot; }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException
                    or System.Security.SecurityException or ArgumentException) { }
            }
            var (gameMatches, gameInfo) = GameResourceIndex.FindTrayGameMatches(
                gameIndex, queries, useGameInfo, snapshot, cancellationToken);
            var tray = TrayCcCheck.Compare(trayRoot!, trayEntries, packages.TrayMods, gameMatches, gameInfo, cancellationToken)
                with { FolderReadFailed = trayReadFailed };
            report = report with
            {
                Tray = tray,
                IsComplete = report.IsComplete && !trayReadFailed && tray.UnknownEntryCount == 0
                    && !trayEntries.Any(entry => entry.Status != TrayReadStatus.Complete),
            };
        }
        cancellationToken.ThrowIfCancellationRequested();
        var completedAtUtc = DateTime.UtcNow;
        var ordered = report.Issues.OrderBy(issue => SeverityOrder(issue.Severity))
            .ThenBy(issue => issue.Kind == HealthIssueKind.ScriptNotLoadable ? 1 : 0)
            .ThenBy(issue => issue.Path, StringComparer.OrdinalIgnoreCase).ThenBy(issue => issue.Code, StringComparer.Ordinal).ToArray();
        var visible = (summaryOnly ? [] : ordered.Take(limit ?? int.MaxValue)).ToArray();
        var sections = Sections.Select((section, index) => new
        {
            id = section.Id, title = section.Title,
            issueCount = report.Issues.Count(issue => SectionOf(issue.Kind) == index),
            issues = visible.Where(issue => SectionOf(issue.Kind) == index).Select(issue => new
            {
                kind = SnakeCase(issue.Kind), severity = SnakeCase(issue.Severity), certainty = SnakeCase(issue.Certainty),
                issue.Path, issue.Code, message = issue.Summary, entry = issue.EntryName, issue.Size, issue.Depth,
            }).ToArray(),
        }).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (jsonPath is not null)
        {
            var jsonReport = (JsonObject)JsonSerializer.SerializeToNode(new
            {
                schemaVersion = 1,
                version = typeof(CliHealthCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                    .InformationalVersion.Split('+')[0],
                command = "check-health", sourceOrigin = explicitRoot ? "argument" : "settings", notice,
                sources = packages.Sources, modsRoot, startedAtUtc, completedAtUtc,
                issueCount = ordered.Length, visibleIssueCount = visible.Length,
                abnormalCount = ordered.Count(issue => issue.Severity == HealthIssueSeverity.Abnormal),
                incompleteCount = ordered.Count(issue => issue.Severity == HealthIssueSeverity.Incomplete),
                severityCounts = Enum.GetValues<HealthIssueSeverity>().ToDictionary(SnakeCase,
                    severity => ordered.Count(issue => issue.Severity == severity)),
                sections, complete = !summaryOnly && limit is null, checkComplete = report.IsComplete,
                omittedIssueCount = ordered.Length - visible.Length, filters = new { limit, summaryOnly },
            }, JsonOptions)!;
            if (report.Tray is { } tray)
            {
                var entries = OrderedTrayEntries(tray).ToArray();
                var visibleEntries = (summaryOnly ? [] : entries.Take(limit ?? int.MaxValue)).ToArray();
                jsonReport["tray"] = JsonSerializer.SerializeToNode(new
                {
                    tray.TrayRoot, gameInfo = SnakeCase(tray.GameInfo), tray.ModsComplete, tray.FolderReadFailed,
                    entryCount = entries.Length, tray.PossiblyMissingEntryCount, tray.UnknownEntryCount,
                    visibleEntryCount = visibleEntries.Length, omittedEntryCount = entries.Length - visibleEntries.Length,
                    entries = visibleEntries.Select(entry => new
                    {
                        id = entry.Entry.IdText, entry.Entry.Name, entry.Entry.Files,
                        type = SnakeCase(entry.Entry.Type), status = SnakeCase(entry.Entry.Status), entry.Entry.Reason,
                        possiblyMissingReferenceCount = entry.References.Count(reference => reference.Match.Supply == TrayReferenceSupply.PossiblyMissing),
                        unknownReferenceCount = entry.References.Count(reference => reference.Match.Supply == TrayReferenceSupply.Unknown),
                        references = entry.References.Select(reference => new
                        {
                            kind = SnakeCase(reference.Reference.Kind), instance = $"0x{reference.Reference.Instance:X16}",
                            reference.Reference.Count, reference.Reference.UnconfirmedField,
                            supply = SnakeCase(reference.Match.Supply), reference.Match.OverridesGame, reference.Match.ModPackages,
                        }).ToArray(),
                    }).ToArray(),
                }, JsonOptions);
            }
            var json = jsonReport.ToJsonString(JsonOptions);
            cancellationToken.ThrowIfCancellationRequested();
            if (jsonPath == "-") await output.WriteLineAsync(json);
            else await CliCommands.WriteReportAsync(jsonPath, json);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var summary = jsonPath is null ? output : error;
        await summary.WriteLineAsync($"Mods：{modsRoot}");
        await summary.WriteLineAsync(string.Join(" · ", sections.Select(section => $"{section.title} {section.issueCount} 项")));
        foreach (var issue in ordered.Take(5))
            await summary.WriteLineAsync($"  {SeverityLabel(issue.Severity)} · {issue.Path} · {issue.Summary}");
        if (ordered.Length > 5) await summary.WriteLineAsync($"还有 {ordered.Length - 5} 项未在摘要列出");
        if (report.Tray is { } traySummary)
        {
            await summary.WriteLineAsync($"Tray：{traySummary.TrayRoot}");
            await summary.WriteLineAsync($"检查 {traySummary.Entries.Count} 个 Tray 条目 · 可能缺 CC {traySummary.PossiblyMissingEntryCount} 条 · 无法确认 {traySummary.UnknownEntryCount} 条");
            foreach (var entry in OrderedTrayEntries(traySummary).Where(entry => entry.References.Any(reference =>
                reference.Match.Supply is TrayReferenceSupply.PossiblyMissing or TrayReferenceSupply.Unknown)).Take(5))
            {
                var name = string.Concat(entry.Entry.Name.Select(character => char.IsControl(character) ? ' ' : character));
                await summary.WriteLineAsync($"  {name} · 可能缺失 {entry.References.Count(reference => reference.Match.Supply == TrayReferenceSupply.PossiblyMissing)} 个引用 · 无法确认 {entry.References.Count(reference => reference.Match.Supply == TrayReferenceSupply.Unknown)} 个引用");
            }
            if (traySummary.FolderReadFailed) await summary.WriteLineAsync("Tray 文件夹未能完整读取，本次检查未完成。");
            foreach (var entry in traySummary.Entries.Where(entry => entry.Entry.Status != TrayReadStatus.Complete).Take(5))
                await summary.WriteLineAsync($"  {entry.Entry.IdText} · Tray 条目未能完整读取 · {entry.Entry.Reason}");
            if (traySummary.GameInfo != TrayGameInfo.Available)
                await summary.WriteLineAsync("本体索引不可用，部分引用无法确认。可先运行 game-index build；若已关闭游戏本体信息，请先在设置中开启。");
        }
        if (jsonPath is not null)
        {
            if (jsonPath != "-") await summary.WriteLineAsync($"JSON：{jsonPath}");
            if (summaryOnly || limit is not null) await summary.WriteLineAsync($"JSON 还有 {ordered.Length - visible.Length} 项未列出");
        }
        return report.HasNoProblems ? 0 : 1;
    }

    private static IOrderedEnumerable<TrayCheckedEntry> OrderedTrayEntries(TrayCcReport tray) => tray.Entries
        .OrderByDescending(entry => entry.References.Count(reference => reference.Match.Supply == TrayReferenceSupply.PossiblyMissing))
        .ThenByDescending(entry => entry.References.Count(reference => reference.Match.Supply == TrayReferenceSupply.Unknown))
        .ThenBy(entry => entry.Entry.Name, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Entry.Id);

    private static string SnakeCase<T>(T value) where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    private static int SeverityOrder(HealthIssueSeverity severity) => severity switch
    {
        HealthIssueSeverity.Abnormal => 0, HealthIssueSeverity.Risk => 1, HealthIssueSeverity.Incomplete => 2, _ => 3,
    };

    private static string SeverityLabel(HealthIssueSeverity severity) => severity switch
    {
        HealthIssueSeverity.Abnormal => "异常", HealthIssueSeverity.Risk => "有隐患",
        HealthIssueSeverity.Incomplete => "未分析", _ => "不影响",
    };

    private static int SectionOf(HealthIssueKind kind) => kind switch
    {
        HealthIssueKind.ExcessiveDepth or HealthIssueKind.EmptyDirectory or HealthIssueKind.EmptyPackage or HealthIssueKind.EmptyScript => 0,
        HealthIssueKind.DamagedFile or HealthIssueKind.ScriptNotLoadable or HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope => 1,
        HealthIssueKind.DownloadResidue or HealthIssueKind.UnextractedArchive => 2,
        HealthIssueKind.ThumbnailCache => 3,
        HealthIssueKind.OneDriveSource => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static HealthEnvironmentSnapshot ReadEnvironment(string modsRoot)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var available = OperatingSystem.IsWindows();
        if (available)
        {
            try
            {
                var sid = WindowsIdentity.GetCurrent().User?.Value;
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var manager = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
                if (sid is null) available = false;
                else if (manager is not null)
                    foreach (var name in manager.GetSubKeyNames().Where(name => name.StartsWith("OneDrive!", StringComparison.OrdinalIgnoreCase)))
                    {
                        using var userRoots = manager.OpenSubKey(name + @"\UserSyncRoots");
                        if (userRoots?.GetValue(sid) is string path && !string.IsNullOrWhiteSpace(path))
                        {
                            try { roots.Add(CliCommands.NormalizePath(path)); }
                            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { }
                        }
                    }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { available = false; }
        }
        long? cacheSize = null;
        var cacheUnavailable = false;
        if (Path.GetDirectoryName(modsRoot) is { } parent)
        {
            try
            {
                var cachePath = Path.Combine(parent, "localthumbcache.package");
                if ((File.GetAttributes(cachePath) & FileAttributes.Directory) != 0) cacheUnavailable = true;
                else cacheSize = new FileInfo(cachePath).Length;
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { cacheUnavailable = true; }
        }
        return new(roots.ToArray(), available, cacheSize, cacheUnavailable);
    }
}
