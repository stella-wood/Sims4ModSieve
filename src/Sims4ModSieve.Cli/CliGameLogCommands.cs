using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.GameLogs;
using Sims4ModSieve.Core.Settings;

namespace Sims4ModSieve.Cli;

internal static class CliGameLogCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static void PrintHelp(TextWriter output)
    {
        output.WriteLine("analyze-logs --logs-root <目录> [--mods-root <目录>] [--json -]");
        output.WriteLine("  只读整理 lastException 和 lastUIException，匹配调用栈经过的脚本 mod。");
        output.WriteLine("  省略 --mods-root 时先找日志目录下的 Mods，再用已保存的默认 Mods。");
        output.WriteLine("  --json - 将脱敏后的完整报错原文随 JSON 输出到标准输出。");
        output.WriteLine("  退出码 0 表示已读完，1 表示有文件或目录没读完，2 表示参数或指定目录有误。");
    }

    public static async Task<int> RunAsync(string[] args, DuplicateSettingsStore settingsStore, TextWriter output, TextWriter error)
    {
        string? logsRoot = null;
        string? modsRoot = null;
        var json = false;
        for (var index = 0; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("analyze-logs 的参数不完整。请运行 analyze-logs --help。");

            var value = args[index + 1];
            switch (args[index])
            {
                case "--logs-root" when logsRoot is null:
                    logsRoot = GetDirectory(value, "日志");
                    break;
                case "--mods-root" when modsRoot is null:
                    modsRoot = GetDirectory(value, "Mods");
                    break;
                case "--json" when value == "-" && !json:
                    json = true;
                    break;
                default:
                    throw new ArgumentException("analyze-logs 的参数无效或重复。请运行 analyze-logs --help。");
            }
        }
        if (logsRoot is null)
            throw new ArgumentException("请用 --logs-root 指定游戏日志所在目录。");

        DuplicateSettings? settings = null;
        Version? gameVersion = null;
        try
        {
            settings = settingsStore.Load();
            if (settings is not { UseGameBaseInfo: false })
            {
                var status = new GameResourceIndex(settingsStore.DataDirectory).Inspect(settings?.GameRoot);
                Version.TryParse(status.Snapshot?.GameVersion, out gameVersion);
            }
        }
        catch (Exception exception) when (exception is SqliteException or IOException or InvalidDataException
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // A missing version or default Mods folder should not prevent reading the specified logs.
        }
        var adjacentMods = Path.Combine(logsRoot, "Mods");
        if (modsRoot is null && Directory.Exists(adjacentMods))
            modsRoot = adjacentMods;

        string? notice = null;
        if (modsRoot is null && settings?.ModsRoot is { } savedMods && Directory.Exists(savedMods))
        {
            modsRoot = Path.GetFullPath(savedMods);
            notice = CliCommands.SettingsNotice;
            await error.WriteLineAsync(notice);
        }
        var report = GameLogAnalyzer.Analyze(logsRoot, modsRoot, gameVersion) with { Notice = notice };
        await WriteSummaryAsync(json ? error : output, report);
        if (json)
            await output.WriteLineAsync(JsonSerializer.Serialize(report, JsonOptions));
        else
            await WriteCluesAsync(output, report);
        return report.IncompleteFileCount > 0 || report.SkippedScriptArchives.Count > 0 || report.ModsReadIssues.Count > 0 ? 1 : 0;
    }

    private static string GetDirectory(string value, string label)
    {
        if (!Directory.Exists(value))
            throw new ArgumentException($"指定的{label}目录不存在或不可访问。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    private static async Task WriteSummaryAsync(TextWriter output, GameLogReport report)
    {
        await output.WriteLineAsync($"日志目录：{report.LogsRoot}");
        var uiFiles = report.Files.Count(file => file.IsUi);
        await output.WriteLineAsync($"游戏报错：{report.Files.Count - uiFiles} 份日志，{report.GameReportCount} 条报错，{report.Clues.Count} 条线索");
        await output.WriteLineAsync($"游戏界面报错：{uiFiles} 份日志，{report.UiReportCount} 条报错，{report.UiClues.Count} 条线索");
        await output.WriteLineAsync($"日志读取未完成：{report.IncompleteFileCount} 份");
        foreach (var file in report.Files.Where(file => file.Status != GameLogFileStatus.Read))
        {
            var note = file.Status == GameLogFileStatus.IncompleteFormat ? "格式没认全" : "读取失败";
            await output.WriteLineAsync($"  {file.Name} · {note}");
        }

        if (report.ModsRoot is { } modsRoot)
        {
            await output.WriteLineAsync($"Mods：{modsRoot} · 已读 {report.ScriptArchivesRead} 个脚本压缩包，跳过 {report.SkippedScriptArchives.Count} 个");
            foreach (var skipped in report.SkippedScriptArchives)
                await output.WriteLineAsync($"  {skipped} · 目录读取失败");
            foreach (var issue in report.ModsReadIssues)
                await output.WriteLineAsync($"  {issue}");
        }
        else
            await output.WriteLineAsync("未找到 Mods 文件夹，未匹配调用栈。");
        if (report.CurrentGameVersion is { } version)
            await output.WriteLineAsync($"游戏本体索引版本：{version}");
    }

    private static async Task WriteCluesAsync(TextWriter output, GameLogReport report)
    {
        foreach (var (title, clues) in new[] { ("游戏报错线索", report.Clues), ("游戏界面报错线索", report.UiClues) })
        {
            if (clues.Count == 0)
                continue;

            await output.WriteLineAsync();
            await output.WriteLineAsync(title);
            foreach (var clue in clues)
            {
                var first = clue.FirstSeen?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                var last = clue.LastSeen?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                var time = first is null ? "时间未知" : first == last ? first : $"{first} 至 {last}";
                await output.WriteLineAsync($"  {GetLabel(clue.Kind)} · {clue.Count} 次 · {time}");
                await output.WriteLineAsync($"    来源：{string.Join("、", clue.Files)}");
                foreach (var version in clue.Occurrences.Select(item => (item.GameVersion, item.IsOlderGameVersion)).Distinct())
                {
                    if (version.GameVersion is { } gameVersion)
                        await output.WriteLineAsync($"    游戏版本：{gameVersion}{(version.IsOlderGameVersion ? " · 更新前的旧报错" : "")}");
                }
                if (clue.Name is { } name)
                {
                    var detail = clue.Kind switch
                    {
                        GameLogKind.TuningTag => $"标签 {name}，值 {clue.TagValue}",
                        GameLogKind.InteractionCancel => $"交互 {name}，编号 {string.Join("、", clue.Occurrences.Select(item => item.InteractionId).Distinct())}",
                        _ => name
                    };
                    await output.WriteLineAsync($"    {detail}");
                }
                if (clue.CategoryId is { } categoryId)
                    await output.WriteLineAsync($"    categoryid：{categoryId}");
                if (clue.ExceptionType is { } type)
                    await output.WriteLineAsync($"    异常：{type}{(clue.ExceptionMessage is { Length: > 0 } message ? $"：{message}" : "")}");
                if (clue.Note is { } note)
                    await output.WriteLineAsync($"    {note}");
                await output.WriteLineAsync($"    {clue.FirstLine}");

                var frames = clue.Occurrences.SelectMany(item => item.Frames).GroupBy(frame => frame.Path, StringComparer.OrdinalIgnoreCase);
                foreach (var occurrences in frames.OrderByDescending(group => group.Any(frame => frame.IsClosest)))
                {
                    var frame = occurrences.First();
                    var closest = occurrences.Any(item => item.IsClosest) ? " · 最靠近出错位置" : "";
                    var noteSuffix = frame.Note is { } frameNote ? $" · {frameNote}" : "";
                    if (frame.ScriptMods.Count > 0)
                        await output.WriteLineAsync($"    调用栈经过了这些 mod：{string.Join("、", frame.ScriptMods)}{noteSuffix}{closest}");
                    await output.WriteLineAsync($"      {frame.Path}{(frame.ScriptMods.Count == 0 ? noteSuffix : "")}");
                }
            }
        }
        if (report.Clues.Count > 0 || report.UiClues.Count > 0)
            await output.WriteLineAsync("完整报错原文可用 --json - 查看。");
    }

    private static string GetLabel(GameLogKind kind) => kind switch
    {
        GameLogKind.Timeline => "Sim Timeline",
        GameLogKind.Loot => "loot",
        GameLogKind.TuningTag => "调参标签",
        GameLogKind.Tuning => "调参",
        GameLogKind.DramaNode => "DramaNodes",
        GameLogKind.TestEvent => "测试事件",
        GameLogKind.InteractionCancel => "取消交互",
        GameLogKind.Ui => "界面报错",
        _ => "未识别话术"
    };
}
