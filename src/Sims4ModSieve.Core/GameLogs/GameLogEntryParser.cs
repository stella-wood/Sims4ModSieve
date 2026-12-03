using System.Text.RegularExpressions;

namespace Sims4ModSieve.Core.GameLogs;

internal readonly record struct GameLogKey(GameLogKind Kind, string? Name, string? TagValue, string? CategoryId,
    string? ExceptionType, string? ExceptionMessage);

internal static partial class GameLogEntryParser
{
    private const int PreviewLength = 240;

    private static readonly (GameLogKind Kind, string Prefix)[] MessagePrefixes =
    [
        (GameLogKind.Timeline, "Exception in Sim Timeline:"),
        (GameLogKind.DramaNode, "Exception while scoring DramaNodes:"),
        (GameLogKind.TestEvent, "Exception raised while trying to run a test event in test_events.py:")
    ];

    public static (GameLogKey Key, string FirstLine, string? InteractionId) Parse(
        string original, bool isUi, string? categoryId)
    {
        var text = original.AsSpan().TrimStart();
        var newline = text.IndexOfAny('\r', '\n');
        var firstLine = (newline < 0 ? text : text[..newline]).TrimEnd().ToString();
        if (!isUi)
            firstLine = DeveloperPrefix().Replace(firstLine, "");

        var (kind, name, tagValue, interactionId) = isUi
            ? (GameLogKind.Ui, null, null, null)
            : Recognize(firstLine);
        var exception = isUi ? UiException().Match(firstLine) : FindInlineException(firstLine);
        if (!isUi && !exception.Success)
        {
            exception = TracebackException().Match(firstLine);
            if (!exception.Success)
                exception = FindTracebackException(original);
        }
        var exceptionType = GetGroup(exception, "type");
        var exceptionMessage = GetGroup(exception, "message");
        if (kind is GameLogKind.Unknown or GameLogKind.Ui && exceptionType is null && firstLine.Length > 0)
            exceptionMessage = firstLine;

        var key = new GameLogKey(kind, name, tagValue, isUi ? categoryId : null, exceptionType, exceptionMessage);
        var preview = firstLine;
        if (firstLine.Length > PreviewLength)
        {
            var length = char.IsHighSurrogate(firstLine[PreviewLength - 1]) ? PreviewLength - 1 : PreviewLength;
            preview = firstLine[..length] + "…";
        }
        return (key, preview, interactionId);
    }

    private static Match FindInlineException(string line)
    {
        if (!line.EndsWith(')'))
            return Match.Empty;

        var depth = 1;
        for (var index = line.Length - 2; index >= 0; index--)
        {
            if (line[index] == ')')
                depth++;
            else if (line[index] == '(' && --depth == 0)
            {
                var match = TracebackException().Match(line[(index + 1)..^1].TrimStart());
                if (match.Success)
                    return match;
                break;
            }
        }
        // Python exception messages can contain literal, unmatched parentheses.
        var exceptionStart = -1;
        foreach (var candidate in InlineExceptionStart().EnumerateMatches(line))
            exceptionStart = candidate.Index;
        return exceptionStart >= 0
            ? TracebackException().Match(line[(exceptionStart + 1)..^1].TrimStart()) : Match.Empty;
    }

    private static Match FindTracebackException(string original)
    {
        var foundTraceback = false;
        var exception = Match.Empty;
        foreach (var line in original.AsSpan().EnumerateLines())
        {
            var trimmed = line.Trim();
            if (trimmed.SequenceEqual("Traceback (most recent call last):"))
            {
                foundTraceback = true;
                exception = Match.Empty;
            }
            else if (foundTraceback && !exception.Success && !trimmed.IsEmpty)
            {
                exception = TracebackException().Match(trimmed.ToString());
            }
        }
        return exception;
    }

    private static (GameLogKind Kind, string? Name, string? TagValue, string? InteractionId) Recognize(string line)
    {
        foreach (var (kind, prefix) in MessagePrefixes)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
                return (kind, null, null, null);
        }

        var match = Loot().Match(line);
        if (match.Success)
            return (GameLogKind.Loot, match.Groups["name"].Value, null, null);
        match = TuningTag().Match(line);
        if (match.Success)
            return (GameLogKind.TuningTag, match.Groups["name"].Value, match.Groups["value"].Value.Trim(), null);
        match = Tuning().Match(line);
        if (match.Success)
            return (GameLogKind.Tuning, match.Groups["name"].Value, null, null);
        match = Interaction().Match(line);
        if (match.Success)
            return (GameLogKind.InteractionCancel, match.Groups["name"].Value, null, match.Groups["id"].Value);
        return (GameLogKind.Unknown, null, null, null);
    }

    private static string? GetGroup(Match match, string name) =>
        match.Groups[name] is { Success: true } group ? group.Value : null;

    [GeneratedRegex(@"^(?:\[[\w.-]+\]\s*)+", RegexOptions.NonBacktracking)]
    private static partial Regex DeveloperPrefix();

    [GeneratedRegex(@"^Exception when applying action .+? for loot\s+(?<name>[^\s(]+)\s*\(", RegexOptions.NonBacktracking)]
    private static partial Regex Loot();

    [GeneratedRegex(@"^Error occurred within the tag named\s+'(?<name>[^']+)'\s*\(value:\s*(?<value>.*?)\)\s*\(", RegexOptions.NonBacktracking)]
    private static partial Regex TuningTag();

    [GeneratedRegex(@"^Exception while finalizing tuning for\s+(?<name>\S+?)\.\s*\(", RegexOptions.NonBacktracking)]
    private static partial Regex Tuning();

    [GeneratedRegex(@"^Exception during SI\.cancel\s+running\s+(?<name>[^:\s]+):(?<id>[0-9]+)\s+on\b", RegexOptions.NonBacktracking)]
    private static partial Regex Interaction();

    private const string PythonType = @"(?<type>(?:\w+\.)*(?:\w*(?:Error|Exception|Warning|Interrupt|Exit)|Stop(?:Async)?Iteration))";

    [GeneratedRegex(@"\(\s*" + PythonType + @"(?::|\s*\))", RegexOptions.NonBacktracking)]
    private static partial Regex InlineExceptionStart();

    [GeneratedRegex("^" + PythonType + @"(?::\s*(?<message>.*))?$", RegexOptions.NonBacktracking)]
    private static partial Regex TracebackException();

    [GeneratedRegex(@"^(?<type>[\w.]+):\s*(?<message>.*)$", RegexOptions.NonBacktracking)]
    private static partial Regex UiException();
}
