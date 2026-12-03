namespace Sims4ModSieve.Core.GameLogs;

public enum GameLogKind
{
    Timeline,
    Loot,
    TuningTag,
    Tuning,
    DramaNode,
    TestEvent,
    InteractionCancel,
    Unknown,
    Ui
}

public enum GameLogFileStatus
{
    Read,
    IncompleteFormat,
    ReadFailed
}

public sealed record GameLogFile(string Name, bool IsUi, int ReportCount, GameLogFileStatus Status);

public sealed record GameLogFrame(string Path, IReadOnlyList<string> ScriptMods, bool IsClosest, string? Note);

public sealed record GameLogOccurrence(string File, string? CreateTime, string? GameVersion, bool IsOlderGameVersion,
    string? InteractionId, string FirstLine, string OriginalText, IReadOnlyList<GameLogFrame> Frames);

public sealed record GameLogClue(GameLogKind Kind, string? Name, string? TagValue, string? CategoryId,
    string? ExceptionType, string? ExceptionMessage, DateTime? FirstSeen, DateTime? LastSeen,
    IReadOnlyList<GameLogOccurrence> Occurrences)
{
    public int Count => Occurrences.Count;
    public string FirstLine => Occurrences[0].FirstLine;
    public IEnumerable<string> Files => Occurrences.Select(occurrence => occurrence.File).Distinct();

    public string? Note => Kind switch
    {
        GameLogKind.Ui => "游戏界面报错，常见原因是界面类 mod 与当前游戏版本不配。",
        GameLogKind.Unknown => "报错首行如下",
        _ => null
    };
}

public sealed record GameLogReport(string LogsRoot, string? ModsRoot, string? CurrentGameVersion,
    IReadOnlyList<GameLogFile> Files, int ScriptArchivesRead, IReadOnlyList<string> SkippedScriptArchives,
    IReadOnlyList<string> ModsReadIssues, IReadOnlyList<GameLogClue> Clues, IReadOnlyList<GameLogClue> UiClues)
{
    public string? Notice { get; init; }
    public int GameReportCount => Files.Where(file => !file.IsUi).Sum(file => file.ReportCount);
    public int UiReportCount => Files.Where(file => file.IsUi).Sum(file => file.ReportCount);
    public int IncompleteFileCount => Files.Count(file => file.Status != GameLogFileStatus.Read);
}
