using System.Globalization;
using System.Reflection;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.Win32;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Settings;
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
        output.WriteLine("check-health [--mods-root <目录>] [--json <文件|->] [--summary-only] [--limit <N>]");
        output.WriteLine("  只读检查文件读取、结构、下载残留、游戏缓存与 OneDrive 环境，不检查 Tray。");
        output.WriteLine("  --mods-root  选定待查 Mods；省略时用已保存的默认 Mods，尚未设置时查找系统文档中的 Mods");
        output.WriteLine("  --json  写入新报告文件，- 表示标准输出；省略时只显示中文摘要，指定时摘要走标准错误");
        output.WriteLine("  --summary-only  JSON 只保留汇总，各板块 issues 为空");
        output.WriteLine("  --limit <N>  JSON 最多列 N 条问题，按严重程度排序，N 可为 0");
        output.WriteLine("  两者只裁剪 JSON 明细，完整计数和退出码不变；不读写缓存或禁用账本。");
        output.WriteLine("  例：Sims4ModSieve.Cli check-health --mods-root \"D:\\Mods\" --json \"health.json\"");
    }

    public static async Task<int> RunAsync(string[] args, DuplicateSettingsStore settings,
        TextWriter output, TextWriter error, string? documentsDirectory, IStorageProfile? storageProfile,
        string? applicationDirectory, CancellationToken cancellationToken)
    {
        string? modsRoot = null;
        string? jsonPath = null;
        int? limit = null;
        var summaryOnly = false;
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--summary-only") { summaryOnly = true; continue; }
            if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"缺少参数值：{option}");
            var value = args[++index];
            switch (option)
            {
                case "--mods-root": modsRoot = CliCommands.NormalizePath(value); break;
                case "--json": jsonPath = value; break;
                case "--limit":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                        throw new ArgumentException("--limit 必须是大于或等于 0 的整数。");
                    limit = count;
                    break;
                default: throw new ArgumentException($"未知参数：{option}。请运行 check-health --help。");
            }
        }

        var explicitRoot = modsRoot is not null;
        var saved = explicitRoot ? CliCommands.TryLoadSettings(settings) : settings.Load();
        modsRoot ??= saved?.ModsRoot ?? DuplicateSettingsStore.FindDefaultFolder("Mods", documentsDirectory);
        if (!Directory.Exists(modsRoot))
            throw new ArgumentException("没有可用的 Mods 目录。请用 --mods-root 指定，或运行 find-mods / config set-mods <路径>。");
        modsRoot = CliCommands.NormalizePath(modsRoot!);
        if (jsonPath is not null && jsonPath != "-") jsonPath = CliCommands.GetReportPath(jsonPath);
        var notice = explicitRoot ? null : CliCommands.SettingsNotice;
        if (notice is not null) await error.WriteLineAsync(notice);

        var startedAtUtc = DateTime.UtcNow;
        var sources = new[] { new ScanSource("source-1", modsRoot, Label: modsRoot) };
        var concurrency = saved?.HashConcurrency is { } configuredConcurrency && Enum.IsDefined(configuredConcurrency)
            ? configuredConcurrency : DuplicateHashConcurrency.Auto;
        var fileSystem = new PhysicalFileSystemAccess();
        var packages = await new PackageConflictScanner(fileSystem, LlamaLogicPackageIndexReader.CreateDefault(), applicationDirectory)
            .ScanAsync(new(sources)
            {
                CollectHealthData = true,
                Options = new(concurrency, storageProfile ?? new WindowsStorageProfile()),
            }, cancellationToken: cancellationToken);
        var scripts = await new ScriptModuleScanner(fileSystem, applicationDirectory: applicationDirectory)
            .ScanAsync(new(sources), cancellationToken: cancellationToken);
        var report = new HealthCheckService().Analyze(packages, scripts, modsRoot, cancellationToken,
            ReadEnvironment(modsRoot));
        var completedAtUtc = DateTime.UtcNow;
        var ordered = report.Issues.OrderBy(issue => SeverityOrder(issue.Severity))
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
        if (jsonPath is not null)
        {
            var json = JsonSerializer.Serialize(new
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
            }, JsonOptions);
            if (jsonPath == "-") await output.WriteLineAsync(json);
            else await CliCommands.WriteReportAsync(jsonPath, json);
        }

        var summary = jsonPath is null ? output : error;
        await summary.WriteLineAsync($"Mods：{modsRoot}");
        await summary.WriteLineAsync(string.Join(" · ", sections.Select(section => $"{section.title} {section.issueCount} 项")));
        foreach (var issue in ordered.Take(5))
            await summary.WriteLineAsync($"  {SeverityLabel(issue.Severity)} · {issue.Path} · {issue.Summary}");
        if (ordered.Length > 5) await summary.WriteLineAsync($"还有 {ordered.Length - 5} 项未在摘要列出");
        if (jsonPath is not null)
        {
            if (jsonPath != "-") await summary.WriteLineAsync($"JSON：{jsonPath}");
            if (summaryOnly || limit is not null) await summary.WriteLineAsync($"JSON 还有 {ordered.Length - visible.Length} 项未列出");
        }
        return report.HasNoProblems ? 0 : 1;
    }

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
        HealthIssueKind.DamagedFile or HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope => 1,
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
