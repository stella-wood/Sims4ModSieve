using System.IO.Compression;
using System.Security;
using System.Text.RegularExpressions;
using Sims4ModSieve.Core.Duplicates;

namespace Sims4ModSieve.Core.GameLogs;

internal sealed partial class ScriptStackIndex
{
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, HashSet<string>> archivesBySuffix = new(PathComparer);
    private readonly List<string> skippedArchives = [];
    private int longestSuffix;
    private bool hasModsRoot;

    public int ArchivesRead { get; private set; }
    public IReadOnlyList<string> SkippedArchives => skippedArchives;
    public IReadOnlyList<string> ReadIssues { get; private set; } = [];

    public static ScriptStackIndex Read(string? modsRoot)
    {
        var index = new ScriptStackIndex();
        if (modsRoot is null)
            return index;

        var fileSystem = new PhysicalFileSystemAccess();
        var discovery = new SourceFileDiscovery(fileSystem);
        var issues = new List<ScanIssue>();
        var sources = SourceFileDiscovery.NormalizeSources([new ScanSource("log-mods", modsRoot)], issues);
        var valid = discovery.ValidateSources(sources, issues);
        index.hasModsRoot = valid.Count > 0;
        var files = discovery.DiscoverFiles(valid, new HashSet<string>(PathComparer) { ".ts4script" },
            issues, null, CancellationToken.None);
        index.ReadIssues = issues.Select(issue => GameLogAnalyzer.RedactUserPaths($"{issue.Path} · {issue.Message}")).ToArray();

        foreach (var file in files.Keys.Order(PathComparer))
        {
            var displayPath = GameLogAnalyzer.RedactUserPaths(file);
            try
            {
                using var stream = fileSystem.OpenRead(file);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                var archiveName = Path.GetFileNameWithoutExtension(file);
                foreach (var entry in zip.Entries)
                {
                    var path = GetPythonPath(entry.FullName);
                    if (path.Length == 0)
                        continue;

                    // A root entry can supply a second segment when the build folder and the archive agree.
                    var suffix = path.Contains('/') ? path : archiveName + "/" + path;
                    if (!index.archivesBySuffix.TryGetValue(suffix, out var archives))
                    {
                        archives = new HashSet<string>(PathComparer);
                        index.archivesBySuffix.Add(suffix, archives);
                        index.longestSuffix = Math.Max(index.longestSuffix, suffix.Length);
                    }
                    archives.Add(displayPath);
                }
                index.ArchivesRead++;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or SecurityException)
            {
                index.skippedArchives.Add(displayPath);
            }
        }
        return index;
    }

    public IReadOnlyList<GameLogFrame> MatchFrames(string text)
    {
        var frames = new List<GameLogFrame>();
        var closest = -1;
        foreach (Match match in PythonFrame().Matches(text))
        {
            var path = match.Groups["path"].Value;
            var scripts = FindScripts(path);
            if (scripts.Count > 0)
                closest = frames.Count;
            else if (IsEaFrame(path) || path.StartsWith('<'))
                continue;
            var note = scripts.Count switch
            {
                0 when hasModsRoot => "没在 Mods 里找到",
                0 => "未匹配 Mods",
                > 1 => "有多个候选",
                _ => null
            };
            frames.Add(new GameLogFrame(GameLogAnalyzer.RedactUserPaths(path), scripts, false, note));
        }
        if (closest >= 0)
            frames[closest] = frames[closest] with { IsClosest = true };
        return frames;
    }

    private IReadOnlyList<string> FindScripts(string path)
    {
        var suffix = GetPythonPath(path).AsSpan();
        var lookup = archivesBySuffix.GetAlternateLookup<ReadOnlySpan<char>>();
        HashSet<string>? matches = null;
        for (var slash = suffix.IndexOf('/'); slash >= 0; slash = suffix.IndexOf('/'))
        {
            // Each lookup hashes the whole suffix; a damaged path with huge depth would take quadratic time.
            if (suffix.Length <= longestSuffix && lookup.TryGetValue(suffix, out var archives))
            {
                matches ??= new HashSet<string>(PathComparer);
                matches.UnionWith(archives);
            }
            suffix = suffix[(slash + 1)..];
        }
        return matches is null ? [] : matches.Order(PathComparer).ToArray();
    }

    private static string GetPythonPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
            normalized = normalized[2..];
        if (normalized.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^1];
        if (!normalized.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            return "";

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', segments.Where(segment => segment != "."));
    }

    private static bool IsEaFrame(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith("T:/InGame/Gameplay/Scripts/", StringComparison.OrdinalIgnoreCase)
            && !normalized.Contains("/masked/", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("""^[ \t]*File[ \t]+"(?<path>[^"\r\n]+)",[ \t]*line[ \t]+[0-9]+\b""", RegexOptions.Multiline | RegexOptions.NonBacktracking)]
    private static partial Regex PythonFrame();
}
