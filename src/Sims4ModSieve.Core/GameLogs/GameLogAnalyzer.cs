using System.Globalization;
using System.Security;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Sims4ModSieve.Core.GameLogs;

public static partial class GameLogAnalyzer
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        MaxCharactersInDocument = 64 * 1024 * 1024,
        XmlResolver = null
    };

    public static GameLogReport Analyze(string logsRoot, string? modsRoot = null, Version? currentGameVersion = null)
    {
        var paths = Directory.EnumerateFiles(logsRoot).Where(path => IsLog(path, "lastException") || IsLog(path, "lastUIException"))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var scripts = ScriptStackIndex.Read(modsRoot);
        var occurrences = new List<(GameLogKey Key, GameLogOccurrence Occurrence)>();
        var files = new List<GameLogFile>();
        foreach (var path in paths)
        {
            var name = RedactUserPaths(Path.GetFileName(path));
            var isUi = IsLog(path, "lastUIException");
            var countBefore = occurrences.Count;
            var status = ReadFile(path, name, isUi, scripts, currentGameVersion, occurrences);
            files.Add(new GameLogFile(name, isUi, occurrences.Count - countBefore, status));
        }

        var clues = occurrences.GroupBy(item => item.Key).Select(group => BuildClue(group.Key,
            group.Select(item => item.Occurrence).ToArray())).OrderByDescending(clue => clue.Count).ToArray();
        return new GameLogReport(RedactUserPaths(logsRoot), modsRoot is null ? null : RedactUserPaths(modsRoot),
            currentGameVersion?.ToString(), files, scripts.ArchivesRead, scripts.SkippedArchives, scripts.ReadIssues,
            clues.Where(clue => clue.Kind != GameLogKind.Ui).ToArray(),
            clues.Where(clue => clue.Kind == GameLogKind.Ui).ToArray());
    }

    public static string RedactUserPaths(string text) =>
        UserPath().Replace(text, @"%USERPROFILE%\");

    private static GameLogFileStatus ReadFile(string path, string name, bool isUi, ScriptStackIndex scripts,
        Version? currentGameVersion, List<(GameLogKey, GameLogOccurrence)> occurrences)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = XmlReader.Create(stream, ReaderSettings);
            if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "root")
                return GameLogFileStatus.IncompleteFormat;

            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1 || reader.Name != "report")
                    continue;

                // Add each complete report so an interrupted write only loses the unfinished tail.
                using var subtree = reader.ReadSubtree();
                var report = XElement.Load(subtree, LoadOptions.PreserveWhitespace);
                var original = ReadField(report, "desyncdata") ?? "";
                var (key, firstLine, interactionId) = GameLogEntryParser.Parse(original, isUi, ReadField(report, "categoryid"));
                var version = ReadVersion(ReadField(report, "buildsignature"));
                occurrences.Add((key, new GameLogOccurrence(name, ReadField(report, "createtime")?.Trim(),
                    version?.ToString(), version is not null && currentGameVersion is not null && version < currentGameVersion,
                    interactionId, firstLine, original, isUi ? [] : scripts.MatchFrames(original))));
            }
            return GameLogFileStatus.Read;
        }
        catch (XmlException)
        {
            return GameLogFileStatus.IncompleteFormat;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return GameLogFileStatus.ReadFailed;
        }
    }

    private static GameLogClue BuildClue(GameLogKey key, GameLogOccurrence[] occurrences)
    {
        DateTime? first = null;
        DateTime? last = null;
        foreach (var occurrence in occurrences)
        {
            if (!DateTime.TryParseExact(occurrence.CreateTime, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
                continue;

            if (first is null || time < first)
                first = time;
            if (last is null || time > last)
                last = time;
        }
        return new GameLogClue(key.Kind, key.Name, key.TagValue, key.CategoryId,
            key.ExceptionType, key.ExceptionMessage, first, last, occurrences);
    }

    private static bool IsLog(string path, string prefix) =>
        Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase);

    private static string? ReadField(XElement report, string field) =>
        report.Element(field) is { } element ? RedactUserPaths(element.Value) : null;

    private static Version? ReadVersion(string? signature) =>
        signature is not null && Version.TryParse(BuildVersion().Match(signature).Value, out var version) ? version : null;

    [GeneratedRegex(@"(?<![0-9])[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+(?![0-9]|\.[0-9])")]
    private static partial Regex BuildVersion();

    [GeneratedRegex("""\b[A-Z]:(?:\\+|/+)Users(?:\\+|/+)[^\\/\r\n"<>]+(?:\\+|/+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UserPath();
}
